using System.Collections.Concurrent;
using System.Diagnostics;

namespace StripWolf.Server.Web.Infrastructure;

/// <summary>
/// The requests that wait for their answer now (from the start of the pipeline until the response starts), for the stall watchdog:
/// when the server hangs, the log names the requests that wait and since when. A request whose answer took long to start is logged
/// when it starts (<see cref="SlowAnswer"/>). Event streams are not tracked: they stay open for hours.
/// </summary>
public sealed class RequestTracker(ILogger<RequestTracker> logger)
{
    /// <summary>A request whose response started only after this long is logged</summary>
    public static readonly TimeSpan SlowAnswer = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<long, (string Request, long Since)> _waiting = new();
    private long _next;

    /// <summary>The requests that wait for their answer, longest first</summary>
    public IReadOnlyList<(string Request, TimeSpan Waiting)> Waiting =>
        [.. _waiting.Values.Select(request => (request.Request, Stopwatch.GetElapsedTime(request.Since))).OrderByDescending(request => request.Item2)];

    /// <summary>Tracks <paramref name="context"/> until its response starts or the request ends</summary>
    public async Task TrackAsync(HttpContext context, Func<Task> next)
    {
        // the path only: a query can hold search words or a sign-in code
        var request = context.Request.Method + " " + context.Request.Path.Value;
        var id = Interlocked.Increment(ref _next);
        var since = Stopwatch.GetTimestamp();
        _waiting[id] = (request, since);
        context.Response.OnStarting(() =>
        {
            Answered(id, request, since);
            return Task.CompletedTask;
        });
        try
        {
            await next();
        }
        finally
        {
            Answered(id, request, since);
        }
    }

    private void Answered(long id, string request, long since)
    {
        if (!_waiting.TryRemove(id, out _))
        {
            return;
        }
        var took = Stopwatch.GetElapsedTime(since);
        if (took >= SlowAnswer)
        {
            logger.LogWarning("Slow answer: {Request} waited {Seconds:0.0} s", request, took.TotalSeconds);
        }
    }
}
