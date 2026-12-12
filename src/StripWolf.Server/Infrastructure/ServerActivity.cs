using StripWolf.Server.Configuration;

namespace StripWolf.Server.Infrastructure;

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
    private int _interactive;
    private long _lastActivityTicks;
    private long _lastInteractiveTicks;

    /// <summary>1 when something ran since <see cref="TakePending"/> was last called (startup counts as work)</summary>
    private int _pending = 1;

    public ServerActivity(StripWolfOptions options, TimeProvider clock)
    {
        _clock = clock;
        InteractiveQuiet = TimeSpan.FromMilliseconds(Math.Clamp(options.InteractiveQuietMilliseconds, 0, 60_000));
        _lastActivityTicks = clock.GetUtcNow().UtcTicks;
        _lastInteractiveTicks = long.MinValue / 2;
    }

    /// <summary>How long after the last interactive request background work stays slowed down; zero turns yielding off</summary>
    public TimeSpan InteractiveQuiet { get; }

    /// <summary>Marks the start of background work (or of a request that is not interactive); dispose the result when it is done</summary>
    public Work Begin()
    {
        Interlocked.Increment(ref _busy);
        return new Work(this, interactive: false);
    }

    /// <summary>Marks the start of a request; dispose the result when the response is done</summary>
    public Work BeginRequest(bool interactive)
    {
        Interlocked.Increment(ref _busy);
        if (interactive)
        {
            Interlocked.Increment(ref _interactive);
        }
        return new Work(this, interactive);
    }

    /// <summary>A running request or piece of work</summary>
    public readonly struct Work(ServerActivity activity, bool interactive) : IDisposable
    {
        public void Dispose() => activity?.End(interactive);
    }

    private void End(bool interactive)
    {
        var now = _clock.GetUtcNow().UtcTicks;
        Volatile.Write(ref _lastActivityTicks, now);
        Volatile.Write(ref _pending, 1);
        if (interactive)
        {
            Volatile.Write(ref _lastInteractiveTicks, now);
            Interlocked.Decrement(ref _interactive);
        }
        Interlocked.Decrement(ref _busy);
    }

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

    /// <summary>true when something ran since the last call to <see cref="TakePending"/></summary>
    public bool HasPending => Volatile.Read(ref _pending) != 0;

    /// <summary>Clears <see cref="HasPending"/></summary>
    public void TakePending() => Volatile.Write(ref _pending, 0);
}

/// <summary>
/// Counts every request for <see cref="ServerActivity"/> (first in the pipeline). Interactive: the reads (GET, HEAD) a person or an
/// app waits for, pages and the browser client's files included. Writes (saving read progress, starting a scan, creating a library)
/// count as activity but not as interactive: nobody waits for something to show, and a scan started by a request should not begin
/// slowed down; so do reads marked <c>X-StripWolf-Refresh</c> (the browser reloading a page after a live update during a scan) and
/// the monitoring reads (<see cref="IsMonitoring"/>: the progress, counts and states that admin pages poll while a scan or a
/// conversion runs), so watching a scan never slows it down.
/// Not counted at all: the health probes (<c>/health</c>, <c>/alive</c>), so a container health check neither keeps the server from
/// trimming its memory nor slows a scan, the event streams (<c>/sse/v1/events</c>), which stay open for hours, and the server status
/// (<c>GET /api/stripwolf/v1/server</c>), which must not change the activity it reports.
/// </summary>
public sealed class ActivityMiddleware(RequestDelegate next, ServerActivity activity)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        // an event stream stays open for as long as a browser tab does: it must neither keep scans slowed down nor the trimmer away
        // nor must the admin's server status, which reports what the trimmer and the scans do (it reads no database and no book)
        if (path.StartsWithSegments("/health") || path.StartsWithSegments("/alive") || path.StartsWithSegments("/sse") || IsServerStatus(context.Request))
        {
            await next(context);
            return;
        }
        var method = context.Request.Method;
        // the browser reloading a page after a live update (X-StripWolf-Refresh) is a read nobody waits for
        var interactive = (HttpMethods.IsGet(method) || HttpMethods.IsHead(method)) && !context.Request.Headers.ContainsKey("X-StripWolf-Refresh")
            && !IsMonitoring(path);
        using var work = activity.BeginRequest(interactive);
        await next(context);
    }

    /// <summary><c>GET /api/stripwolf/v1/server</c>: the server status page, not counted at all</summary>
    public static bool IsServerStatus(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) && request.Path.Equals("/api/stripwolf/v1/server", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The reads that only watch background work and are polled while it runs, by any client and with or without
    /// <c>X-StripWolf-Refresh</c>: scan and task progress (<c>tasks/progress</c>), the library card totals (<c>libraries/stats</c>), the
    /// conversion overview and a book's conversion state, and a pairing's state
    /// </summary>
    public static bool IsMonitoring(PathString path)
    {
        if (!path.StartsWithSegments("/api/stripwolf/v1", out var rest) || !rest.HasValue)
        {
            return false;
        }
        var segments = rest.Value!.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments switch
        {
            ["tasks", ..] => true,
            ["libraries", "stats"] => true,
            ["conversions"] => true,
            ["books", _, "conversion"] => true,
            ["pairing", _] => true,
            _ => false,
        };
    }
}
