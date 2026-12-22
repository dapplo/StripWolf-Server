
namespace StripWolf.Server.Web.Infrastructure;

/// <summary>
/// Counts every request for <see cref="ServerActivity"/> (first in the pipeline). Interactive: the reads (GET, HEAD) a person or an
/// app waits for, pages and the browser client's files included. Writes (saving read progress, starting a scan, creating a library)
/// count as activity but not as interactive: nobody waits for something to show, and a scan started by a request should not begin
/// slowed down; so do reads marked <c>X-StripWolf-Refresh</c> (the browser reloading a page after a live update during a scan, and
/// every request of the browser's admin pages: <c>X-StripWolf-Refresh: admin</c>, or the query parameter <c>refresh=admin</c> on
/// the images they show) and the monitoring reads (<see cref="IsMonitoring"/>: every admin API read under
/// <c>/api/stripwolf/v1/admin</c>, which only the admin pages make, and the states that clients poll while a conversion, a pairing
/// or another server's sync runs), so watching a scan or working in the admin pages never slows it down.
/// Only a signed-in user's read is interactive (<see cref="ReaderActivityMiddleware"/>, right after the authentication): health
/// checkers, internet scanners and the login page are not readers. For each interactive request it notes who made it
/// (<see cref="ServerActivity.NoteInteractive"/>): the scan progress names it, so an admin sees what slows a scan down.
/// Not counted at all: the health probes (<c>/health</c>, <c>/alive</c>), so a container health check neither keeps the server from
/// trimming its memory nor slows a scan, the event streams (<c>/sse/v1/events</c>), which stay open for hours, and the server status
/// (<c>GET /api/stripwolf/v1/admin/server</c>), which must not change the activity it reports.
/// </summary>
public sealed class ActivityMiddleware(RequestDelegate next, ServerActivity activity, RequestTracker tracker)
{
    public Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        // the event streams stay open for hours; every other request is watched until its answer starts (RequestTracker)
        return path.StartsWithSegments("/sse") || path.Equals("/api/stripwolf/v1/events", StringComparison.OrdinalIgnoreCase)
            ? CountAsync(context)
            : tracker.TrackAsync(context, () => CountAsync(context));
    }

    private async Task CountAsync(HttpContext context)
    {
        var path = context.Request.Path;
        // an event stream stays open for as long as a browser tab does: it must neither keep scans slowed down nor the trimmer away
        // nor must the admin's server status, which reports what the trimmer and the scans do (it reads no database and no book)
        if (path.StartsWithSegments("/health") || path.StartsWithSegments("/alive") || path.StartsWithSegments("/sse") || path.Equals("/api/stripwolf/v1/events", StringComparison.OrdinalIgnoreCase) || IsServerStatus(context.Request))
        {
            await next(context);
            return;
        }
        var method = context.Request.Method;
        // the browser reloading a page after a live update, and the admin pages (X-StripWolf-Refresh), are reads nobody waits for
        var interactive = (HttpMethods.IsGet(method) || HttpMethods.IsHead(method)) && !IsMarkedRefresh(context.Request)
            && !IsMonitoring(path);
        // a read counts as someone waiting only once the authentication named a user (ReaderActivityMiddleware): a reader always
        // signs in, while uptime checkers, scanners from the internet and the login page do not
        using var work = activity.BeginRequest(interactive: false);
        if (interactive)
        {
            context.Items[CandidateKey] = true;
        }
        await next(context);
    }

    private const string CandidateKey = "stripwolf.reader-candidate";

    /// <summary>A read someone waits for (not monitoring, not marked as a refresh) by a signed-in user</summary>
    public static bool IsReader(HttpContext context) =>
        context.Items.ContainsKey(CandidateKey) && context.User.Identity?.IsAuthenticated == true;

    /// <summary>The longest path kept in <see cref="InteractiveSource.Request"/></summary>
    private const int MaxRequestLength = 160;

    /// <summary>The longest product kept in <see cref="InteractiveSource.Agent"/></summary>
    private const int MaxAgentLength = 60;

    /// <summary>
    /// A read the browser marks as one nobody waits for: <c>X-StripWolf-Refresh</c> (any value: <c>live</c> after a live update,
    /// <c>admin</c> from the admin pages), or for images, which carry no headers of their own, <c>refresh=admin</c> in the query of a
    /// StripWolf API path
    /// </summary>
    public static bool IsMarkedRefresh(HttpRequest request) =>
        request.Headers.ContainsKey("X-StripWolf-Refresh")
        || (request.Query.ContainsKey("refresh") && request.Path.StartsWithSegments("/api/stripwolf/v1"));

    /// <summary>Who made the request, for the scan progress (<see cref="InteractiveSource"/>)</summary>
    public static InteractiveSource SourceOf(HttpContext context)
    {
        var user = context.CurrentUserOrNull();
        var client = user?.Kind switch
        {
            AuthKind.Cookie => "browser",
            AuthKind.ApiKey => "apiKey",
            AuthKind.Basic => "basic",
            _ => "anonymous",
        };
        string? agent = null;
        var userAgent = context.Request.Headers.UserAgent.ToString();
        if (userAgent.Length > 0 && !userAgent.StartsWith("Mozilla/", StringComparison.Ordinal))
        {
            var space = userAgent.IndexOf(' ', StringComparison.Ordinal);
            agent = Shorten(space > 0 ? userAgent[..space] : userAgent, MaxAgentLength);
        }
        var request = Shorten(context.Request.Method + " " + context.Request.Path.Value, MaxRequestLength);
        return new InteractiveSource(client, user?.User.Email ?? context.User.Identity?.Name, agent, request,
            context.Connection.RemoteIpAddress is { } address ? (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString() : null);
    }

    private static string Shorten(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";

    /// <summary><c>GET /api/stripwolf/v1/admin/server</c>: the server status page, not counted at all</summary>
    public static bool IsServerStatus(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) && request.Path.Equals("/api/stripwolf/v1/admin/server", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The reads nobody waits for, with or without <c>X-StripWolf-Refresh</c>: the whole admin API (<c>admin/...</c>: scan and task
    /// progress, library totals, conversions, syncs, import folders and their covers, ...), which only the admin pages use, and the
    /// states clients poll while background work runs: a book's conversion, a pairing, other servers' syncs (<c>sync-source</c>) and the helpers (<c>helper</c>)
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
            // administration: progress, totals, conversions, syncs and import folders the admin pages poll, and their images
            ["admin", ..] => true,
            ["books", _, "conversion"] => true,
            ["pairing", _] => true,
            // another server copying books (the sync source API) is a machine, not a reader, and its hours of downloads must not keep
            // scans slowed down
            ["sync-source", ..] => true,
            // nor is a helper's program (docs/helpers.md), which reads pages for the background searches
            ["helper", ..] => true,
            _ => false,
        };
    }
}

/// <summary>
/// The second half of <see cref="ActivityMiddleware"/>, right after the authentication: a read someone waits for by a signed-in user
/// is interactive while it runs (and for the quiet period after), and its caller is noted at once, so a long request (a book
/// download) is named all the time it slows a scan down
/// </summary>
public sealed class ReaderActivityMiddleware(RequestDelegate next, ServerActivity activity)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!ActivityMiddleware.IsReader(context))
        {
            await next(context);
            return;
        }
        activity.NoteInteractive(ActivityMiddleware.SourceOf(context));
        using var work = activity.BeginRequest(interactive: true);
        try
        {
            await next(context);
        }
        finally
        {
            activity.NoteInteractive(ActivityMiddleware.SourceOf(context));
        }
    }
}
