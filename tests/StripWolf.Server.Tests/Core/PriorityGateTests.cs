using StripWolf.Server.Core.Threading;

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
}
