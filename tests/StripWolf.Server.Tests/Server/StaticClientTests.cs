using System.Net;
using System.Text.RegularExpressions;

namespace StripWolf.Server.Tests.Server;

/// <summary>The browser client's files: every file index.html loads exists, and non-fingerprinted files are revalidated (no-cache + ETag)</summary>
public partial class StaticClientTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("(?:src|href)=\"([^\"]+)\"")]
    private static partial Regex Reference();

    [Fact]
    public async Task Index_html_references_existing_files_without_placeholders()
    {
        using var client = server.Anonymous();
        var html = await client.GetStringAsync("/", Ct);
        Assert.DoesNotContain("#[", html);
        Assert.Contains("_framework/blazor.webassembly.js", html);
        foreach (Match match in Reference().Matches(html))
        {
            var path = match.Groups[1].Value.Split('#')[0];
            if (path is "" or "/")
            {
                continue;
            }
            using var response = await client.GetAsync("/" + path, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode}");
            Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
        }
        Assert.Equal(html, await client.GetStringAsync("/index.html", Ct));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/series/0SFXV9A0B1C2D")]
    [InlineData("/_framework/blazor.webassembly.js")]
    [InlineData("/css/app.css")]
    public async Task Client_files_are_revalidated_with_etags(string path)
    {
        using var client = server.Anonymous();
        using var first = await client.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(first.Headers.CacheControl?.NoCache, $"{path}: Cache-Control {first.Headers.CacheControl}");
        var etag = first.Headers.ETag ?? throw new Xunit.Sdk.XunitException($"{path} has no ETag");
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.IfNoneMatch.Add(etag);
        using var second = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task Api_responses_keep_their_own_cache_headers()
    {
        using var client = server.Admin();
        using var response = await client.GetAsync("/api/stripwolf/v1/libraries", Ct);
        Assert.NotEqual(true, response.Headers.CacheControl?.NoCache);
    }

    [GeneratedRegex("\"hash\": \"sha256-([^\"]+)\",\\s+\"url\": \"([^\"]+)\"")]
    private static partial Regex OfflineAsset();

    /// <summary>The service worker refuses a file with another hash, and then keeps nothing for reading offline</summary>
    [Fact]
    public async Task The_service_worker_lists_the_files_the_server_sends()
    {
        using var client = server.Anonymous();
        using var worker = await client.GetAsync("/service-worker.js", Ct);
        Assert.Equal(HttpStatusCode.OK, worker.StatusCode);
        Assert.True(worker.Headers.CacheControl?.NoCache);
        var assets = OfflineAsset().Matches(await client.GetStringAsync("/service-worker-assets.js", Ct));
        var urls = assets.Select(a => a.Groups[2].Value).ToList();
        Assert.Contains("index.html", urls);
        Assert.Contains("js/reader.js", urls);
        Assert.Contains("js/offline-store.js", urls);
        foreach (Match asset in assets)
        {
            var url = asset.Groups[2].Value;
            if (url.EndsWith(".map", StringComparison.Ordinal))
            {
                continue;
            }
            var bytes = await client.GetByteArrayAsync("/" + url, Ct);
            Assert.True(asset.Groups[1].Value == Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(bytes)), url);
        }
    }
}
