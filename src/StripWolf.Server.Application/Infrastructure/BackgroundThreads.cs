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

    private readonly object _lock = new();
    private readonly Queue<Task> _queue = new();
    private readonly int _max;
    private int _threads;
    private int _idle;

    /// <summary>Creates the scheduler; no thread is started before work arrives</summary>
    public BackgroundThreads(int maxThreads)
    {
        _max = Math.Clamp(maxThreads, 1, 64);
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
        lock (_lock)
        {
            _queue.Enqueue(task);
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
            return [.. _queue];
        }
    }

    private void Loop()
    {
        LowerCurrentThread();
        while (true)
        {
            Task task;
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
                task = _queue.Dequeue();
            }
            TryExecuteTask(task);
        }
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
