using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using StripWolf.Server.Application.Backups;
using StripWolf.Server.Configuration;
using StripWolf.Server.Persistence;

namespace StripWolf.Server.Recovery;

/// <summary>
/// The small server that runs instead of the real one while the database is missing or damaged (docs/backup.md, "Recovery page"): on
/// the same addresses, one page in the browser and a few calls under <c>/api/stripwolf/v1/recovery</c> to restore a backup, upload one
/// or start empty. Every other API path answers 503, so apps say the server is unavailable instead of showing an empty library.
/// Signing in takes the recovery code (in the log and in <c>recovery-code.txt</c> in the data folder) or the admin of the container
/// settings: the user table may be unreadable, so nothing in the database is asked.
/// </summary>
public static class RecoveryHost
{
    public const string ApiPrefix = "/api/stripwolf/v1/recovery";

    /// <summary>The file in the data folder that holds the recovery code while the recovery page runs</summary>
    public const string CodeFileName = "recovery-code.txt";

    /// <summary>The command line of the process (the recovery server listens where the real one would)</summary>
    public static string[] Args { get; set; } = [];

    private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTVWXYZ23456789";
    private const int MaxFailures = 30;
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(10);

    /// <summary>Serves the recovery page until a backup is restored or the admin starts empty (true) or the process is stopped (false)</summary>
    public static async Task<bool> RunAsync(DatabaseStartup startup, DatabaseState state, string? problem, StripWolfOptions options, ServerPaths paths,
        ILogger logger)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [.. Args, "--hostBuilder:reloadConfigOnChange=false"] });
        if (ListenAddress.IsUnset(builder.Configuration))
        {
            builder.WebHost.UseUrls(ListenAddress.Default);
        }
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);
        await using var app = builder.Build();

        var code = NewCode();
        var codeFile = Path.Combine(paths.DataPath, CodeFileName);
        await File.WriteAllTextAsync(codeFile, code + Environment.NewLine);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(codeFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        logger.LogWarning("Recovery page: open the server in a browser and sign in with the recovery code {Code}", code);

        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failures = new Queue<DateTimeOffset>();
        var busy = new SemaphoreSlim(1, 1);
        app.Lifetime.ApplicationStopping.Register(() => done.TrySetResult(false));

        app.Use(async (context, next) =>
        {
            context.Response.Headers["X-StripWolf-Recovery"] = "1";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'";
            await next(context);
        });

        app.MapGet(ApiPrefix + "/status", () => Results.Text("{\"recovery\":true}", "application/json"));

        app.MapGet(ApiPrefix, async (HttpContext context) =>
        {
            if (await DenyAsync(context, code, options, failures) is { } denied)
            {
                return denied;
            }
            return Json(writer =>
            {
                writer.WriteString("state", state == DatabaseState.Missing ? "MISSING" : "DAMAGED");
                writer.WriteString("problem", problem);
                writer.WriteString("dataFolder", paths.DataPath);
                writer.WriteString("backupFolder", startup.BackupFolder);
                writer.WriteStartArray("backups");
                foreach (var (name, path, manifest) in startup.ListBackups())
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", name);
                    writer.WriteString("created", manifest.Created);
                    writer.WriteString("reason", manifest.Reason);
                    writer.WriteNumber("bytes", new FileInfo(path).Length);
                    writer.WriteString("serverVersion", manifest.ServerVersion);
                    writer.WriteBoolean("usable", manifest.SchemaVersion <= DatabaseFiles.LatestSchemaVersion);
                    writer.WriteNumber("books", manifest.Counts.Books);
                    writer.WriteNumber("series", manifest.Counts.Series);
                    writer.WriteNumber("users", manifest.Counts.Users);
                    writer.WriteNumber("readProgress", manifest.Counts.ReadProgress);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            });
        });

        app.MapPost(ApiPrefix + "/restore", async (HttpContext context) =>
        {
            if (await DenyAsync(context, code, options, failures) is { } denied)
            {
                return denied;
            }
            var name = await ReadStringAsync(context, "name");
            if (name is null || !await busy.WaitAsync(0))
            {
                return Error(HttpStatusCode.BadRequest, "busy or no backup named");
            }
            try
            {
                if (!await startup.RestoreAsync(name, context.RequestAborted))
                {
                    return Error(HttpStatusCode.BadRequest, "the backup could not be restored (see the server log)");
                }
                done.TrySetResult(true);
                return Json(writer => writer.WriteBoolean("restored", true));
            }
            finally
            {
                busy.Release();
            }
        });

        app.MapPost(ApiPrefix + "/upload", async (HttpContext context) =>
        {
            if (await DenyAsync(context, code, options, failures) is { } denied)
            {
                return denied;
            }
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = BackupService.MaxUploadBytes;
            }
            if (!await busy.WaitAsync(0))
            {
                return Error(HttpStatusCode.Conflict, "busy");
            }
            try
            {
                var name = await StoreUploadAsync(context, startup.BackupFolder);
                return Json(writer => writer.WriteString("name", name));
            }
            catch (ServiceException exception)
            {
                return Error((HttpStatusCode)exception.Status, exception.Message);
            }
            finally
            {
                busy.Release();
            }
        });

        app.MapPost(ApiPrefix + "/start-empty", async (HttpContext context) =>
        {
            if (await DenyAsync(context, code, options, failures) is { } denied)
            {
                return denied;
            }
            if (await ReadStringAsync(context, "confirm") != "EMPTY")
            {
                return Error(HttpStatusCode.BadRequest, "type EMPTY to confirm");
            }
            startup.Restore.MoveAside("damaged");
            logger.LogWarning("Recovery: an admin chose to start with an empty database");
            done.TrySetResult(true);
            return Json(writer => writer.WriteBoolean("empty", true));
        });

        app.MapGet("/_recovery/app.js", () => Results.Text(Script, "text/javascript; charset=utf-8"));
        app.Map("/api/{**path}", () => Error(HttpStatusCode.ServiceUnavailable, "The server is in recovery: its database is missing or damaged"));
        app.MapFallback((HttpContext context) => Results.Content(Page(RecoveryTexts.For(context.Request.Headers.AcceptLanguage)), "text/html; charset=utf-8"));

        await app.StartAsync();
        var restored = await done.Task;
        // the answer to the request that ended recovery goes out before the listener closes
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        await app.StopAsync();
        try
        {
            File.Delete(codeFile);
        }
        catch (IOException)
        {
            // it names a code that no longer works
        }
        return restored;
    }

    private static string NewCode()
    {
        var builder = new StringBuilder();
        for (var i = 0; i < 12; i++)
        {
            if (i is 4 or 8)
            {
                builder.Append('-');
            }
            builder.Append(CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)]);
        }
        return builder.ToString();
    }

    /// <summary>Null when the request carries the code or the configured admin, else the answer (slowed down, limited after many failures)</summary>
    private static async Task<IResult?> DenyAsync(HttpContext context, string code, StripWolfOptions options, Queue<DateTimeOffset> failures)
    {
        var now = DateTimeOffset.UtcNow;
        lock (failures)
        {
            while (failures.Count > 0 && now - failures.Peek() > FailureWindow)
            {
                failures.Dequeue();
            }
            if (failures.Count >= MaxFailures)
            {
                return Error(HttpStatusCode.TooManyRequests, "too many failed attempts, try again later");
            }
        }
        if (Authorized(context, code, options))
        {
            return null;
        }
        lock (failures)
        {
            failures.Enqueue(now);
        }
        await Task.Delay(TimeSpan.FromSeconds(1));
        return Error(HttpStatusCode.Unauthorized, "recovery code or admin account needed");
    }

    private static bool Authorized(HttpContext context, string code, StripWolfOptions options)
    {
        var given = context.Request.Headers["X-Recovery-Code"].ToString().Trim().ToUpperInvariant();
        if (given.Length > 0 && FixedTimeEquals(given.Replace("-", "", StringComparison.Ordinal), code.Replace("-", "", StringComparison.Ordinal)))
        {
            return true;
        }
        var header = context.Request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(options.AdminEmail) || string.IsNullOrEmpty(options.AdminPassword)
            || !header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..].Trim()));
            var colon = decoded.IndexOf(':', StringComparison.Ordinal);
            return colon > 0
                && FixedTimeEquals(decoded[..colon].ToLowerInvariant(), options.AdminEmail.ToLowerInvariant())
                && FixedTimeEquals(decoded[(colon + 1)..], options.AdminPassword);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    private static async Task<string> StoreUploadAsync(HttpContext context, string backupFolder)
    {
        Directory.CreateDirectory(backupFolder);
        var temp = Path.Combine(backupFolder, ".upload-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true))
            {
                await context.Request.Body.CopyToAsync(output, context.RequestAborted);
            }
            var manifest = BackupVerifier.Verify(temp, Path.Combine(backupFolder, ".verify-" + Guid.NewGuid().ToString("N")),
                file => DatabaseFiles.Inspect(file, full: true), DatabaseFiles.LatestSchemaVersion);
            var name = BackupArchive.FileName(manifest.Created, BackupReasons.Uploaded);
            if (!File.Exists(Path.Combine(backupFolder, name)))
            {
                File.Move(temp, Path.Combine(backupFolder, name));
            }
            return name;
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
                // removed by the backup service's cleanup at the next start
            }
        }
    }

    private static async Task<string?> ReadStringAsync(HttpContext context, string property)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(property, out var value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult Json(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }
        return Results.Text(Encoding.UTF8.GetString(buffer.ToArray()), "application/json");
    }

    private static IResult Error(HttpStatusCode status, string message)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("status", (int)status);
            writer.WriteString("message", message);
            writer.WriteEndObject();
        }
        return Results.Text(Encoding.UTF8.GetString(buffer.ToArray()), "application/json", statusCode: (int)status);
    }

    private static string Page(IReadOnlyDictionary<string, string> texts)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var key in RecoveryTexts.Keys)
            {
                writer.WriteString(key, texts[key]);
            }
            writer.WriteEndObject();
        }
        // the texts go in as JSON data (not script): "<" is escaped by the writer, so nothing can close the element early
        var json = Encoding.UTF8.GetString(buffer.ToArray());
        var title = WebUtility.HtmlEncode(texts["Title"]);
        return $$"""
            <!DOCTYPE html>
            <html lang="{{RecoveryTexts.Language(texts)}}">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="light dark">
            <title>{{title}}</title>
            <style>
            body { font-family: system-ui, sans-serif; margin: 0; background: Canvas; color: CanvasText; }
            main { max-width: 46rem; margin: 0 auto; padding: 1.5rem 1rem 4rem; }
            h1 { font-size: 1.4rem; margin: 0 0 .25rem; }
            h2 { font-size: 1.05rem; margin: 2rem 0 .5rem; }
            .lead { font-size: 1.1rem; font-weight: 600; color: #c0392b; margin: .5rem 0; }
            .muted { opacity: .75; font-size: .92rem; overflow-wrap: anywhere; }
            .card { border: 1px solid color-mix(in srgb, CanvasText 18%, transparent); border-radius: .6rem; padding: .8rem 1rem; margin: .6rem 0; }
            .card.best { border-color: #2e7d32; border-width: 2px; }
            .row { display: flex; gap: .75rem; align-items: center; justify-content: space-between; flex-wrap: wrap; }
            .badge { font-size: .75rem; padding: .1rem .45rem; border-radius: 1rem; background: #2e7d32; color: #fff; margin-left: .4rem; }
            button { font: inherit; padding: .45rem 1rem; border-radius: .4rem; border: 1px solid #1565c0; background: #1565c0; color: #fff; cursor: pointer; }
            button.secondary { background: transparent; color: inherit; border-color: color-mix(in srgb, CanvasText 40%, transparent); }
            button.danger { background: #b71c1c; border-color: #b71c1c; }
            button:disabled { opacity: .5; cursor: default; }
            input { font: inherit; padding: .4rem .5rem; border-radius: .35rem; border: 1px solid color-mix(in srgb, CanvasText 35%, transparent); background: Field; color: FieldText; }
            label { display: block; margin: .6rem 0 .2rem; }
            code, pre { font-size: .85rem; overflow-wrap: anywhere; white-space: pre-wrap; }
            .error { color: #c0392b; font-weight: 600; }
            .status { font-size: 1.1rem; font-weight: 600; margin: 1rem 0; }
            </style>
            </head>
            <body>
            <main id="app"><h1>{{title}}</h1></main>
            <script type="application/json" id="texts">{{json}}</script>
            <script src="/_recovery/app.js"></script>
            </body>
            </html>
            """;
    }

    private const string Script = """
        "use strict";
        const T = JSON.parse(document.getElementById("texts").textContent);
        const app = document.getElementById("app");
        let auth = {};

        function el(tag, attrs, ...children) {
          const node = document.createElement(tag);
          for (const [k, v] of Object.entries(attrs || {})) {
            if (k === "onclick") node.addEventListener("click", v); else if (v !== null && v !== undefined) node.setAttribute(k, v);
          }
          for (const child of children) if (child !== null && child !== undefined) node.append(child);
          return node;
        }
        // replaceChildren would show a null as the text "null"
        function show(...children) { app.replaceChildren(...children.filter(c => c !== null && c !== undefined)); }
        function add(...children) { app.append(...children.filter(c => c !== null && c !== undefined)); }
        function fmt(text, ...args) { return text.replace(/\{(\d)\}/g, (_, i) => args[+i].toLocaleString()); }
        function size(bytes) { return bytes >= 1073741824 ? (bytes / 1073741824).toFixed(1) + " GB" : bytes >= 1048576 ? Math.round(bytes / 1048576) + " MB" : Math.max(1, Math.round(bytes / 1024)) + " KB"; }
        async function call(method, path, body, raw) {
          const headers = Object.assign({}, auth);
          if (body !== undefined && !raw) headers["Content-Type"] = "application/json";
          const response = await fetch("/api/stripwolf/v1/recovery" + path, { method, headers, body: raw ? body : (body === undefined ? undefined : JSON.stringify(body)) });
          const data = await response.json().catch(() => ({}));
          if (!response.ok) { const error = new Error(data.message || response.statusText); error.status = response.status; throw error; }
          return data;
        }

        function signIn(message) {
          show(el("h1", null, T.Title), el("p", null, T.SignInIntro));
          const codeInput = el("input", { id: "code", autocomplete: "off", spellcheck: "false", placeholder: "XXXX-XXXX-XXXX" });
          const email = el("input", { id: "email", type: "email", autocomplete: "username" });
          const password = el("input", { id: "password", type: "password", autocomplete: "current-password" });
          const form = el("form", null,
            el("label", { for: "code" }, T.Code), codeInput, el("p", { class: "muted" }, T.CodeHint),
            el("p", { class: "muted" }, T.OrAdmin),
            el("label", { for: "email" }, T.Email), email, el("label", { for: "password" }, T.Password), password,
            el("p", null, el("button", { type: "submit" }, T.SignIn)),
            message ? el("p", { class: "error" }, message) : null);
          form.addEventListener("submit", async event => {
            event.preventDefault();
            auth = codeInput.value.trim()
              ? { "X-Recovery-Code": codeInput.value.trim() }
              : { "Authorization": "Basic " + btoa(unescape(encodeURIComponent(email.value + ":" + password.value))) };
            await load();
          });
          add(form);
          codeInput.focus();
        }

        async function load() {
          let state;
          try { state = await call("GET", ""); }
          catch (error) { signIn(error.status === 401 || error.status === 429 ? T.WrongCode : error.message); return; }
          render(state);
        }

        function render(state, message) {
          show(
            el("h1", null, T.Title),
            el("p", { class: "lead" }, state.state === "MISSING" ? T.Missing : T.Damaged),
            el("p", null, T.Intro),
            state.problem ? el("details", null, el("summary", null, T.Problem), el("pre", null, state.problem)) : null,
            message ? el("p", { class: "error" }, message) : null,
            el("h2", null, T.Backups),
            el("p", { class: "muted" }, T.BackupFolder + ": ", el("code", null, state.backupFolder)));
          const best = state.backups.find(b => b.usable && b.reason !== "before-restore") || state.backups.find(b => b.usable);
          if (state.backups.length === 0) add(el("p", null, T.NoBackups));
          for (const backup of state.backups) {
            const reason = T["Reason_" + backup.reason] || backup.reason;
            add(el("div", { class: "card" + (backup === best ? " best" : "") },
              el("div", { class: "row" },
                el("div", null,
                  el("strong", null, new Date(backup.created).toLocaleString()),
                  backup === best ? el("span", { class: "badge" }, T.Recommended) : null,
                  el("div", { class: "muted" }, reason + " · " + size(backup.bytes) + " · " + backup.serverVersion),
                  el("div", { class: "muted" }, backup.usable ? fmt(T.Contents, backup.books, backup.series, backup.users, backup.readProgress) : T.NewerServer)),
                el("button", { type: "button", disabled: backup.usable ? null : "disabled", onclick: () => restore(backup.name) }, T.Restore))));
          }
          add(el("p", { class: "muted" }, T.Lost));
          const file = el("input", { type: "file", accept: ".zip,application/zip" });
          add(el("h2", null, T.Upload), el("p", { class: "muted" }, T.UploadHint), file);
          file.addEventListener("change", async () => {
            if (!file.files.length) return;
            add(el("p", { class: "status" }, T.Uploading));
            try { await call("POST", "/upload", file.files[0], true); render(await call("GET", "")); }
            catch (error) { render(state, T.Failed + ": " + error.message); }
          });
          const confirmInput = el("input", { id: "confirm", autocomplete: "off" });
          add(el("h2", null, T.StartEmpty), el("p", { class: "muted" }, T.StartEmptyHint),
            el("label", { for: "confirm" }, T.StartEmptyConfirm), confirmInput, " ",
            el("button", { type: "button", class: "danger", onclick: async () => {
              try { await call("POST", "/start-empty", { confirm: confirmInput.value.trim() }); starting(); }
              catch (error) { render(state, T.Failed + ": " + error.message); }
            } }, T.StartEmpty));
        }

        async function restore(name) {
          const state = await call("GET", "");
          show(el("h1", null, T.Title), el("p", { class: "status" }, T.Restoring));
          try { await call("POST", "/restore", { name }); starting(); }
          catch (error) { render(state, T.Failed + ": " + error.message); }
        }

        function starting() {
          show(el("h1", null, T.Title), el("p", { class: "status" }, T.Starting));
          const poll = async () => {
            try {
              const response = await fetch("/api/stripwolf/v1/recovery/status", { cache: "no-store" });
              if (!response.headers.get("X-StripWolf-Recovery")) { location.href = "/"; return; }
            } catch { }
            setTimeout(poll, 1500);
          };
          setTimeout(poll, 1500);
        }

        signIn();
        """;
}
