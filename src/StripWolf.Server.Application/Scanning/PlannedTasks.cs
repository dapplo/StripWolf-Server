namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// Tasks planned for a moment in the future, queued on the <see cref="TaskQueue"/> when that moment comes: for work that knows when it
/// can go on, such as the catalogue lookup when every catalogue asked it to wait until a time (<see cref="IsbnLookup.IsbnLookupService"/>).
/// One wake per task key, the earliest wins; it sleeps until the next one is due (no polling) and wakes early when a sooner one is
/// planned. Plans live in memory only: after a restart the <see cref="Scheduler"/> queues the same work at startup anyway.
/// </summary>
public sealed class PlannedTasks(TaskQueue queue, TimeProvider clock, ILogger<PlannedTasks> logger) : BackgroundService
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (ServerTask Task, DateTimeOffset At)> _planned = new(StringComparer.Ordinal);
    private TaskCompletionSource _changed = NewSignal();

    /// <summary>Queues <paramref name="task"/> at <paramref name="at"/>, or keeps an earlier plan of the same task</summary>
    public void Plan(ServerTask task, DateTimeOffset at)
    {
        TaskCompletionSource changed;
        lock (_lock)
        {
            if (_planned.TryGetValue(task.Key, out var existing) && existing.At <= at)
            {
                return;
            }
            _planned[task.Key] = (task, at);
            changed = _changed;
            _changed = NewSignal();
        }
        logger.LogInformation("Task {Task} planned for {At:u}", task.Key, at);
        changed.TrySetResult();
    }

    /// <summary>When the task with this key is planned, or null</summary>
    public DateTimeOffset? PlannedAt(string key)
    {
        lock (_lock)
        {
            return _planned.TryGetValue(key, out var plan) ? plan.At : null;
        }
    }

    /// <summary>Queues the tasks due at <paramref name="now"/>; returns when the next one is due (null: none planned)</summary>
    public DateTimeOffset? QueueDue(DateTimeOffset now)
    {
        List<ServerTask> due = [];
        DateTimeOffset? next = null;
        lock (_lock)
        {
            foreach (var (key, plan) in _planned.ToList())
            {
                if (plan.At <= now)
                {
                    _planned.Remove(key);
                    due.Add(plan.Task);
                }
                else if (next is null || plan.At < next)
                {
                    next = plan.At;
                }
            }
        }
        foreach (var task in due)
        {
            queue.Enqueue(task);
        }
        return next;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                Task changed;
                lock (_lock)
                {
                    changed = _changed.Task;
                }
                var next = QueueDue(clock.GetUtcNow());
                if (next is null)
                {
                    await changed.WaitAsync(stoppingToken);
                    continue;
                }
                // a timer for the next plan, or earlier when a sooner one is planned meanwhile
                using var wake = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var delay = Task.Delay(Max(next.Value - clock.GetUtcNow(), TimeSpan.Zero), clock, wake.Token);
                await Task.WhenAny(delay, changed.WaitAsync(stoppingToken));
                await wake.CancelAsync();
                stoppingToken.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutdown
        }
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
