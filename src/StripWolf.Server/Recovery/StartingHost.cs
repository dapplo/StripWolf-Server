using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using StripWolf.Server.Configuration;

namespace StripWolf.Server.Recovery;

/// <summary>
/// The small server that answers while the real one prepares its start (docs/backup.md, "Starting page"): the database check, a
/// restore, the copy before an upgrade and the migrations can take a while on a NAS with a large database. On the same addresses,
/// every page shows that the server is starting (and which step it is in) and opens StripWolf once it is ready; every API path
/// answers 503 with <c>Retry-After</c>, so apps say the server is unavailable instead of failing to connect. Nothing is read from the
/// database and nothing can be changed. It stops right before the real server (or the recovery page) listens.
/// </summary>
public sealed class StartingHost : IAsyncDisposable
{
    /// <summary>The step and time of the start as JSON (only here: the real server answers it like any unknown path, without the header)</summary>
    public const string StatusPath = "/api/stripwolf/v1/starting";

    /// <summary>On every answer of the starting page, so a client can tell it from the real server</summary>
    public const string Header = "X-StripWolf-Starting";

    /// <summary>Seconds a client is asked to wait before it tries again</summary>
    public const int RetryAfterSeconds = 5;

    private readonly WebApplication _app;
    private bool _stopped;

    private StartingHost(WebApplication app) => _app = app;

    /// <summary>Starts the starting page; null (and logged) when it cannot listen, the start then goes on without it</summary>
    /// <param name="args">The command line of the process: it listens where the real server will</param>
    public static async Task<StartingHost?> StartAsync(string[] args, StartupProgress progress, ILogger logger, CancellationToken cancellationToken = default)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [.. args, "--hostBuilder:reloadConfigOnChange=false"] });
        if (ListenAddress.IsUnset(builder.Configuration))
        {
            builder.WebHost.UseUrls(ListenAddress.Default);
        }
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);
        // the real server logs where it listens; the starting page's own "Now listening" lines would only confuse
        // (the configuration names Microsoft.Hosting.Lifetime itself, so a rule for "Microsoft" alone would lose to it)
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
        var app = builder.Build();
        app.Run(context => AnswerAsync(context, progress));
        try
        {
            await app.StartAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.Net.Sockets.SocketException)
        {
            logger.LogWarning("The starting page could not listen ({Reason}); the web interface answers once the server is ready", exception.Message);
            await app.DisposeAsync();
            return null;
        }
        return new StartingHost(app);
    }

    /// <summary>Stops listening, so the real server (or the recovery page) can take the addresses</summary>
    public async Task StopAsync()
    {
        if (_stopped)
        {
            return;
        }
        _stopped = true;
        await _app.StopAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        await _app.DisposeAsync();
    }

    internal static Task AnswerAsync(HttpContext context, StartupProgress progress)
    {
        var response = context.Response;
        response.Headers[Header] = "1";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers.CacheControl = "no-store";
        response.Headers.ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'";
        var path = context.Request.Path;
        if (path.Equals(StatusPath, StringComparison.OrdinalIgnoreCase))
        {
            response.ContentType = "application/json";
            return response.WriteAsync(Json(writer =>
            {
                writer.WriteBoolean("starting", true);
                writer.WriteString("step", progress.Step.ToString());
                writer.WriteNumber("seconds", (long)progress.Elapsed.TotalSeconds);
            }));
        }
        if (path.Equals("/_starting/app.js", StringComparison.Ordinal))
        {
            response.ContentType = "text/javascript; charset=utf-8";
            return response.WriteAsync(Script);
        }
        response.StatusCode = (int)HttpStatusCode.ServiceUnavailable;
        response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        if (path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            response.ContentType = "application/json";
            return response.WriteAsync(Json(writer =>
            {
                writer.WriteNumber("status", (int)HttpStatusCode.ServiceUnavailable);
                writer.WriteString("message", "The server is starting, try again in a moment");
            }));
        }
        response.ContentType = "text/html; charset=utf-8";
        return HttpMethods.IsHead(context.Request.Method) ? Task.CompletedTask
            : response.WriteAsync(Page(StartingTexts.For(context.Request.Headers.AcceptLanguage), progress));
    }

    private static string Json(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    internal static string Page(IReadOnlyDictionary<string, string> texts, StartupProgress progress)
    {
        var json = Json(writer =>
        {
            foreach (var key in StartingTexts.Keys)
            {
                writer.WriteString(key, texts[key]);
            }
        });
        var title = WebUtility.HtmlEncode(texts["Title"]);
        var step = WebUtility.HtmlEncode(texts["Step_" + progress.Step]);
        var seconds = ((long)progress.Elapsed.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        return $$"""
            <!DOCTYPE html>
            <html lang="{{StartingTexts.Language(texts)}}">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="light dark">
            <title>{{title}}</title>
            <link rel="icon" href="data:,">
            <style>
            body { font-family: system-ui, sans-serif; margin: 0; background: Canvas; color: CanvasText; min-height: 100vh; display: grid; place-items: center; }
            main { max-width: 32rem; padding: 2rem 1.25rem; text-align: center; }
            h1 { font-size: 1.4rem; margin: 1.25rem 0 .5rem; }
            .step { font-size: 1.1rem; font-weight: 600; margin: .75rem 0; }
            .muted { opacity: .75; font-size: .92rem; }
            .spinner { width: 2.5rem; height: 2.5rem; margin: 0 auto; border-radius: 50%; border: .3rem solid color-mix(in srgb, CanvasText 15%, transparent);
              border-top-color: #1565c0; animation: spin 1s linear infinite; }
            @keyframes spin { to { transform: rotate(360deg); } }
            @media (prefers-reduced-motion: reduce) { .spinner { animation-duration: 4s; } }
            </style>
            </head>
            <body>
            <main>
            <div class="spinner" aria-hidden="true"></div>
            <h1>{{title}}</h1>
            <p class="step" id="step" role="status">{{step}}</p>
            <p class="muted" id="since" data-seconds="{{seconds}}"></p>
            <p class="muted">{{WebUtility.HtmlEncode(texts["Wait"])}}</p>
            </main>
            <script type="application/json" id="texts">{{json}}</script>
            <script src="/_starting/app.js"></script>
            </body>
            </html>
            """;
    }

    // Polls the status every 2 s: an answer without the starting header comes from the real server, so the page loads again (the
    // same address: the browser lands where it wanted to go). A failed poll is the moment between the two servers.
    private const string Script = """
        "use strict";
        const T = JSON.parse(document.getElementById("texts").textContent);
        const step = document.getElementById("step");
        const since = document.getElementById("since");
        const begun = Date.now() - (+since.dataset.seconds || 0) * 1000;
        function duration(seconds) {
          const m = Math.floor(seconds / 60), s = seconds % 60;
          return m > 0 ? m + ":" + String(s).padStart(2, "0") + " min" : s + " s";
        }
        function tick() { since.textContent = T.Since.replace("{0}", duration(Math.floor((Date.now() - begun) / 1000))); }
        async function poll() {
          try {
            const response = await fetch("/api/stripwolf/v1/starting", { cache: "no-store" });
            if (!response.headers.get("X-StripWolf-Starting")) { location.reload(); return; }
            const status = await response.json();
            const text = T["Step_" + status.step];
            if (text) step.textContent = text;
          } catch { }
          setTimeout(poll, 2000);
        }
        tick();
        setInterval(tick, 1000);
        setTimeout(poll, 2000);
        """;
}
