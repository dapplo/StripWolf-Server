using System.Globalization;
using System.Security.Cryptography;

namespace StripWolf.Server.Application.Updates;

/// <summary>Where an update the server installs itself is</summary>
public enum UpdateInstallPhase
{
    /// <summary>Nothing is being installed</summary>
    Idle,

    /// <summary>The download of the new version runs (its SHA-256 is checked as it arrives)</summary>
    Downloading,

    /// <summary>The new version is unpacked next to the running one and started once to prove it works (<c>--self-check</c>)</summary>
    Preparing,

    /// <summary>The server stops, swaps the files and starts the new version</summary>
    Restarting,

    /// <summary>The install failed before anything was changed; the running version stays</summary>
    Failed,
}

/// <summary>A newer release the server may update to</summary>
public sealed record UpdateRelease(ReleaseVersion Version, string Name, bool PreRelease, DateTimeOffset? Published, string Notes, string PageUrl);

/// <summary>An install of an update in progress (or the last one that failed)</summary>
public sealed record UpdateInstallProgress(UpdateInstallPhase Phase, string? Version, long Bytes, long TotalBytes, string? Error);

/// <summary>What the update check knows (<c>GET /api/stripwolf/v1/admin/server/update</c>)</summary>
/// <param name="CurrentVersion">The running version</param>
/// <param name="Installation">How the server is installed and whether it can update itself</param>
/// <param name="CheckEnabled"><c>StripWolf:Update:Check</c></param>
/// <param name="PreReleases">Whether pre-releases are offered (the setting, or the running version is one)</param>
/// <param name="LastCheck">When GitHub was last asked, null before the first check</param>
/// <param name="LastCheckError">Why that check failed, null when it worked</param>
/// <param name="Checking">A check runs now</param>
/// <param name="Latest">The newest release of the channel (also when it is the running one or older), null before a check</param>
/// <param name="Newer">The releases newer than the running version, newest first (at most <see cref="UpdateService.MaxReleases"/>)</param>
/// <param name="Install">The install in progress</param>
/// <param name="LastUpdate">The last update the server installed itself</param>
public sealed record UpdateStatus(
    string CurrentVersion,
    InstallationInfo Installation,
    bool CheckEnabled,
    bool PreReleases,
    DateTimeOffset? LastCheck,
    string? LastCheckError,
    bool Checking,
    UpdateRelease? Latest,
    IReadOnlyList<UpdateRelease> Newer,
    UpdateInstallProgress Install,
    UpdateOutcome? LastUpdate);

/// <summary>
/// The update check and the self-update (docs/install.md, "Updating"). The <see cref="Scheduler"/> asks GitHub for the releases of
/// <c>StripWolf:Update:Repository</c> a few minutes after the start and then every 12 hours (an hour after a failed check); an admin
/// may check at once. Only releases of the running channel count: stable releases, plus pre-releases when the server runs one or
/// <c>StripWolf:Update:PreReleases</c> is set.
/// <para>
/// A standalone download installs a newer version when an admin asks for it: the archive of its platform is downloaded and checked
/// against the release's SHA-256, unpacked next to the running server and started once with <c>--self-check</c>
/// (<see cref="IServerInstallation.StageAsync"/>); then the server stops as on Ctrl+C (unfinished background work is saved and resumed),
/// the host swaps the files and starts the new version (<c>Program.cs</c>, <c>Updates/SelfUpdate.cs</c>). The Docker image only
/// informs: a container cannot replace its own image without the Docker socket, which would hand it the whole host.
/// </para>
/// </summary>
public sealed class UpdateService(
    IReleaseFeed feed,
    IServerInstallation installation,
    ServerRestart restart,
    StripWolfOptions options,
    ServerPaths paths,
    TimeProvider clock,
    ILogger<UpdateService> logger)
{
    /// <summary>The first check waits this long after the start (the start's own work goes first)</summary>
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(2);

    /// <summary>Time between two checks</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(12);

    /// <summary>Time before a failed check is tried again</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromHours(1);

    /// <summary>How long a check may take</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Newer releases kept and shown (GitHub keeps the newest 10 pre-releases of main anyway)</summary>
    public const int MaxReleases = 20;

    /// <summary>Longest release notes kept per release (characters)</summary>
    public const int MaxNotesLength = 20_000;

    /// <summary>Largest download accepted (a download is about 30 to 40 MB)</summary>
    public const long MaxArchiveBytes = 512L * 1024 * 1024;

    private readonly DateTimeOffset _started = clock.GetUtcNow();
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private readonly Lock _lock = new();
    private DateTimeOffset? _lastAttempt;
    private DateTimeOffset? _lastCheck;
    private string? _lastError;
    private bool _checking;
    private UpdateRelease? _latest;
    private IReadOnlyList<(UpdateRelease Release, Release Source)> _newer = [];
    private string? _announced;
    private UpdateInstallProgress _install = new(UpdateInstallPhase.Idle, null, 0, 0, null);

    /// <summary>The running version (<see cref="ServerVersion.Current"/>; tests set their own)</summary>
    public string CurrentVersion { get; init; } = ServerVersion.Current;

    /// <summary>The running version as a release version, null for a branch build or <c>dev</c></summary>
    public ReleaseVersion? Current => ReleaseVersion.TryParse(CurrentVersion, out var version) ? version : null;

    /// <summary>Whether pre-releases are offered</summary>
    public bool PreReleases => options.Update.PreReleases || Current?.IsPreRelease == true;

    public UpdateStatus Status()
    {
        lock (_lock)
        {
            return new UpdateStatus(CurrentVersion, installation.Describe(), options.Update.Check, PreReleases, _lastCheck ?? _lastAttempt,
                _lastError, _checking, _latest, [.. _newer.Select(entry => entry.Release)], _install, installation.LastUpdate);
        }
    }

    /// <summary>Called by the <see cref="Scheduler"/> every minute: starts a check in the background when one is due</summary>
    public void CheckIfDue(DateTimeOffset now, CancellationToken stoppingToken)
    {
        if (!options.Update.Check)
        {
            return;
        }
        lock (_lock)
        {
            var due = _lastAttempt is { } last
                ? now - last >= (_lastError is null ? Interval : RetryInterval)
                : now - _started >= StartDelay;
            if (!due || _checking)
            {
                return;
            }
            // noted here, so the next tick does not start a second check while this one runs
            _lastAttempt = now;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await CheckAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // shutting down
            }
        }, CancellationToken.None);
    }

    /// <summary>Asks GitHub for the releases now (one check at a time; a second caller waits for the running one and gets its result)</summary>
    public async Task<UpdateStatus> CheckAsync(CancellationToken cancellationToken)
    {
        var waited = !_checkGate.Wait(0);
        if (waited)
        {
            // another check runs: its answer is as fresh as a new one
            await _checkGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            _checkGate.Release();
            return Status();
        }
        try
        {
            lock (_lock)
            {
                _checking = true;
                _lastAttempt = clock.GetUtcNow();
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(CheckTimeout);
            IReadOnlyList<Release> releases;
            try
            {
                releases = await feed.ListAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                var message = exception is OperationCanceledException ? "GitHub did not answer in time" : exception.Message;
                logger.LogWarning("The update check failed: {Problem}", message);
                lock (_lock)
                {
                    _lastError = message;
                    _lastCheck = clock.GetUtcNow();
                }
                return Status();
            }
            Evaluate(releases);
            return Status();
        }
        finally
        {
            lock (_lock)
            {
                _checking = false;
            }
            _checkGate.Release();
        }
    }

    /// <summary>Takes the releases of the channel and notes which are newer than the running version</summary>
    internal void Evaluate(IReadOnlyList<Release> releases)
    {
        var current = Current;
        var preReleases = PreReleases;
        var candidates = releases
            .Select(release => (Release: release, Ok: ReleaseVersion.TryParse(release.Tag, out var version), Version: version))
            .Where(entry => entry.Ok && (preReleases || !entry.Release.PreRelease && !entry.Version.IsPreRelease))
            .OrderByDescending(entry => entry.Version)
            .Select(entry => (Release: ToRelease(entry.Version, entry.Release), Source: entry.Release))
            .ToList();
        var newer = current is null ? [] : candidates.Where(entry => entry.Release.Version > current).Take(MaxReleases).ToList();
        lock (_lock)
        {
            _latest = candidates.Count > 0 ? candidates[0].Release : null;
            _newer = newer;
            _lastError = null;
            _lastCheck = clock.GetUtcNow();
        }
        if (newer.Count > 0 && newer[0].Release.Version.Text != _announced)
        {
            _announced = newer[0].Release.Version.Text;
            logger.LogInformation("StripWolf Server {Version} is available (running {Current}): {Page}", _announced, CurrentVersion,
                newer[0].Release.PageUrl);
        }
    }

    /// <summary>
    /// Starts installing <paramref name="version"/> (one of the newer releases of the last check) in the background; the server
    /// restarts into it when it is ready. Refused (409) when the server cannot update itself or an install runs.
    /// </summary>
    public UpdateStatus StartInstall(string version)
    {
        var info = installation.Describe();
        if (!info.CanInstall || info.Platform is null)
        {
            throw new ServiceException(ServiceError.Conflict, info.Problem ?? InstallationProblems.Platform);
        }
        Release source;
        ReleaseVersion target;
        lock (_lock)
        {
            if (_install.Phase is UpdateInstallPhase.Downloading or UpdateInstallPhase.Preparing or UpdateInstallPhase.Restarting)
            {
                throw new ServiceException(ServiceError.Conflict, $"Version {_install.Version} is being installed");
            }
            var found = _newer.FirstOrDefault(entry => string.Equals(entry.Release.Version.Text, version?.Trim().TrimStart('v'), StringComparison.Ordinal));
            if (found.Source is null)
            {
                throw ServiceException.NotFound($"Version {version} is not a newer release of the last check: check for updates first");
            }
            (source, target) = (found.Source, found.Release.Version);
        }
        var archiveName = installation.ArchiveName(target, info.Platform);
        var archive = source.Assets.FirstOrDefault(asset => string.Equals(asset.Name, archiveName, StringComparison.Ordinal))
            ?? throw new ServiceException(ServiceError.Conflict, $"Release {target} has no download {archiveName}");
        var checksum = source.Assets.FirstOrDefault(asset => string.Equals(asset.Name, archiveName + ".sha256", StringComparison.Ordinal));
        if (archive.Sha256 is null && checksum is null)
        {
            throw new ServiceException(ServiceError.Conflict, $"Release {target} names no SHA-256 for {archiveName}");
        }
        if (archive.Bytes > MaxArchiveBytes)
        {
            throw new ServiceException(ServiceError.Conflict, $"{archiveName} is larger than {MaxArchiveBytes} bytes");
        }
        lock (_lock)
        {
            if (_install.Phase is UpdateInstallPhase.Downloading or UpdateInstallPhase.Preparing or UpdateInstallPhase.Restarting)
            {
                throw new ServiceException(ServiceError.Conflict, $"Version {_install.Version} is being installed");
            }
            _install = new UpdateInstallProgress(UpdateInstallPhase.Downloading, target.Text, 0, archive.Bytes, null);
        }
        logger.LogWarning("Installing StripWolf Server {Version} (running {Current}), asked by an admin", target, CurrentVersion);
        // the answer describes the install as it starts: taken before the background work can move it on
        var started = Status();
        _ = Task.Run(() => InstallAsync(target, archive, checksum), CancellationToken.None);
        return started;
    }

    private async Task InstallAsync(ReleaseVersion version, ReleaseAsset archive, ReleaseAsset? checksum)
    {
        var download = Path.Combine(paths.CachePath, "update-" + archive.Name + ".part");
        try
        {
            var expected = archive.Sha256 ?? await ReadChecksumAsync(checksum!, archive.Name).ConfigureAwait(false);
            if (checksum is not null && archive.Sha256 is not null)
            {
                // both named: they must agree
                var listed = await ReadChecksumAsync(checksum, archive.Name).ConfigureAwait(false);
                if (!string.Equals(listed, archive.Sha256, StringComparison.Ordinal))
                {
                    throw new InvalidDataException($"{checksum.Name} and the release disagree about the SHA-256 of {archive.Name}");
                }
            }
            string actual;
            await using (var file = new FileStream(download, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
            await using (var hashing = new HashingStream(file))
            {
                await feed.DownloadAsync(archive.DownloadUrl, hashing, Math.Min(MaxArchiveBytes, archive.Bytes > 0 ? archive.Bytes : MaxArchiveBytes),
                    bytes => SetProgress(UpdateInstallPhase.Downloading, bytes), CancellationToken.None).ConfigureAwait(false);
                actual = hashing.HashHex();
            }
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"The download of {archive.Name} is damaged: its SHA-256 is {actual}, the release names {expected}");
            }
            SetProgress(UpdateInstallPhase.Preparing, archive.Bytes);
            var staged = await installation.StageAsync(download, version, CancellationToken.None).ConfigureAwait(false);
            SetProgress(UpdateInstallPhase.Restarting, archive.Bytes);
            logger.LogWarning("StripWolf Server {Version} is ready: the server restarts into it", version);
            restart.RequestUpdate(staged, TimeSpan.FromSeconds(1));
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Installing StripWolf Server {Version} failed; {Current} keeps running", version, CurrentVersion);
            lock (_lock)
            {
                _install = _install with { Phase = UpdateInstallPhase.Failed, Error = exception.Message };
            }
        }
        finally
        {
            TryDelete(download);
        }
    }

    // the .sha256 file: "<hex>  <file name>" (sha256sum, shasum -a 256)
    private async Task<string> ReadChecksumAsync(ReleaseAsset checksum, string archiveName)
    {
        using var buffer = new MemoryStream();
        await feed.DownloadAsync(checksum.DownloadUrl, buffer, 4096, null, CancellationToken.None).ConfigureAwait(false);
        var text = System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*') == archiveName && IsSha256(parts[0]))
            {
                return parts[0].ToLowerInvariant();
            }
        }
        throw new InvalidDataException($"{checksum.Name} names no SHA-256 for {archiveName}");
    }

    public static bool IsSha256(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigit);

    private void SetProgress(UpdateInstallPhase phase, long bytes)
    {
        lock (_lock)
        {
            _install = _install with { Phase = phase, Bytes = bytes };
        }
    }

    private static UpdateRelease ToRelease(ReleaseVersion version, Release release) => new(version,
        string.IsNullOrWhiteSpace(release.Name) ? version.Text : release.Name.Trim(), release.PreRelease || version.IsPreRelease, release.Published,
        release.Notes.Length > MaxNotesLength ? release.Notes[..MaxNotesLength] + "…" : release.Notes, release.PageUrl);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // a leftover in the cache folder; the next install overwrites it
        }
    }

    /// <summary>Hashes what is written through it (the SHA-256 of a download, computed as it arrives)</summary>
    private sealed class HashingStream(Stream inner) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public string HashHex() => Convert.ToHexStringLower(_hash.GetHashAndReset());

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => inner.Length;

        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            _hash.AppendData(buffer, offset, count);
            inner.Write(buffer, offset, count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _hash.AppendData(buffer.Span);
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hash.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
