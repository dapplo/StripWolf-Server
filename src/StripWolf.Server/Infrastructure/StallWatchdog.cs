using System.Diagnostics;
using StripWolf.Server.Persistence;

namespace StripWolf.Server.Infrastructure;

/// <summary>
/// Writes to the log what holds the server up when it stops answering, which nothing else would log: a thread of its own (so it runs
/// when the thread pool does not) checks every second whether the thread pool answers, how long the database's write lock has been
/// held and by what, whether every read connection is busy, and which requests wait for their answer. A stall is reported at most
/// every <see cref="ReportInterval"/> while it lasts, with the running tasks, the CPU and the memory, and its end once. Writes that
/// held the lock for <see cref="Database.SlowWriteThreshold"/> or longer are logged when they end.
/// </summary>
public sealed class StallWatchdog(Database database, RequestTracker requests, TaskQueue queue, BackgroundPause pause, ILogger<StallWatchdog> logger) : IHostedService, IDisposable
{
    /// <summary>A wait at least this long counts as a stall</summary>
    public static readonly TimeSpan StallAfter = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PoolLagReported = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _stop = new();
    private readonly ManualResetEventSlim _poolAnswered = new(false);
    private Thread? _thread;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        database.SlowWrite += OnSlowWrite;
        _thread = new Thread(Run) { IsBackground = true, Name = "StripWolf stall watchdog" };
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        database.SlowWrite -= OnSlowWrite;
        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // the container was disposed before the host stopped (seen when a test server is disposed): already cancelled by Dispose
        }
        return Task.CompletedTask;
    }

    private void OnSlowWrite(string holder, TimeSpan held) =>
        logger.LogWarning("Database write {Holder} held the write lock for {Seconds:0.0} s; every other write waited", holder, held.TotalSeconds);

    private void Run()
    {
        try
        {
            Watch();
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // stopped while waiting for the thread pool: the wait throws instead of returning. On a thread of its own an exception
            // nobody catches would end the whole process (or, under the test runner, fail the run)
        }
    }

    private void Watch()
    {
        var lastReport = long.MinValue;
        var stalled = false;
        var stallStart = 0L;
        var cpuAt = Stopwatch.GetTimestamp();
        var cpu = CpuTime();
        while (!_stop.IsCancellationRequested)
        {
            // how long a work item waits for a pool thread (requests run there)
            _poolAnswered.Reset();
            var queued = Stopwatch.GetTimestamp();
            ThreadPool.UnsafeQueueUserWorkItem(static state => state.Set(), _poolAnswered, preferLocal: false);
            var answered = _poolAnswered.Wait(StallAfter, _stop.Token);
            var poolLag = Stopwatch.GetElapsedTime(queued);
            if (_stop.IsCancellationRequested)
            {
                break;
            }

            var problems = Problems(answered, poolLag);
            if (problems.Count > 0)
            {
                if (!stalled)
                {
                    stalled = true;
                    stallStart = Stopwatch.GetTimestamp();
                }
                if (Stopwatch.GetElapsedTime(lastReport) >= ReportInterval || lastReport == long.MinValue)
                {
                    lastReport = Stopwatch.GetTimestamp();
                    var now = Stopwatch.GetTimestamp();
                    var cpuNow = CpuTime();
                    var window = Stopwatch.GetElapsedTime(cpuAt, now);
                    var cpuPercent = window > TimeSpan.Zero ? (cpuNow - cpu) / window / Environment.ProcessorCount * 100 : 0;
                    cpuAt = now;
                    cpu = cpuNow;
                    var running = queue.Running().Select(task => task.Key).ToList();
                    var tasks = running.Count == 0 ? "none" : string.Join(", ", running) + (pause.IsPaused ? " (paused)" : "");
                    logger.LogWarning(
                        "The server is held up: {Problems}. Running tasks: {Tasks}, {Queued} queued; CPU {Cpu:0}% of {Cores} cores; GC heap {Heap} MiB; {Threads} pool threads, {WorkItems} work items waiting",
                        string.Join("; ", problems), tasks, queue.Pending - running.Count, cpuPercent, Environment.ProcessorCount,
                        GC.GetTotalMemory(false) / (1024 * 1024), ThreadPool.ThreadCount, ThreadPool.PendingWorkItemCount);
                }
            }
            else if (stalled)
            {
                stalled = false;
                lastReport = long.MinValue;
                logger.LogInformation("The server answers again after {Seconds:0} s", Stopwatch.GetElapsedTime(stallStart).TotalSeconds);
            }
            if (answered)
            {
                _stop.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(1));
            }
        }
    }

    private List<string> Problems(bool poolAnswered, TimeSpan poolLag)
    {
        var problems = new List<string>();
        if (!poolAnswered)
        {
            problems.Add($"the thread pool has not run a work item for {poolLag.TotalSeconds:0} s");
        }
        else if (poolLag >= PoolLagReported)
        {
            problems.Add($"the thread pool took {poolLag.TotalSeconds:0.0} s to run a work item");
        }
        if (database.CurrentWrite is { } write && write.Held >= StallAfter)
        {
            problems.Add($"database write {write.Holder} holds the write lock for {write.Held.TotalSeconds:0} s, {write.Waiting} writes wait");
        }
        var reads = database.ActiveReads;
        if (reads.Count >= database.MaxReaders && reads[^1].Running >= StallAfter)
        {
            problems.Add("every database read connection is busy for " + reads[^1].Running.TotalSeconds.ToString("0") + " s: "
                + string.Join(", ", reads.Select(read => $"{read.Caller} {read.Running.TotalSeconds:0} s")));
        }
        var waiting = requests.Waiting;
        var slow = waiting.Where(request => request.Waiting >= StallAfter).ToList();
        if (slow.Count > 0)
        {
            problems.Add($"{slow.Count} requests wait for an answer, the longest {slow[0].Waiting.TotalSeconds:0} s: "
                + string.Join(", ", slow.Take(3).Select(request => request.Request)));
        }
        return problems;
    }

    private static TimeSpan CpuTime()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return process.TotalProcessorTime;
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return TimeSpan.Zero;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        // the thread must be out of its waits before their handles go: it leaves within moments of the cancel
        _thread?.Join(TimeSpan.FromSeconds(5));
        _stop.Dispose();
        _poolAnswered.Dispose();
    }
}
