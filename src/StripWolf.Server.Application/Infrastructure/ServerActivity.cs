
namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// What the server is doing, counted once for two consumers: the <see cref="IdleTrimmer"/> (nothing ran for a while: give memory
/// back) and background work that should make way for people (<see cref="IsInteractive"/>: someone is reading or browsing now).
/// Requests are counted by <see cref="ActivityMiddleware"/> (first in the pipeline; health probes do not count), background work
/// (each task of the task worker, each conversion) with <see cref="Begin"/>. A request is interactive while it runs and for
/// <see cref="InteractiveQuiet"/> after it ended (<c>StripWolf:InteractiveQuietMilliseconds</c>), so a reader turning pages every few
/// seconds keeps background work slowed down between the turns. Two or three interlocked operations per request.
/// </summary>
public sealed class ServerActivity
{
    private readonly TimeProvider _clock;
    private int _busy;
    private int _background;
    private int _interactive;
    private long _lastBackgroundTicks;
    private long _lastActivityTicks;
    private long _lastInteractiveTicks;

    /// <summary>1 when something ran since <see cref="TakePending"/> was last called (startup counts as work)</summary>
    private int _pending = 1;

    public ServerActivity(StripWolfOptions options, TimeProvider clock)
    {
        _clock = clock;
        _options = options;
        _lastActivityTicks = clock.GetUtcNow().UtcTicks;
        _lastBackgroundTicks = _lastActivityTicks;
        _lastInteractiveTicks = long.MinValue / 2;
    }

    /// <summary>How long after the last interactive request background work stays slowed down; zero turns yielding off</summary>
    public TimeSpan InteractiveQuiet => TimeSpan.FromMilliseconds(Math.Clamp(_options.InteractiveQuietMilliseconds, 0, 60_000));

    // read every time: an admin may change the setting while the server runs (ServerSettings)
    private readonly StripWolfOptions _options;

    /// <summary>Marks the start of background work (or of a request that is not interactive); dispose the result when it is done</summary>
    public Work Begin()
    {
        Interlocked.Increment(ref _busy);
        Interlocked.Increment(ref _background);
        return new Work(this, interactive: false, background: true);
    }

    /// <summary>Marks the start of a request; dispose the result when the response is done</summary>
    public Work BeginRequest(bool interactive)
    {
        Interlocked.Increment(ref _busy);
        if (interactive)
        {
            Interlocked.Increment(ref _interactive);
        }
        return new Work(this, interactive, background: false);
    }

    /// <summary>A running request or piece of work</summary>
    public readonly struct Work(ServerActivity activity, bool interactive, bool background) : IDisposable
    {
        public void Dispose() => activity?.End(interactive, background);
    }

    private void End(bool interactive, bool background)
    {
        var now = _clock.GetUtcNow().UtcTicks;
        Volatile.Write(ref _lastActivityTicks, now);
        Volatile.Write(ref _pending, 1);
        if (background)
        {
            Volatile.Write(ref _lastBackgroundTicks, now);
            Interlocked.Decrement(ref _background);
        }
        if (interactive)
        {
            Volatile.Write(ref _lastInteractiveTicks, now);
            Interlocked.Decrement(ref _interactive);
        }
        Interlocked.Decrement(ref _busy);
    }

    private InteractiveSource? _lastSource;

    /// <summary>
    /// Records who made the latest interactive request (<see cref="ActivityMiddleware"/>), so an admin can see what slows a scan down
    /// (<see cref="LastInteractive"/>). One reference write per interactive request.
    /// </summary>
    public void NoteInteractive(InteractiveSource source) => Volatile.Write(ref _lastSource, source);

    /// <summary>Who made the latest interactive request while <see cref="IsInteractive"/>, otherwise null</summary>
    public InteractiveSource? LastInteractive => IsInteractive ? Volatile.Read(ref _lastSource) : null;

    /// <summary>true while an interactive request runs or ended less than <see cref="InteractiveQuiet"/> ago</summary>
    public bool IsInteractive => InteractiveRemaining > TimeSpan.Zero;

    /// <summary>How long the server stays interactive if no further request comes (the whole quiet period while one runs)</summary>
    public TimeSpan InteractiveRemaining
    {
        get
        {
            if (InteractiveQuiet <= TimeSpan.Zero)
            {
                return TimeSpan.Zero;
            }
            if (Volatile.Read(ref _interactive) > 0)
            {
                return InteractiveQuiet;
            }
            var left = Volatile.Read(ref _lastInteractiveTicks) + InteractiveQuiet.Ticks - _clock.GetUtcNow().UtcTicks;
            return left > 0 ? TimeSpan.FromTicks(left) : TimeSpan.Zero;
        }
    }

    /// <summary>true while a request or background work runs</summary>
    public bool IsBusy => Volatile.Read(ref _busy) != 0;

    /// <summary>How long nothing has run (zero while something runs)</summary>
    public TimeSpan IdleFor => IsBusy ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Max(0, _clock.GetUtcNow().UtcTicks - Volatile.Read(ref _lastActivityTicks)));

    /// <summary>How long no background work has run (zero while some runs); requests do not count</summary>
    public TimeSpan BackgroundIdleFor => Volatile.Read(ref _background) != 0
        ? TimeSpan.Zero
        : TimeSpan.FromTicks(Math.Max(0, _clock.GetUtcNow().UtcTicks - Volatile.Read(ref _lastBackgroundTicks)));

    /// <summary>true when something ran since the last call to <see cref="TakePending"/></summary>
    public bool HasPending => Volatile.Read(ref _pending) != 0;

    /// <summary>Clears <see cref="HasPending"/></summary>
    public void TakePending() => Volatile.Write(ref _pending, 0);
}

/// <summary>
/// Who made an interactive request: <paramref name="Client"/> is how it signed in (<c>browser</c>: the browser client's session
/// cookie, <c>apiKey</c>: an API key, as the StripWolf app uses, <c>basic</c>: a user name and password, as Komga apps use,
/// <c>anonymous</c>: not signed in), <paramref name="User"/> the user's e-mail (null when anonymous), <paramref name="Agent"/> the
/// first product of the <c>User-Agent</c> (null for browsers, whose agents all start with Mozilla), <paramref name="Request"/> the
/// method and path without the query, <paramref name="Address"/> the caller's IP address (behind a proxy the proxy's, unless forwarded
/// headers are on).
/// </summary>
public sealed record InteractiveSource(string Client, string? User, string? Agent, string Request, string? Address = null);
