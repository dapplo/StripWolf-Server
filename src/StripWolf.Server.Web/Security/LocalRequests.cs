using System.Net;

namespace StripWolf.Server.Web.Security;

/// <summary>Requests from the computer the program runs on</summary>
public static class LocalRequests
{
    /// <summary>
    /// The request came from this computer, to a name only this computer answers to (a web page elsewhere can point a name of its own
    /// at 127.0.0.1, DNS rebinding), and not through a proxy that says so
    /// </summary>
    public static bool IsLocal(HttpContext context)
    {
        var headers = context.Request.Headers;
        // no address: an in-process connection (the tests' server)
        return (context.Connection.RemoteIpAddress is not { } address || IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address))
            && IsLocalName(context.Request.Host.Host)
            && !headers.ContainsKey("X-Forwarded-For") && !headers.ContainsKey("Forwarded");
    }

    private static bool IsLocalName(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));
}
