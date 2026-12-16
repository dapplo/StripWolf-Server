using StripWolf.Server.Application.Backups;
using StripWolf.Server.Persistence;

namespace StripWolf.Server.Recovery;

/// <summary>What the start found about the database</summary>
public enum DatabaseState
{
    /// <summary>A readable database, or none on a new installation</summary>
    Ready,

    /// <summary>The database file is gone, but the data folder was used before (secret, thumbnails or backups exist)</summary>
    Missing,

    /// <summary>The database file failed its check</summary>
    Damaged,
}

/// <summary>
/// Everything that happens to the database file before the server opens it (docs/backup.md): a restore an admin asked for (the
/// Backups page, or a <c>restore.zip</c> dropped into the data folder), the check of the file, the restore without asking
/// (<c>StripWolf:Backup:RestoreFrom</c>) or the recovery page when it is missing or damaged, and the backup before an upgrade.
/// </summary>
public sealed class DatabaseStartup(StripWolfOptions options, ServerPaths paths, TimeProvider clock, ILogger logger, StartupProgress? progress = null)
{
    private static readonly TimeSpan BusyTimeout = TimeSpan.FromSeconds(10);

    private readonly DatabaseRestore _restore = new(paths.DataPath, BackupService.ResolveFolder(options.Backup, paths.DataPath), clock, logger);

    public string BackupFolder => BackupService.ResolveFolder(options.Backup, paths.DataPath);

    public DatabaseRestore Restore => _restore;

    /// <summary>A backup was restored during this start</summary>
    public bool Restored { get; private set; }

    /// <summary>The result of the check before the database was opened (for the Server and Backups pages), null when it was skipped</summary>
    public (DateTimeOffset Time, string? Problem)? Check { get; private set; }

    /// <summary>Runs the steps; false when the server should not start (it was stopped while it waited on the recovery page)</summary>
    public async Task<bool> PrepareAsync(Func<DatabaseState, string?, CancellationToken, Task<bool>> recover, CancellationToken cancellationToken)
    {
        _restore.CleanTemporaryFiles();
        await RestoreRequestedAsync(cancellationToken);
        var (state, problem) = InspectLogged();
        if (state != DatabaseState.Ready)
        {
            logger.LogError(state == DatabaseState.Missing
                ? "The database file is missing, but this data folder was used before"
                : "The database file is damaged: {Problem}", problem);
            progress?.Begin(StartupStep.Restoring);
            if (!await RestoreAutomaticallyAsync(cancellationToken))
            {
                logger.LogWarning("The server waits on its recovery page: open it in a browser to restore a backup (docs/backup.md)");
                if (!await recover(state, problem, cancellationToken))
                {
                    return false;
                }
            }
            Check = (clock.GetUtcNow(), null);
            return true;
        }
        await BackupBeforeUpgradeAsync(cancellationToken);
        PrepareLayout();
        return true;
    }

    /// <summary>
    /// A new database is created with copy-on-write off, so it never fragments on btrfs; an existing one that did fragment gets a
    /// hint in the log, with the fix (docs/install.md, "Troubleshooting")
    /// </summary>
    private void PrepareLayout()
    {
        var file = _restore.DatabaseFile;
        try
        {
            if (!File.Exists(file))
            {
                Directory.CreateDirectory(paths.DataPath);
                if (FileLayout.CreateEmptyNoCow(file))
                {
                    logger.LogInformation("New database created with copy-on-write off (keeps it in one piece on btrfs)");
                }
                return;
            }
            if (FileLayout.Inspect(file) is not ({ } extents, var noCow))
            {
                return;
            }
            var bytes = new FileInfo(file).Length;
            if (!FileLayout.IsFragmented(bytes, extents))
            {
                return;
            }
            if (noCow == true)
            {
                logger.LogWarning("The database file ({Megabytes} MB) lies in {Extents} pieces on disk, so reading it is slow. With the server " +
                    "stopped, run 'btrfs filesystem defragment' on stripwolf.db in the data folder (docs/install.md, Troubleshooting)",
                    bytes / (1024 * 1024), extents);
            }
            else
            {
                logger.LogWarning("The database file ({Megabytes} MB) lies in {Extents} pieces on disk, so reading it is slow: copy-on-write " +
                    "(btrfs) scatters every change. With the server stopped, in the data folder: 'chattr +C .', then copy stripwolf.db to a " +
                    "new file and move it back (docs/install.md, Troubleshooting)", bytes / (1024 * 1024), extents);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // only a help: SQLite creates the file itself, and the hint is skipped
        }
    }

    /// <summary><see cref="Inspect"/> with the step shown on the starting page and its time in the log</summary>
    private (DatabaseState State, string? Problem) InspectLogged()
    {
        var file = _restore.DatabaseFile;
        if (!File.Exists(file) || !options.Backup.CheckOnStart)
        {
            return Inspect();
        }
        if (ClosedCleanly(file))
        {
            logger.LogInformation("The database was closed cleanly at the last stop, so the check at start is skipped (the daily check runs in the background)");
            return Inspect();
        }
        progress?.Begin(StartupStep.Checking);
        logger.LogInformation("Checking the database ({Megabytes} MB): the last stop did not close it cleanly", new FileInfo(file).Length / (1024 * 1024));
        var started = clock.GetTimestamp();
        Prefetch(file);
        var result = Inspect();
        if (result.State == DatabaseState.Ready)
        {
            logger.LogInformation("The database is fine ({Seconds:0.0} s)", clock.GetElapsedTime(started).TotalSeconds);
        }
        return result;
    }

    /// <summary>
    /// Whether the last server that had the database open closed it: SQLite removes the write-ahead log when the last connection
    /// closes, so a log left beside the file means a crash, a kill or a power cut (the case a check at start is for). A file without
    /// a log (a clean stop, a restored backup, a file from before WAL) needs no check before it is opened; the daily check and every
    /// read that hits damage still notice a file that went bad on disk.
    /// </summary>
    public static bool ClosedCleanly(string file)
    {
        var wal = new FileInfo(file + "-wal");
        return !wal.Exists || wal.Length == 0;
    }

    /// <summary>
    /// Reads the file once from start to end, so the check (or the copy) that follows finds it in the file cache: they walk the
    /// database in b-tree order, which on a spinning disk is mostly random reads (a 530 MB database took 5 minutes on a NAS); one
    /// sequential read costs seconds. The cache pages are the kernel's to drop again.
    /// </summary>
    private void Prefetch(string file)
    {
        var started = clock.GetTimestamp();
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan);
            var buffer = new byte[1024 * 1024];
            while (stream.Read(buffer, 0, buffer.Length) > 0)
            {
            }
            logger.LogInformation("Read the database file ahead ({Seconds:0.0} s)", clock.GetElapsedTime(started).TotalSeconds);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // only a speed-up: the check or the copy reads the file anyway and reports what is wrong
        }
    }

    /// <summary>
    /// Whether the database is ready, missing or damaged. A file the last stop closed cleanly is only opened and read far enough to
    /// know it is a StripWolf database; any other file gets the structural check (<c>PRAGMA quick_check</c>) too.
    /// </summary>
    public (DatabaseState State, string? Problem) Inspect()
    {
        var file = _restore.DatabaseFile;
        if (!File.Exists(file))
        {
            var usedBefore = File.Exists(paths.SecretFile)
                || (Directory.Exists(paths.ThumbnailsPath) && Directory.EnumerateFiles(paths.ThumbnailsPath).Any())
                || ListBackups().Count > 0;
            return usedBefore ? (DatabaseState.Missing, "the database file is missing") : (DatabaseState.Ready, null);
        }
        if (!options.Backup.CheckOnStart)
        {
            return (DatabaseState.Ready, null);
        }
        var check = !ClosedCleanly(file);
        var inspection = DatabaseFiles.Inspect(file, full: false, check: check);
        if (check)
        {
            Check = (clock.GetUtcNow(), inspection.Problem);
        }
        return inspection.Ok ? (DatabaseState.Ready, null) : (DatabaseState.Damaged, inspection.Problem);
    }

    /// <summary>The backups in the backup folder with a readable manifest, newest first</summary>
    public IReadOnlyList<(string Name, string Path, BackupManifest Manifest)> ListBackups()
    {
        if (!Directory.Exists(BackupFolder))
        {
            return [];
        }
        var backups = new List<(string, string, BackupManifest)>();
        foreach (var file in Directory.EnumerateFiles(BackupFolder, "stripwolf-backup-*.zip"))
        {
            var name = Path.GetFileName(file);
            if (BackupArchive.TryParseName(name, out _, out _) && BackupArchive.ReadManifest(file) is { } manifest)
            {
                backups.Add((name, file, manifest));
            }
        }
        return [.. backups.OrderByDescending(b => b.Item3.Created).ThenBy(b => b.Item1, StringComparer.Ordinal)];
    }

    /// <summary>Restores a backup of the backup folder by name; false (and logged) when it is not usable</summary>
    public async Task<bool> RestoreAsync(string name, CancellationToken cancellationToken)
    {
        if (!BackupArchive.TryParseName(name, out _, out _) || !File.Exists(Path.Combine(BackupFolder, name)))
        {
            logger.LogError("Restore: there is no backup {Name} in {Folder}", name, BackupFolder);
            return false;
        }
        progress?.Begin(StartupStep.Restoring);
        try
        {
            await _restore.RestoreAsync(Path.Combine(BackupFolder, name), name, cancellationToken);
            Restored = true;
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            logger.LogError("Restore of {Name} failed, the database was not changed: {Reason}", name, exception.Message);
            return false;
        }
    }

    /// <summary>The restore the Backups page asked for, or a backup dropped into the data folder as restore.zip</summary>
    private async Task RestoreRequestedAsync(CancellationToken cancellationToken)
    {
        var request = Path.Combine(paths.DataPath, BackupService.RestoreRequestFileName);
        if (File.Exists(request))
        {
            var name = (await File.ReadAllTextAsync(request, cancellationToken)).Trim();
            File.Delete(request);
            await RestoreAsync(name, cancellationToken);
        }
        var dropped = Path.Combine(paths.DataPath, BackupService.DropInFileName);
        if (File.Exists(dropped))
        {
            var stamp = DatabaseRestore.Stamp(clock.GetUtcNow());
            progress?.Begin(StartupStep.Restoring);
            try
            {
                await _restore.RestoreAsync(dropped, BackupService.DropInFileName, cancellationToken);
                Restored = true;
                File.Move(dropped, Path.Combine(paths.DataPath, "restore.done-" + stamp + ".zip"));
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                logger.LogError("restore.zip could not be restored, the database was not changed: {Reason}", exception.Message);
                File.Move(dropped, Path.Combine(paths.DataPath, "restore.failed-" + stamp + ".zip"));
            }
        }
    }

    /// <summary>StripWolf:Backup:RestoreFrom: <c>latest</c> tries the newest backups in turn, a file name only that one</summary>
    private async Task<bool> RestoreAutomaticallyAsync(CancellationToken cancellationToken)
    {
        var from = options.Backup.RestoreFrom?.Trim();
        if (string.IsNullOrEmpty(from))
        {
            return false;
        }
        if (!string.Equals(from, "latest", StringComparison.OrdinalIgnoreCase))
        {
            return await RestoreAsync(from, cancellationToken);
        }
        foreach (var (name, _, manifest) in ListBackups())
        {
            if (manifest.Reason == BackupReasons.BeforeRestore)
            {
                // the database a restore replaced: often the damaged one's last good state, but not chosen without asking
                continue;
            }
            if (await RestoreAsync(name, cancellationToken))
            {
                return true;
            }
        }
        logger.LogError("StripWolf:Backup:RestoreFrom=latest: no usable backup in {Folder}", BackupFolder);
        return false;
    }

    /// <summary>
    /// The backup before a new server version opens the database (and may migrate it). Only the copy is made here, so the server
    /// answers sooner: <see cref="BackupService.FinishPendingUpgradesAsync"/> checks and zips it once the server runs.
    /// </summary>
    private Task BackupBeforeUpgradeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var file = _restore.DatabaseFile;
        if (!File.Exists(file))
        {
            return Task.CompletedTask;
        }
        var inspection = DatabaseFiles.Inspect(file, full: false, check: false);
        if (inspection.ServerVersion is not { } previous || previous == ServerVersion.Current)
        {
            return Task.CompletedTask;
        }
        progress?.Begin(StartupStep.BackingUp);
        logger.LogInformation("Copying the database ({Megabytes} MB) for the backup before the upgrade from {Previous} to {Current}",
            inspection.Bytes / (1024 * 1024), previous, ServerVersion.Current);
        var started = clock.GetTimestamp();
        var pending = Path.Combine(BackupFolder, BackupService.PendingUpgradePrefix + DatabaseRestore.Stamp(clock.GetUtcNow()) + ".db");
        try
        {
            Directory.CreateDirectory(BackupFolder);
            // a cleanly closed file holds everything (no write-ahead log): a copy-on-write clone takes a moment on btrfs, where a
            // database that grew over months is so fragmented that reading it through takes minutes
            if (ClosedCleanly(file) && FileClone.TryClone(file, pending))
            {
                DatabaseFiles.MakeStandalone(pending, BusyTimeout);
                logger.LogInformation("Database cloned (copy-on-write)");
            }
            else
            {
                Prefetch(file);
                DatabaseFiles.Copy(file, pending, BusyTimeout);
            }
            if (!OperatingSystem.IsWindows())
            {
                // like the backups: the copy holds the password hashes
                File.SetUnixFileMode(pending, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            logger.LogInformation("Database copied ({Seconds:0.0} s); the backup is checked and zipped once the server runs",
                clock.GetElapsedTime(started).TotalSeconds);
        }
        catch (Exception exception) when (exception is IOException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "The backup before the upgrade from {Previous} failed; the server starts anyway", previous);
            try
            {
                File.Delete(pending);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // BackupService.FinishPendingUpgradesAsync tries it and deletes it when it fails its check
            }
        }
        return Task.CompletedTask;
    }
}
