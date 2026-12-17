using Microsoft.Extensions.Logging.Abstractions;

namespace StripWolf.Server.Tests.Server;

/// <summary>Tasks planned for a later moment (a catalogue lookup when the first catalogue block ends)</summary>
public sealed class PlannedTasksTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Now = new(2026, 12, 17, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_task_is_queued_when_its_moment_comes_and_the_earliest_plan_wins()
    {
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        var planned = new PlannedTasks(queue, TimeProvider.System, NullLogger<PlannedTasks>.Instance);
        var lookup = new LookupIsbnTask("lib");
        planned.Plan(lookup, Now.AddHours(6));
        // a sooner block end moves the plan forward, a later one does not move it back
        planned.Plan(lookup, Now.AddMinutes(10));
        planned.Plan(lookup, Now.AddHours(1));
        planned.Plan(new LookupIsbnTask("other"), Now.AddMinutes(30));
        Assert.Equal(Now.AddMinutes(10), planned.PlannedAt(lookup.Key));

        Assert.Equal(Now.AddMinutes(10), planned.QueueDue(Now));
        Assert.Equal(0, queue.Pending);

        Assert.Equal(Now.AddMinutes(30), planned.QueueDue(Now.AddMinutes(10)));
        Assert.True(queue.IsQueued(lookup.Key));
        Assert.Null(planned.PlannedAt(lookup.Key));

        Assert.Null(planned.QueueDue(Now.AddMinutes(30)));
        Assert.True(queue.IsQueued("isbn-lookup:other"));
        Assert.Equal(2, queue.Pending);
    }

    [Fact]
    public async Task The_service_sleeps_until_the_next_plan_and_wakes_early_for_a_sooner_one()
    {
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        var planned = new PlannedTasks(queue, TimeProvider.System, NullLogger<PlannedTasks>.Instance);
        await planned.StartAsync(Ct);
        try
        {
            // nothing planned yet: it waits for a plan; then a far one, then a sooner one that must not wait behind it
            await Task.Delay(50, Ct);
            planned.Plan(new LookupIsbnTask("far"), DateTimeOffset.UtcNow.AddHours(1));
            await Task.Delay(50, Ct);
            planned.Plan(new LookupIsbnTask("soon"), DateTimeOffset.UtcNow.AddMilliseconds(200));
            var task = await queue.DequeueNetworkAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal("isbn-lookup:soon", task.Key);
            queue.Done(task);
            Assert.False(queue.IsQueued("isbn-lookup:far"));
            Assert.NotNull(planned.PlannedAt("isbn-lookup:far"));
        }
        finally
        {
            await planned.StopAsync(Ct);
        }
    }
}
