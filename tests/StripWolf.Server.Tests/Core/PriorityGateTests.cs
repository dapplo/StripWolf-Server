using StripWolf.Server.Application.Threading;

namespace StripWolf.Server.Tests.Core;

/// <summary>The image workers' gate: background work never holds every slot, and waiting interactive callers go first</summary>
public class PriorityGateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Background_work_leaves_the_reserved_slot_to_interactive_requests()
    {
        var gate = new PriorityGate(backgroundSlots: 2, reservedSlots: 1);
        using var first = await gate.EnterAsync(WorkPriority.Background, Ct);
        using var second = await gate.EnterAsync(WorkPriority.Background, Ct);
        var third = gate.EnterAsync(WorkPriority.Background, Ct);
        Assert.False(third.IsCompleted);

        // a reader's page thumbnail does not wait for the covers
        var interactive = gate.EnterAsync(WorkPriority.Interactive, Ct);
        Assert.True(interactive.IsCompleted);
        Assert.Equal(3, gate.Running);

        // nor does a second one wait behind the queued cover: it gets the next free slot
        var interactive2 = gate.EnterAsync(WorkPriority.Interactive, Ct);
        Assert.False(interactive2.IsCompleted);
        first.Dispose();
        using var granted = await interactive2.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(third.IsCompleted);

        // the reader's first request is done: a background slot (first's) is free again, so the cover goes on
        (await interactive).Dispose();
        using var background = await third.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(3, gate.Running);
        // with both background slots taken, more background work waits even though the reserved slot is free
        second.Dispose();
        background.Dispose();
        using var b1 = await gate.EnterAsync(WorkPriority.Background, Ct);
        using var b2 = await gate.EnterAsync(WorkPriority.Background, Ct);
        Assert.False(gate.EnterAsync(WorkPriority.Background, Ct).IsCompleted);
    }

    [Fact]
    public async Task Interactive_requests_alone_may_use_every_slot()
    {
        var gate = new PriorityGate(backgroundSlots: 1, reservedSlots: 1);
        using var a = await gate.EnterAsync(WorkPriority.Interactive, Ct);
        using var b = await gate.EnterAsync(WorkPriority.Interactive, Ct);
        var c = gate.EnterAsync(WorkPriority.Interactive, Ct);
        var background = gate.EnterAsync(WorkPriority.Background, Ct);
        Assert.False(c.IsCompleted);
        Assert.False(background.IsCompleted);

        a.Dispose();
        using var third = await c.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(background.IsCompleted);
        b.Dispose();
        using var last = await background.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task A_cancelled_wait_leaves_the_queue()
    {
        var gate = new PriorityGate(backgroundSlots: 1, reservedSlots: 0);
        using var held = await gate.EnterAsync(WorkPriority.Background, Ct);
        using var cancel = new CancellationTokenSource();
        var waiting = gate.EnterAsync(WorkPriority.Interactive, cancel.Token);
        var after = gate.EnterAsync(WorkPriority.Background, Ct);
        Assert.Equal(2, gate.Waiting);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.AsTask());
        Assert.Equal(1, gate.Waiting);

        held.Dispose();
        using var next = await after.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(1, gate.Running);
        Assert.Equal(0, gate.Waiting);
    }

    [Fact]
    public async Task Background_work_is_not_starved_by_a_steady_stream_of_requests()
    {
        var gate = new PriorityGate(backgroundSlots: 1, reservedSlots: 1);
        var cover = await gate.EnterAsync(WorkPriority.Background, Ct);
        // a reader whose requests overlap: one request always runs, and the next one waits for a slot
        var request = await gate.EnterAsync(WorkPriority.Interactive, Ct);
        var done = 0;
        for (var i = 0; i < 20; i++)
        {
            var queuedCover = gate.EnterAsync(WorkPriority.Background, Ct);
            var nextRequest = gate.EnterAsync(WorkPriority.Interactive, Ct);
            Assert.False(queuedCover.IsCompleted);
            Assert.False(nextRequest.IsCompleted);

            // the cover ends: the request that came later goes first
            cover.Dispose();
            var next = await nextRequest.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.False(queuedCover.IsCompleted);

            // the request before it ends: no request waits, so the cover goes on
            request.Dispose();
            cover = await queuedCover.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
            request = next;
            done++;
        }
        cover.Dispose();
        request.Dispose();
        Assert.Equal(20, done);
        Assert.Equal(0, gate.Running);
    }

    [Fact]
    public async Task Cancelling_after_the_slot_was_granted_keeps_the_count_right()
    {
        var gate = new PriorityGate(backgroundSlots: 1, reservedSlots: 0);
        var held = await gate.EnterAsync(WorkPriority.Background, Ct);
        using var cancel = new CancellationTokenSource();
        var waiting = gate.EnterAsync(WorkPriority.Background, cancel.Token);
        held.Dispose();
        var slot = await waiting.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await cancel.CancelAsync();
        Assert.Equal(1, gate.Running);

        slot.Dispose();
        Assert.Equal(0, gate.Running);
        using var again = await gate.EnterAsync(WorkPriority.Background, Ct);
        Assert.Equal(1, gate.Running);
    }

    [Fact]
    public async Task A_cancelled_token_fails_at_once_and_takes_no_slot()
    {
        var gate = new PriorityGate(backgroundSlots: 1, reservedSlots: 1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.EnterAsync(WorkPriority.Interactive, new CancellationToken(true)).AsTask());
        Assert.Equal(0, gate.Running);
        Assert.Equal(0, gate.Waiting);
    }

    [Fact]
    public async Task Disposing_a_slot_twice_releases_it_once()
    {
        var gate = new PriorityGate(backgroundSlots: 1, reservedSlots: 0);
        var slot = await gate.EnterAsync(WorkPriority.Background, Ct);
        slot.Dispose();
        slot.Dispose();
        Assert.Equal(0, gate.Running);
        using var again = await gate.EnterAsync(WorkPriority.Background, Ct);
        Assert.False(gate.EnterAsync(WorkPriority.Background, Ct).IsCompleted);
    }

    [Fact]
    public async Task The_background_slots_may_change_while_the_gate_is_used()
    {
        var slots = 1;
        var gate = new PriorityGate(() => slots, reservedSlots: 0);
        var first = await gate.EnterAsync(WorkPriority.Background, Ct);
        var second = gate.EnterAsync(WorkPriority.Background, Ct);
        Assert.False(second.IsCompleted);

        // more slots: a new caller gets one at once, the waiting one at the next release
        slots = 3;
        Assert.Equal(3, gate.BackgroundSlots);
        first.Dispose();
        using var granted = await second.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        using var third = await gate.EnterAsync(WorkPriority.Background, Ct);
        using var fourth = await gate.EnterAsync(WorkPriority.Background, Ct);
        Assert.Equal(3, gate.Running);

        // fewer slots: nobody is put out, new callers wait until the work that holds them is done; less than 1 counts as 1
        slots = 0;
        Assert.Equal(1, gate.BackgroundSlots);
        var waiting = gate.EnterAsync(WorkPriority.Background, Ct);
        third.Dispose();
        fourth.Dispose();
        Assert.False(waiting.IsCompleted);
        granted.Dispose();
        using var last = await waiting.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(1, gate.Running);
    }
}
