using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using StripWolf.Server.Application;
using StripWolf.Server.Application.Configuration;
using StripWolf.Server.Application.Updates;

namespace StripWolf.Server.Releases;

/// <summary>The HTTP connection to GitHub (replaceable in tests)</summary>
public sealed class ReleaseTransport(HttpMessageHandler handler) : IDisposable
{
    /// <summary>
    /// The real network: the system proxy, redirects followed (a release download redirects from github.com to GitHub's file host;
    /// no credentials travel along), connections dropped soon (a check runs twice a day)
    /// </summary>
    public ReleaseTransport() : this(new SocketsHttpHandler
    {
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli,
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
        ConnectTimeout = TimeSpan.FromSeconds(15),
    })
    {
    }

    public HttpClient Http { get; } = new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    public void Dispose() => Http.Dispose();
}

/// <summary>
/// The releases of <c>StripWolf:Update:Repository</c> from GitHub's REST API (<c>GET /repos/{owner}/{repo}/releases</c>, anonymous:
/// 60 requests an hour per address, a check uses one) and their downloads. Answers are bounded; only https addresses are followed
/// (http only for a loopback <c>ApiUrl</c> in tests).
/// </summary>
public sealed class GitHubReleaseFeed(ReleaseTransport transport, StripWolfOptions options) : IReleaseFeed
{
    /// <summary>Releases asked for per check (the newest; GitHub keeps 10 pre-releases of main plus the stable releases)</summary>
    public const int PageSize = 30;

    /// <summary>Larger answers of the release list are refused</summary>
    public const int MaxAnswerBytes = 4 * 1024 * 1024;

    /// <summary>A download that receives nothing for this long fails</summary>
    public static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(1);

    private static readonly string UserAgent = $"StripWolf-Server/{ServerVersion.Current} (update check)";

    public async Task<IReadOnlyList<Release>> ListAsync(CancellationToken cancellationToken)
    {
        var settings = options.Update;
        var repository = settings.Repository.Trim().Trim('/');
        if (repository.Split('/') is not [{ Length: > 0 } owner, { Length: > 0 } name] || !repository.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/'))
        {
            throw new InvalidOperationException($"StripWolf:Update:Repository must be owner/name, not \"{settings.Repository}\"");
        }
        var url = new Uri(new Uri(settings.ApiUrl.TrimEnd('/') + "/"), $"repos/{owner}/{name}/releases?per_page={PageSize}");
        EnsureAllowed(url);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        using var response = await transport.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            var limited = response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.FirstOrDefault() == "0";
            throw new HttpRequestException(limited
                ? "GitHub's limit of requests without an account is used up for this address; the next check tries again"
                : $"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}");
        }
        if (response.Content.Headers.ContentLength > MaxAnswerBytes)
        {
            throw new InvalidDataException("GitHub's release list is too large");
        }
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var bounded = new MemoryStream();
        await CopyBoundedAsync(body, bounded, MaxAnswerBytes, null, cancellationToken).ConfigureAwait(false);
        bounded.Position = 0;
        var releases = await JsonSerializer.DeserializeAsync(bounded, ReleaseJsonContext.Default.ListGitHubRelease, cancellationToken).ConfigureAwait(false) ?? [];
        return [.. releases.Where(release => !release.Draft && !string.IsNullOrWhiteSpace(release.TagName)).Select(ToRelease)];
    }

    public async Task DownloadAsync(string url, Stream target, long maxBytes, Action<long>? progress, CancellationToken cancellationToken)
    {
        var uri = new Uri(url);
        EnsureAllowed(uri);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/octet-stream");
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stall.CancelAfter(StallTimeout);
        using var response = await transport.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
        // a redirect must not leave https either
        if (response.RequestMessage?.RequestUri is { } final)
        {
            EnsureAllowed(final);
        }
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException($"The download answered {(int)response.StatusCode} {response.ReasonPhrase}");
        }
        if (response.Content.Headers.ContentLength > maxBytes)
        {
            throw new InvalidDataException($"The download is larger than {maxBytes} bytes");
        }
        await using var body = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
        await CopyBoundedAsync(body, target, maxBytes, progress, cancellationToken, stall).ConfigureAwait(false);
    }

    private static async Task CopyBoundedAsync(Stream source, Stream target, long maxBytes, Action<long>? progress, CancellationToken cancellationToken,
        CancellationTokenSource? stall = null)
    {
        var buffer = new byte[81920];
        long total = 0;
        var reported = DateTimeOffset.MinValue;
        while (true)
        {
            var read = await source.ReadAsync(buffer, stall?.Token ?? cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"The answer is larger than {maxBytes} bytes");
            }
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            stall?.CancelAfter(StallTimeout);
            if (progress is not null && DateTimeOffset.UtcNow - reported > TimeSpan.FromMilliseconds(250))
            {
                reported = DateTimeOffset.UtcNow;
                progress(total);
            }
        }
        progress?.Invoke(total);
    }

    // https only; plain http only to this machine (tests)
    private static void EnsureAllowed(Uri uri)
    {
        if (!uri.IsAbsoluteUri || !(uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        {
            throw new InvalidOperationException($"Releases are read over https only, not from {uri.GetLeftPart(UriPartial.Authority)}");
        }
    }

    private static Release ToRelease(GitHubRelease release) => new(
        release.TagName!.Trim(),
        release.Name ?? "",
        release.Prerelease,
        release.PublishedAt,
        release.Body ?? "",
        release.HtmlUrl ?? "",
        [.. (release.Assets ?? []).Where(asset => !string.IsNullOrEmpty(asset.Name) && !string.IsNullOrEmpty(asset.BrowserDownloadUrl))
            .Select(asset => new ReleaseAsset(asset.Name!, asset.Size, asset.BrowserDownloadUrl!, Sha256(asset.Digest)))]);

    // GitHub names an asset's digest as "sha256:<hex>" (assets uploaded since mid 2025)
    private static string? Sha256(string? digest) =>
        digest is { } value && value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && UpdateService.IsSha256(value[7..])
            ? value[7..].ToLowerInvariant()
            : null;
}

internal sealed record GitHubRelease(
    [property: JsonPropertyName("tag_name")] string? TagName,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("draft")] bool Draft,
    [property: JsonPropertyName("prerelease")] bool Prerelease,
    [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt,
    [property: JsonPropertyName("body")] string? Body,
    [property: JsonPropertyName("html_url")] string? HtmlUrl,
    [property: JsonPropertyName("assets")] List<GitHubAsset>? Assets);

internal sealed record GitHubAsset(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("browser_download_url")] string? BrowserDownloadUrl,
    [property: JsonPropertyName("digest")] string? Digest);

[JsonSerializable(typeof(List<GitHubRelease>))]
internal sealed partial class ReleaseJsonContext : JsonSerializerContext;
