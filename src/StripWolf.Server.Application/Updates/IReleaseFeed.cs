namespace StripWolf.Server.Application.Updates;

/// <summary>A published release of the server (a GitHub release of <c>StripWolf:Update:Repository</c>)</summary>
/// <param name="Tag">The release's tag, e.g. <c>v0.2.0-ci.137</c></param>
/// <param name="Name">Its title</param>
/// <param name="PreRelease">Marked as a pre-release</param>
/// <param name="Published">When it was published</param>
/// <param name="Notes">The release notes (Markdown, as written on GitHub)</param>
/// <param name="PageUrl">The release's web page</param>
/// <param name="Assets">Its files: one archive per platform and a <c>.sha256</c> file for each</param>
public sealed record Release(string Tag, string Name, bool PreRelease, DateTimeOffset? Published, string Notes, string PageUrl,
    IReadOnlyList<ReleaseAsset> Assets);

/// <summary>A file of a release</summary>
/// <param name="Name">The file name, e.g. <c>stripwolf-server-0.2.0-ci.137-linux-x64.tar.gz</c></param>
/// <param name="Bytes">Its size</param>
/// <param name="DownloadUrl">Where it is downloaded from (https)</param>
/// <param name="Sha256">The SHA-256 the release itself names for it (lower-case hex), null when it names none</param>
public sealed record ReleaseAsset(string Name, long Bytes, string DownloadUrl, string? Sha256);

/// <summary>Port: the published releases of the server and their files (the Releases adapter: GitHub's REST API)</summary>
public interface IReleaseFeed
{
    /// <summary>The newest releases, newest first (drafts left out)</summary>
    Task<IReadOnlyList<Release>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Writes the file at <paramref name="url"/> into <paramref name="target"/>; fails when it is larger than <paramref name="maxBytes"/>.
    /// <paramref name="progress"/> gets the bytes written so far.
    /// </summary>
    Task DownloadAsync(string url, Stream target, long maxBytes, Action<long>? progress, CancellationToken cancellationToken);
}
