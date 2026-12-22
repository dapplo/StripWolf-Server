namespace StripWolf.Server.Web.Infrastructure;

/// <summary>
/// Feeds the <see cref="AccessLog"/> (docs/access-log.md), right after the authentication: a request with a signed-in user only
/// marks its address as one that signed in; every other request (the sign-in page, the client's files, wrong passwords and API
/// keys, scanners probing <c>/wp-login.php</c>) is noted with its answer's status once it is written. The container's own health
/// probes from the machine itself (<c>/health</c>, <c>/alive</c> from loopback) are not noted. Nothing is noted while the access
/// log is off.
/// </summary>
public sealed class AccessLogMiddleware(RequestDelegate next, AccessLog log)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!log.Enabled)
        {
            await next(context);
            return;
        }
        var address = context.Connection.RemoteIpAddress;
        if (context.User.Identity?.IsAuthenticated == true)
        {
            log.NoteSignedIn(address);
            await next(context);
            return;
        }
        var path = context.Request.Path;
        if ((path.StartsWithSegments("/health") || path.StartsWithSegments("/alive")) && address is not null && System.Net.IPAddress.IsLoopback(address))
        {
            await next(context);
            return;
        }
        var status = 500;
        try
        {
            await next(context);
            status = context.Response.StatusCode;
        }
        catch (ServiceException exception)
        {
            // answered by ApiErrorMiddleware further out
            status = exception.Status;
            throw;
        }
        catch (BadHttpRequestException exception)
        {
            status = exception.StatusCode;
            throw;
        }
        finally
        {
            Note(context, address, path, status);
        }
    }

    private void Note(HttpContext context, System.Net.IPAddress? address, PathString path, int status)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            // signed in by the endpoint's own policy (a helper's key, docs/helpers.md)
            log.NoteSignedIn(address);
            return;
        }
        var failed = context.FailedSignIn(out var account);
        var agent = context.Request.Headers.UserAgent.ToString();
        log.Record(new AccessRequest(address, context.Request.Method, path.Value ?? "/", status, agent.Length > 0 ? agent : null, failed, account));
    }
}
