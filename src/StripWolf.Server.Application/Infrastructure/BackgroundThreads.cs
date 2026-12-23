using System.Diagnostics;
using System.Runtime.InteropServices;

namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// Dedicated threads at a lower CPU priority for the background work that computes for a while without awaiting: a scan's book
/// analysis, file hashing and cover decoding, and the image encoding of conversions. Two reasons:
/// <list type="bullet">
/// <item>Running it on the thread pool takes the pool's threads from requests. The pool has as many threads as cores to start with
/// and adds one only every half second or so when all are busy: on a small NAS a reader's page request waited for that.</item>
/// <item>The threads run below normal priority (Windows: <see cref="ThreadPriority.BelowNormal"/>; Linux, where .NET's priority does
/// nothing: nice 10 per thread through <c>setpriority</c>), so when the CPU is busy the kernel gives requests the time first. Their
/// I/O goes in the lowest best-effort class (<c>ioprio_set</c>; honoured by the BFQ scheduler).</item>
/// </list>
/// Threads are started when work is queued (at most <see cref="MaximumConcurrencyLevel"/>) and end after a minute without work, so an
/// idle server holds none. Tasks queued here never run inline on another thread. Continuations of awaited tasks go back to the pool.
/// <para>
/// While the server runs warm (<see cref="BackgroundPause.SlowedForHeat"/>, the <see cref="TemperatureGuard"/>) the threads rest after
/// each piece of work as long as it took (at most <see cref="MaxRest"/>), and no thread starts the next piece before that rest is
/// over, nor while another thread works: one piece at a time, and the processor works about half the time and can cool down. This covers every kind of background work that computes (scans,
/// hashing, covers, conversions, barcodes, OCR) in one place; the pieces are short (a page, a file), so the rests are too.
/// </para>
/// <para>
/// With a processor limit (<see cref="CpuLimiter"/>) a thread also rests before a piece of work while the server has used more than its
/// share, at most <see cref="MaxRest"/>; not for what a person asked for directly (<see cref="BackgroundPause.ExemptsThisFlow"/>).
/// </para>
/// </summary>
public sealed partial class BackgroundThreads : TaskScheduler
{
    /// <summary>The nice value of the threads on Linux (0 normal, 19 lowest): CFS gives a nice-10 thread about a tenth of a nice-0 one</summary>
    public const int Nice = 10;

    /// <summary>
    /// How work is queued here. HideScheduler: code inside the work that starts tasks or a <c>Parallel.For</c> without naming a
    /// scheduler (ImageSharp's row-parallel processing does) must get the thread pool, not this scheduler: it does not run tasks
    /// inline, so the calling thread would block while its own parallel work waited in this queue behind other work.
    /// </summary>
    internal const TaskCreationOptions Options = TaskCreationOptions.DenyChildAttach | TaskCreationOptions.HideScheduler;

    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The longest rest after one piece of work while the server runs warm</summary>
    public static readonly TimeSpan MaxRest = TimeSpan.FromSeconds(30);

    /// <summary>How long a resting thread sleeps before it looks again whether the server is still warm</summary>
    private static readonly TimeSpan RestPoll = TimeSpan.FromSeconds(1);

    /// <summary>The shortest sleep for the processor limit (shorter ones only cost wake-ups)</summary>
    private static readonly TimeSpan MinSleep = TimeSpan.FromMilliseconds(5);

    /// <summary>How often a thread that waits for another one's piece of work looks again</summary>
    private static readonly TimeSpan OthersPoll = TimeSpan.FromMilliseconds(20);

    private readonly object _lock = new();
    private readonly Queue<(Task Task, bool Exempt)> _queue = new();
    private readonly int _max;
    private readonly BackgroundPause? _pause;
    private readonly CpuLimiter? _limiter;
    private int _threads;
    private int _idle;

    /// <summary>Until when (<see cref="Stopwatch.GetTimestamp"/>) no piece of work starts while the server runs warm</summary>
    private long _restUntil;

    /// <summary>Pieces of work running now (counted only with a pause to ask)</summary>
    private int _running;

    /// <summary>Creates the scheduler; no thread is started before work arrives</summary>
    /// <param name="maxThreads">The most threads at the same time</param>
    /// <param name="pause">Tells whether the server runs warm (the threads rest between pieces of work); null: they never rest for that</param>
    /// <param name="limiter">Tells how long to rest to stay within the processor limit; null: there is none</param>
    public BackgroundThreads(int maxThreads, BackgroundPause? pause = null, CpuLimiter? limiter = null)
    {
        _max = Math.Clamp(maxThreads, 1, 64);
        _pause = pause;
        _limiter = limiter;
    }

    /// <inheritdoc />
    public override int MaximumConcurrencyLevel => _max;

    /// <summary>Threads that exist now (for tests and diagnostics)</summary>
    public int ThreadCount
    {
        get
        {
            lock (_lock)
            {
                return _threads;
            }
        }
    }

    /// <summary>Runs <paramref name="work"/> on a background thread</summary>
    public Task<T> Run<T>(Func<T> work, CancellationToken cancellationToken = default) =>
        Task.Factory.StartNew(work, cancellationToken, Options, this);

    /// <summary>Runs <paramref name="work"/> on a background thread</summary>
    public Task Run(Action work, CancellationToken cancellationToken = default) =>
        Task.Factory.StartNew(work, cancellationToken, Options, this);

    /// <inheritdoc />
    protected override void QueueTask(Task task)
    {
        // asked here: the queueing flow is the one that knows (the background thread runs outside it)
        var exempt = _pause?.ExemptsThisFlow == true;
        lock (_lock)
        {
            _queue.Enqueue((task, exempt));
            if (_idle > 0)
            {
                Monitor.Pulse(_lock);
                return;
            }
            if (_threads >= _max)
            {
                return;
            }
            _threads++;
        }
        new Thread(Loop) { IsBackground = true, Name = "StripWolf background" }.Start();
    }

    /// <inheritdoc />
    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

    /// <inheritdoc />
    protected override IEnumerable<Task> GetScheduledTasks()
    {
        lock (_lock)
        {
            return [.. _queue.Select(queued => queued.Task)];
        }
    }

    private void Loop()
    {
        LowerCurrentThread();
        while (true)
        {
            Task task;
            bool exempt;
            lock (_lock)
            {
                while (_queue.Count == 0)
                {
                    _idle++;
                    var signalled = Monitor.Wait(_lock, IdleTimeout);
                    _idle--;
                    if (!signalled && _queue.Count == 0)
                    {
                        _threads--;
                        return;
                    }
                }
                (task, exempt) = _queue.Dequeue();
            }
            if (!exempt)
            {
                RestWhileOverLimit();
            }
            if (_pause is null)
            {
                TryExecuteTask(task);
                continue;
            }
            if (!WaitWhileWarm())
            {
                Interlocked.Increment(ref _running);
            }
            var start = Stopwatch.GetTimestamp();
            try
            {
                TryExecuteTask(task);
                if (_pause.SlowedForHeat)
                {
                    var end = Stopwatch.GetTimestamp();
                    var rest = Math.Min(end - start, (long)(MaxRest.TotalSeconds * Stopwatch.Frequency));
                    // the latest end of a rest wins: several threads that worked side by side rest until the last of them is done
                    var until = end + rest;
                    var current = Volatile.Read(ref _restUntil);
                    while (until > current && Interlocked.CompareExchange(ref _restUntil, until, current) is var seen && seen != current)
                    {
                        current = seen;
                    }
                }
            }
            finally
            {
                // only after the rest is set: work queued the moment this piece completed must not slip in before it
                Interlocked.Decrement(ref _running);
            }
        }
    }

    /// <summary>Sleeps while the server has used more than the processor limit allows, at most <see cref="MaxRest"/></summary>
    private void RestWhileOverLimit()
    {
        if (_limiter is null)
        {
            return;
        }
        var started = Stopwatch.GetTimestamp();
        // asked again after each sleep: other threads worked meanwhile, or the limit was changed
        while (_limiter.Rest() is var rest && rest > TimeSpan.Zero)
        {
            var left = MaxRest - Stopwatch.GetElapsedTime(started);
            if (left <= TimeSpan.Zero)
            {
                return;
            }
            rest = rest < RestPoll ? rest : RestPoll;
            rest = rest > MinSleep ? rest : MinSleep;
            Thread.Sleep(rest < left ? rest : left);
        }
    }

    /// <summary>
    /// While the server runs warm: sleeps until no other piece of work runs and the rest after the last one is over (one piece at a
    /// time), or the server is no longer warm. Waiting for a running piece ends after <see cref="MaxRest"/> at the latest, so work that
    /// waits for other background work can never hold the threads up for good. True when it counted this thread's piece as running
    /// (taking the one turn at once, so two threads never both see the other idle).
    /// </summary>
    private bool WaitWhileWarm()
    {
        var waitedForOthers = TimeSpan.Zero;
        while (_pause!.SlowedForHeat)
        {
            var remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), Volatile.Read(ref _restUntil));
            if (remaining > TimeSpan.Zero)
            {
                Thread.Sleep(remaining < RestPoll ? remaining : RestPoll);
                continue;
            }
            if (Interlocked.CompareExchange(ref _running, 1, 0) == 0)
            {
                return true;
            }
            if (waitedForOthers >= MaxRest)
            {
                return false;
            }
            Thread.Sleep(OthersPoll);
            waitedForOthers += OthersPoll;
        }
        return false;
    }

    /// <summary>
    /// Runs one long piece of work (a backup's check, checksum and zip) on a new thread of its own at the background priority (see
    /// <see cref="LowerCurrentThread"/>), so it neither holds a pool thread for minutes nor competes with requests for the processor
    /// </summary>
    public static Task<T> RunLowered<T>(Func<T> work, string name)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            LowerCurrentThread();
            try
            {
                done.SetResult(work());
            }
            catch (Exception exception)
            {
                done.SetException(exception);
            }
        }) { IsBackground = true, Name = name }.Start();
        return done.Task;
    }

    /// <summary>
    /// Lowers the calling thread's CPU priority (and on Linux its I/O priority). Best effort: failures are ignored. Returns the
    /// nice value the thread has afterwards on Linux, else 0.
    /// </summary>
    public static int LowerCurrentThread()
    {
        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        }
        catch (Exception exception) when (exception is ThreadStateException or PlatformNotSupportedException)
        {
            // not supported here
        }
        if (!OperatingSystem.IsLinux())
        {
            return 0;
        }
        try
        {
            var tid = GetTid();
            _ = SetPriority(PrioProcess, (uint)tid, Nice);
            if (RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64)
            {
                // IOPRIO_PRIO_VALUE(IOPRIO_CLASS_BE, 7): the lowest best-effort level
                _ = Syscall(RuntimeInformation.ProcessArchitecture == Architecture.X64 ? 251 : 30, IoprioWhoProcess, tid, (2 << 13) | 7);
            }
            return GetPriority(PrioProcess, (uint)tid);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    }

    private const int PrioProcess = 0;
    private const int IoprioWhoProcess = 1;

    [LibraryImport("libc.so.6", EntryPoint = "gettid")]
    private static partial int GetTid();

    [LibraryImport("libc.so.6", EntryPoint = "setpriority")]
    private static partial int SetPriority(int which, uint who, int priority);

    [LibraryImport("libc.so.6", EntryPoint = "getpriority")]
    private static partial int GetPriority(int which, uint who);

    [LibraryImport("libc.so.6", EntryPoint = "syscall")]
    private static partial long Syscall(long number, int which, int who, int priority);
}
