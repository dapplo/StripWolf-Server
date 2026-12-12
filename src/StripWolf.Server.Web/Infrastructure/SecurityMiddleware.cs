using Microsoft.AspNetCore.Hosting;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace StripWolf.Server.Web.Infrastructure;

/// <summary>
/// Security headers on every response (see docs/architecture.md, "Headers"). The Content-Security-Policy allows same-origin
/// scripts, WebAssembly (<c>'wasm-unsafe-eval'</c>, Blazor) and, by hash, the inline scripts of the client's <c>index.html</c>
/// (the import map the build writes there), read once at startup.
/// </summary>
public sealed partial class SecurityHeadersMiddleware(RequestDelegate next, IWebHostEnvironment environment)
{
    private const string PolicyTemplate =
        "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'{0}; style-src 'self'; img-src 'self' blob: data:; " +
        "connect-src 'self'; font-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    private readonly string _policy = string.Format(System.Globalization.CultureInfo.InvariantCulture, PolicyTemplate, InlineScriptHashes(environment));

    /// <summary>The policy in use</summary>
    public string ContentSecurityPolicy => _policy;

    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers.XFrameOptions = "DENY";
        headers.ContentSecurityPolicy = _policy;
        if (IsPotentiallyTrustworthy(context.Request))
        {
            // Browsers ignore this header on plain HTTP other than localhost (and log a console error about it)
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
        }
        return next(context);
    }

    /// <summary>
    /// True when the browser treats the request's origin as a secure context: HTTPS (also behind a reverse proxy with forwarded
    /// headers), or plain HTTP to localhost or a loopback address. Plain HTTP to a host name or a LAN address is not.
    /// </summary>
    public static bool IsPotentiallyTrustworthy(HttpRequest request)
    {
        if (request.IsHttps)
        {
            return true;
        }
        var host = request.Host.Host;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var address) && System.Net.IPAddress.IsLoopback(address);
    }

    private static string InlineScriptHashes(IWebHostEnvironment environment)
    {
        try
        {
            var file = environment.WebRootFileProvider.GetFileInfo("index.html");
            if (!file.Exists)
            {
                return "";
            }
            string html;
            using (var reader = new StreamReader(file.CreateReadStream(), Encoding.UTF8))
            {
                html = reader.ReadToEnd();
            }
            var hashes = new StringBuilder();
            foreach (Match match in InlineScript().Matches(html))
            {
                var content = match.Groups[1].Value;
                if (content.Length == 0)
                {
                    continue;
                }
                hashes.Append(" 'sha256-").Append(Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(content)))).Append('\'');
            }
            return hashes.ToString();
        }
        catch (IOException)
        {
            return "";
        }
    }

    [GeneratedRegex("<script(?![^>]*\\ssrc=)[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex InlineScript();
}

/// <summary>
/// CSRF rule: a request authenticated by the session cookie with an unsafe method must carry
/// <c>X-Requested-With: XMLHttpRequest</c> (a header a cross-site form cannot set). API key and Basic requests are not affected.
/// Runs after authentication.
/// </summary>
public sealed class CsrfMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (context.CurrentUserOrNull() is { Kind: AuthKind.Cookie }
            && !(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method) || HttpMethods.IsOptions(context.Request.Method))
            && !context.Request.IsXmlHttpRequest())
        {
            return ApiErrors.WriteAsync(context, StatusCodes.Status403Forbidden, "Missing X-Requested-With header");
        }
        return next(context);
    }
}

/// <summary>
/// Caching of the browser client's files. The client is built without asset fingerprinting (Blazor's import map would need an
/// inline script, which the CSP forbids), so every non-fingerprinted file (<c>index.html</c>, <c>_framework/*</c>, scripts, styles,
/// icons) must be revalidated on each use: <c>Cache-Control: no-cache</c> with the ETag the static file handlers send, so an
/// unchanged file costs a 304. Fingerprinted copies (<c>immutable</c>) and API responses keep their own headers.
/// </summary>
public sealed class ClientCacheMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (!ApiErrors.IsApiPath(context) && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
        {
            context.Response.OnStarting(static state =>
            {
                var response = ((HttpContext)state).Response;
                if (response.StatusCode is 200 or 304 && !response.Headers.CacheControl.ToString().Contains("immutable", StringComparison.Ordinal))
                {
                    response.Headers.CacheControl = "no-cache";
                }
                return Task.CompletedTask;
            }, context);
        }
        return next(context);
    }
}
