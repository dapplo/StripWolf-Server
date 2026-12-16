using System.Collections.Concurrent;

namespace StripWolf.Server.Application.Backups;

/// <summary>A backup file in the backup folder</summary>
/// <param name="Name">File name (see <see cref="BackupArchive.FileName"/>)</param>
/// <param name="Created">When it was taken</param>
/// <param name="Reason">One of <see cref="BackupReasons"/></param>
/// <param name="Bytes">Size of the zip</param>
/// <param name="Manifest">Null when the file is not a readable backup</param>
/// <param name="Suspicious">It holds less than half the books of the backup before it</param>
/// <param name="Protected">The retention keeps it because newer backups look emptied</param>
public sealed record BackupInfo(string Name, DateTimeOffset Created, string Reason, long Bytes, BackupManifest? Manifest, bool Suspicious, bool Protected);

/// <summary>How the last backup went</summary>
public sealed record BackupResult(DateTimeOffset Time, string Reason, string? Name, string? Error);

/// <summary>The last check of the live database</summary>
public sealed record DatabaseCheckResult(DateTimeOffset Time, string? Problem);

/// <summary>
/// Backups of the database (docs/backup.md): verified, compressed copies with the server secret in the backup folder, one at a time;
/// the retention after each; the list, downloads, uploads and deletions for admins; and the restore request that restarts the
/// server into the chosen backup.
/// </summary>
public class BackupService(
    StripWolfOptions options,
    ServerPaths paths,
    IDatabaseBackups database,
    IDatabaseMaintenance maintenance,
    DiskSpace disk,
    ServerRestart restart,
    TimeProvider clock,
    ILogger<BackupService> logger,
    Infrastructure.BackgroundPause? pause = null)
{
    /// <summary>In the data folder: the backup a restart restores (written by <see cref="RequestRestoreAsync"/>)</summary>
    public const string RestoreRequestFileName = "restore-request.txt";

    /// <summary>In the data folder: a backup dropped there by hand is restored at the next start</summary>
    public const string DropInFileName = "restore.zip";

    /// <summary>Largest backup file an admin may upload</summary>
    public const long MaxUploadBytes = 64L * 1024 * 1024 * 1024;

    /// <summary>
    /// In the backup folder: the copy of the database the start of the server made before an upgrade, waiting to become the
    /// <c>upgrade</c> backup (<see cref="FinishPendingUpgradesAsync"/>). The start only copies; the check and the zip come after it.
    /// </summary>
    public const string PendingUpgradePrefix = ".pending-upgrade-";

    /// <summary>A backup before a deletion is skipped when one was made this recently and nothing changed since</summary>
    private static readonly TimeSpan RecentEnough = TimeSpan.FromMinutes(10);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, (long Bytes, DateTime Modified, BackupManifest? Manifest)> _manifests = new(StringComparer.Ordinal);

    /// <summary>The backup folder (<c>StripWolf:Backup:Path</c>, or <c>backups</c> in the data folder)</summary>
    public string Folder => ResolveFolder(options.Backup, paths.DataPath);

    /// <summary>The backup folder for <paramref name="settings"/> (a relative path is relative to the data folder)</summary>
    public static string ResolveFolder(BackupSettings settings, string dataPath) =>
        string.IsNullOrWhiteSpace(settings.Path) ? Path.Combine(dataPath, "backups") : Path.GetFullPath(settings.Path, dataPath);

    /// <summary>The backup that runs now (its reason and start), null when none does</summary>
    public (string Reason, DateTimeOffset Started)? Running { get; private set; }

    /// <summary>How the last backup went, null before the first one of this run</summary>
    public BackupResult? LastResult { get; private set; }

    /// <summary>The last check of the live database (daily and at start), null before the first</summary>
    public DatabaseCheckResult? LastCheck { get; private set; }

    /// <summary>Damage the database reported while running, null while all is well</summary>
    public DatabaseDamage? Damage => database.Damage;

    /// <summary>The backup folder is on the same file system as the data folder (null when it cannot be told)</summary>
    public bool? SameDiskAsData => StorageDevice.Same(EnsureFolder(), paths.DataPath);

    /// <summary>Free bytes on the backup folder's volume</summary>
    public long AvailableBytes => disk.Available(EnsureFolder());

    /// <summary>Every backup, newest first, with what the retention thinks of it</summary>
    public IReadOnlyList<BackupInfo> List()
    {
        var folder = EnsureFolder();
        var files = new List<(string Name, DateTimeOffset Created, string Reason, long Bytes, BackupManifest? Manifest)>();
        foreach (var file in Directory.EnumerateFiles(folder, "stripwolf-backup-*.zip"))
        {
            var name = Path.GetFileName(file);
            if (!BackupArchive.TryParseName(name, out var created, out var reason))
            {
                continue;
            }
            var info = new FileInfo(file);
            files.Add((name, created, reason, info.Length, ManifestOf(file, info)));
        }
        var plan = BackupRetention.Plan([.. files.Select(f => new BackupEntry(f.Name, f.Created, f.Reason, f.Manifest?.Counts.Books))],
            clock.GetUtcNow(), options.Backup);
        return [.. files.OrderByDescending(f => f.Created).ThenBy(f => f.Name, StringComparer.Ordinal)
            .Select(f => new BackupInfo(f.Name, f.Created, f.Reason, f.Bytes, f.Manifest, plan.Suspicious.Contains(f.Name), plan.Protected == f.Name))];
    }

    /// <summary>The newest backup whose file is a readable backup, null when there is none</summary>
    public BackupInfo? Latest() => List().FirstOrDefault(b => b.Manifest is not null);

    private BackupManifest? ManifestOf(string file, FileInfo info)
    {
        var name = Path.GetFileName(file);
        if (_manifests.TryGetValue(name, out var cached) && cached.Bytes == info.Length && cached.Modified == info.LastWriteTimeUtc)
        {
            return cached.Manifest;
        }
        var manifest = BackupArchive.ReadManifest(file);
        _manifests[name] = (info.Length, info.LastWriteTimeUtc, manifest);
        return manifest;
    }

    /// <summary>The full path of a backup by its file name; throws not found for any other name</summary>
    public string PathOf(string name)
    {
        if (!BackupArchive.TryParseName(name, out _, out _))
        {
            throw ServiceException.NotFound("No such backup");
        }
        var path = Path.Combine(EnsureFolder(), name);
        return File.Exists(path) ? path : throw ServiceException.NotFound("No such backup");
    }

    /// <summary>
    /// Takes a backup now and applies the retention afterwards. One at a time: a second call waits for the first. Throws
    /// <see cref="ServiceException"/> (507) when the backup folder has no room, and the database's own error when it cannot be read.
    /// </summary>
    public async Task<BackupInfo> CreateAsync(string reason, string? previousVersion = null, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var started = clock.GetUtcNow();
        Running = (reason, started);
        try
        {
            var info = await CreateLockedAsync(reason, previousVersion, cancellationToken).ConfigureAwait(false);
            LastResult = new BackupResult(clock.GetUtcNow(), reason, info.Name, null);
            logger.LogInformation("Backup {Name} written ({Bytes} bytes, {Seconds:0.0} s)", info.Name, info.Bytes, (clock.GetUtcNow() - started).TotalSeconds);
            Prune();
            return info;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LastResult = new BackupResult(clock.GetUtcNow(), reason, null, exception.Message);
            logger.LogWarning(exception, "Backup ({Reason}) failed", reason);
            throw;
        }
        finally
        {
            Running = null;
            _gate.Release();
        }
    }

    /// <summary>
    /// Turns the copies the start of the server made before an upgrade (<see cref="PendingUpgradePrefix"/>) into <c>upgrade</c>
    /// backups: checked completely, zipped with the secret, then the retention. The copy holds the database as the previous version
    /// left it (its <c>meta.server_version</c> is that version). A copy that fails its check is deleted and the failure logged; never
    /// throws but for cancellation, and a copy left by a stop is finished at the next start.
    /// </summary>
    public async Task FinishPendingUpgradesAsync(CancellationToken cancellationToken = default)
    {
        var folder = EnsureFolder();
        foreach (var pending in Directory.EnumerateFiles(folder, PendingUpgradePrefix + "*.db").Order(StringComparer.Ordinal).ToList())
        {
            if (pause?.IsPaused == true)
            {
                logger.LogInformation("The backup before the upgrade waits until the background work is resumed (its copy {File} is kept)", Path.GetFileName(pending));
            }
            // the copy is safe on disk: checking and zipping it is background work like any other
            if (pause is not null)
            {
                await pause.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            var started = clock.GetUtcNow();
            Running = (BackupReasons.Upgrade, started);
            try
            {
                var created = new DateTimeOffset(File.GetLastWriteTimeUtc(pending), TimeSpan.Zero);
                logger.LogInformation("Checking and packing the backup before the upgrade ({Bytes} bytes); this reads the whole copy", new FileInfo(pending).Length);
                var inspection = await Infrastructure.BackgroundThreads.RunLowered(() => database.InspectFile(pending), "StripWolf backup check")
                    .WaitAsync(cancellationToken).ConfigureAwait(false);
                var name = await BackupWriter.PackAsync(folder, pending, inspection, paths.SecretFile, BackupReasons.Upgrade, null, created,
                    cancellationToken).ConfigureAwait(false);
                var info = new FileInfo(Path.Combine(folder, name));
                var manifest = BackupArchive.ReadManifest(info.FullName);
                var previous = manifest?.PreviousVersion;
                _manifests[name] = (info.Length, info.LastWriteTimeUtc, manifest);
                LastResult = new BackupResult(clock.GetUtcNow(), BackupReasons.Upgrade, name, null);
                logger.LogInformation("Backup {Name} before the upgrade from {Previous} written ({Bytes} bytes, {Seconds:0.0} s)", name, previous,
                    info.Length, (clock.GetUtcNow() - started).TotalSeconds);
                Prune();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LastResult = new BackupResult(clock.GetUtcNow(), BackupReasons.Upgrade, null, exception.Message);
                logger.LogWarning(exception, "The backup before the upgrade failed");
                DeleteQuietly(pending);
            }
            finally
            {
                Running = null;
                _gate.Release();
            }
        }
    }

    /// <summary>Starts a backup in the background (an admin's "Back up now"); false when one already runs</summary>
    public bool Start(string reason)
    {
        if (Running is not null)
        {
            return false;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await CreateAsync(reason).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // noted in LastResult and the log
            }
        });
        return true;
    }

    private async Task<BackupInfo> CreateLockedAsync(string reason, string? previousVersion, CancellationToken cancellationToken)
    {
        var folder = EnsureFolder();
        var databaseBytes = maintenance.FilePath is { } live && File.Exists(live) ? new FileInfo(live).Length : 0;
        // room for the uncompressed copy and the zip beside it
        var needed = databaseBytes * 2 + 16 * 1024 * 1024;
        if (disk.Available(folder) < needed)
        {
            throw new ServiceException(ServiceError.InsufficientStorage, $"The backup folder has no room for a backup ({needed / (1024 * 1024)} MiB needed)");
        }
        var name = await BackupWriter.WriteAsync(folder, (copy, token) => database.SnapshotAsync(copy, token), paths.SecretFile, reason,
            previousVersion, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        var info = new FileInfo(Path.Combine(folder, name));
        var manifest = BackupArchive.ReadManifest(info.FullName);
        _manifests[name] = (info.Length, info.LastWriteTimeUtc, manifest);
        return new BackupInfo(name, manifest?.Created ?? clock.GetUtcNow(), reason, info.Length, manifest, false, false);
    }

    /// <summary>A backup before a library is deleted, unless one was taken in the last minutes and nothing changed since; never throws</summary>
    public async Task BeforeDeletionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var latest = Latest();
            if (latest?.Manifest is { } manifest && clock.GetUtcNow() - latest.Created < RecentEnough
                && manifest.ChangeMarker == await database.ChangeMarkerAsync(cancellationToken).ConfigureAwait(false))
            {
                return;
            }
            await CreateAsync(BackupReasons.BeforeDelete, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // the deletion goes ahead: the scheduled backups are still there (the failure is in LastResult and the log)
        }
    }

    /// <summary>Applies the retention: deletes the backups it does not keep. Does nothing while the database is damaged.</summary>
    public void Prune()
    {
        if (database.Damage is not null)
        {
            return;
        }
        var backups = List();
        var plan = BackupRetention.Plan([.. backups.Select(b => new BackupEntry(b.Name, b.Created, b.Reason, b.Manifest?.Counts.Books))],
            clock.GetUtcNow(), options.Backup);
        foreach (var name in plan.Delete)
        {
            DeleteQuietly(Path.Combine(Folder, name));
            _manifests.TryRemove(name, out _);
            logger.LogInformation("Backup {Name} removed by the retention", name);
        }
    }

    /// <summary>Deletes a backup</summary>
    public void Delete(string name)
    {
        var path = PathOf(name);
        File.Delete(path);
        _manifests.TryRemove(name, out _);
    }

    /// <summary>
    /// Stores an uploaded backup file in the backup folder after checking it completely (unpacked, its database checked). Returns the
    /// stored backup; throws bad request for a file that is not a usable backup.
    /// </summary>
    public async Task<BackupInfo> StoreUploadAsync(Stream content, CancellationToken cancellationToken = default)
    {
        var folder = EnsureFolder();
        var temp = Path.Combine(folder, ".upload-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true))
            {
                var buffer = new byte[1024 * 1024];
                long total = 0;
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxUploadBytes)
                    {
                        throw new ServiceException(ServiceError.PayloadTooLarge, "The file is too large for a backup");
                    }
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }
            var manifest = await Task.Run(() => Verify(temp), cancellationToken).ConfigureAwait(false);
            var name = BackupArchive.FileName(manifest.Created, BackupReasons.Uploaded);
            var target = Path.Combine(folder, name);
            if (!File.Exists(target))
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                File.Move(temp, target);
            }
            var info = new FileInfo(target);
            _manifests.TryRemove(name, out _);
            return new BackupInfo(name, manifest.Created, BackupReasons.Uploaded, info.Length, ManifestOf(target, info), false, false);
        }
        finally
        {
            DeleteQuietly(temp);
        }
    }

    /// <summary>Checks a backup file as a restore would (<see cref="BackupVerifier"/>); throws bad request with the reason when it is not usable</summary>
    public BackupManifest Verify(string file) =>
        BackupVerifier.Verify(file, Path.Combine(EnsureFolder(), ".verify-" + Guid.NewGuid().ToString("N")), database.InspectFile, database.LatestSchemaVersion);

    /// <summary>
    /// Restores a backup: checks it, notes it in the data folder and restarts the server, which then saves the current database aside,
    /// puts the backup in its place and starts on it (docs/backup.md, "Restoring").
    /// </summary>
    public async Task RequestRestoreAsync(string name, CancellationToken cancellationToken = default)
    {
        var path = PathOf(name);
        await Task.Run(() => Verify(path), cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(paths.DataPath, RestoreRequestFileName), name, cancellationToken).ConfigureAwait(false);
        logger.LogWarning("Restore of backup {Name} requested: the server restarts", name);
        restart.Request(TimeSpan.FromSeconds(1));
    }

    /// <summary>Runs the quick check of the live database and notes the result</summary>
    public async Task<DatabaseCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        string? problem;
        try
        {
            problem = await database.QuickCheckAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            problem = exception.Message;
        }
        LastCheck = new DatabaseCheckResult(clock.GetUtcNow(), problem);
        if (problem is not null)
        {
            logger.LogError("The database check found damage: {Problem}. Restore a backup on the Backups page (docs/backup.md)", problem);
        }
        return LastCheck;
    }

    /// <summary>Notes the check the server made before it opened the database</summary>
    public void NoteStartupCheck(DateTimeOffset time, string? problem) => LastCheck = new DatabaseCheckResult(time, problem);

    /// <summary>The restore the database came from, null when none</summary>
    public Task<RestoreRecord?> LastRestoreAsync(CancellationToken cancellationToken = default) => database.LastRestoreAsync(cancellationToken);

    /// <summary>The backup folder, created when missing; leftovers of an interrupted backup are removed when it is created</summary>
    private string EnsureFolder()
    {
        var folder = Folder;
        if (!Directory.Exists(folder))
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(folder);
            }
            else
            {
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        return folder;
    }

    /// <summary>Removes temp files and folders of backups, uploads and checks that a crash left behind (at start, nothing runs then)</summary>
    public void CleanTemporaryFiles()
    {
        var folder = EnsureFolder();
        foreach (var file in Directory.EnumerateFiles(folder, ".tmp-*").Concat(Directory.EnumerateFiles(folder, ".upload-*")))
        {
            DeleteQuietly(file);
        }
        foreach (var leftover in Directory.EnumerateDirectories(folder, ".verify-*"))
        {
            try
            {
                Directory.Delete(leftover, recursive: true);
            }
            catch (IOException)
            {
                // tried again at the next start
            }
        }
    }

    private static void DeleteQuietly(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // a leftover temp file is removed by CleanTemporaryFiles at the next start
        }
    }
}
