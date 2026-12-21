namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// The parallelism of one background job (a scan analyzing books with several workers): each worker takes a turn per item with
/// <see cref="EnterAsync"/>. While <see cref="ServerActivity.IsInteractive"/> only one turn runs at a time, otherwise up to
/// <see cref="Workers"/>; the other workers wait until the item ahead of them is done or the server is quiet again. One worker always
/// keeps going, so background work is slowed down by readers but never stopped, however often a client polls. While the server runs
/// warm (<see cref="BackgroundPause.SlowedForHeat"/>, the <see cref="TemperatureGuard"/>) also only one turn runs. Only a
/// <see cref="BackgroundPause"/> stops it (an admin's, or the guard's when the server is hot): then no turn starts until the work is
/// resumed.
/// </summary>
public sealed class BackgroundThrottle
{
    /// <summary>Longest wait before a waiting worker looks again (the quiet period may end without a release)</summary>
    private static readonly TimeSpan MaxPoll = TimeSpan.FromMilliseconds(250);

    private readonly ServerActivity _activity;
    private readonly TimeProvider _clock;
    private readonly BackgroundPause? _pause;
    private readonly object _lock = new();
    private TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _running;
    private int _slowed;
    private int _paused;

    public BackgroundThrottle(ServerActivity activity, TimeProvider clock, int workers, BackgroundPause? pause = null)
    {
        _activity = activity;
        _clock = clock;
        _pause = pause;
        Workers = Math.Max(1, workers);
    }

    /// <summary>Turns at a time while nobody uses the server</summary>
    public int Workers { get; }

    /// <summary>Turns running now</summary>
    public int Running
    {
        get
        {
            lock (_lock)
            {
                return _running;
            }
        }
    }

    /// <summary>Turns allowed now: one while the server is interactive or warm, else <see cref="Workers"/></summary>
    public int Allowed => _activity.IsInteractive || _pause?.SlowedForHeat == true ? 1 : Workers;

    /// <summary>A turn had to wait because someone used the server (fewer turns than <see cref="Workers"/> were allowed)</summary>
    public bool Slowed => Volatile.Read(ref _slowed) != 0;

    /// <summary>A turn had to wait for an admin's pause</summary>
    public bool Paused => Volatile.Read(ref _paused) != 0;

    /// <summary>Who made the latest request that slows background work down now, null while nobody does</summary>
    public InteractiveSource? Reader => _activity.LastInteractive;

    /// <summary>Waits for a turn (and while the background work is paused); dispose the result when the item is done</summary>
    public async ValueTask<Turn> EnterAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (_pause is not null)
            {
                if (_pause.HoldsThisFlow)
                {
                    Volatile.Write(ref _paused, 1);
                }
                await _pause.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            Task released;
            lock (_lock)
            {
                var allowed = Allowed;
                if (_running < allowed)
                {
                    _running++;
                    return new Turn(this);
                }
                if (allowed < Workers && _activity.IsInteractive)
                {
                    _slowed = 1;
                }
                released = _released.Task;
            }
            var wait = _activity.InteractiveRemaining;
            wait = wait <= TimeSpan.Zero || wait > MaxPoll ? MaxPoll : wait;
            await Task.WhenAny(released, Task.Delay(wait, _clock, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private void Exit()
    {
        TaskCompletionSource released;
        lock (_lock)
        {
            _running--;
            released = _released;
            _released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        released.TrySetResult();
    }

    /// <summary>A running item; dispose it once</summary>
    public sealed class Turn : IDisposable
    {
        private BackgroundThrottle? _throttle;

        internal Turn(BackgroundThrottle throttle) => _throttle = throttle;

        public void Dispose() => Interlocked.Exchange(ref _throttle, null)?.Exit();
    }
}
