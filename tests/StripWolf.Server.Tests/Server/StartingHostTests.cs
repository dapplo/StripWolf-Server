using System.Net;
using Microsoft.AspNetCore.Http;
using StripWolf.Server.Recovery;

namespace StripWolf.Server.Tests.Server;

/// <summary>The page that answers while the server prepares its start (docs/backup.md, "Starting page")</summary>
public class StartingHostTests
{
    private static async Task<(int Status, IHeaderDictionary Headers, string Body)> AskAsync(StartupProgress progress, string path,
        string? language = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = path;
        if (language is not null)
        {
            context.Request.Headers.AcceptLanguage = language;
        }
        using var body = new MemoryStream();
        context.Response.Body = body;
        await StartingHost.AnswerAsync(context, progress);
        return (context.Response.StatusCode, context.Response.Headers, System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }

    [Fact]
    public async Task Api_calls_are_told_to_come_back_later()
    {
        var (status, headers, body) = await AskAsync(new StartupProgress(TimeProvider.System), "/api/v1/libraries");
        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal(StartingHost.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), headers.RetryAfter.ToString());
        Assert.Equal("1", headers[StartingHost.Header].ToString());
        Assert.Contains("\"status\":503", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_status_names_the_current_step()
    {
        var progress = new StartupProgress(TimeProvider.System);
        progress.Begin(StartupStep.BackingUp);
        var (status, headers, body) = await AskAsync(progress, StartingHost.StatusPath);
        Assert.Equal(200, status);
        Assert.Equal("1", headers[StartingHost.Header].ToString());
        Assert.Contains("\"step\":\"BackingUp\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_page_shows_the_step_in_the_browser_language()
    {
        var progress = new StartupProgress(TimeProvider.System);
        progress.Begin(StartupStep.Checking);
        var (status, headers, body) = await AskAsync(progress, "/series/abc", "de-DE,de;q=0.9");
        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("no-store", headers.CacheControl.ToString());
        Assert.Contains("<html lang=\"de\">", body, StringComparison.Ordinal);
        Assert.Contains(WebUtility.HtmlEncode(StartingTexts.For("de")["Step_Checking"]), body, StringComparison.Ordinal);
        Assert.Contains("/_starting/app.js", body, StringComparison.Ordinal);
    }

    [Fact]
    public void The_starting_page_has_every_text_in_every_language()
    {
        foreach (var (language, texts) in StartingTexts.All)
        {
            foreach (var key in StartingTexts.Keys)
            {
                Assert.True(texts.TryGetValue(key, out var text) && text.Length > 0, $"{language}: {key}");
            }
            Assert.Equal(StartingTexts.Keys.Length, texts.Count);
            foreach (var step in Enum.GetValues<StartupStep>())
            {
                Assert.Contains("Step_" + step, StartingTexts.Keys);
            }
        }
        Assert.Equal("nl", StartingTexts.Language(StartingTexts.For("nl-NL")));
        Assert.Equal("en", StartingTexts.Language(StartingTexts.For("fr-FR")));
    }

    [Fact]
    public async Task The_page_listens_until_it_is_stopped()
    {
        var port = FreePort();
        var args = RecoveryHost.Args;
        RecoveryHost.Args = [$"--urls=http://127.0.0.1:{port}"];
        try
        {
            await using var host = await StartingHost.StartAsync(new StartupProgress(TimeProvider.System),
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, TestContext.Current.CancellationToken);
            Assert.NotNull(host);
            using var client = new HttpClient();
            using var response = await client.GetAsync($"http://127.0.0.1:{port}/api/v1/series", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.True(response.Headers.Contains(StartingHost.Header));
            await host.StopAsync();
            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://127.0.0.1:{port}/", TestContext.Current.CancellationToken));
        }
        finally
        {
            RecoveryHost.Args = args;
        }
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
