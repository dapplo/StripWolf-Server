using System.Globalization;
using StripWolf.Server.Application.Backups;
using StripWolf.Server.Persistence;

namespace StripWolf.Server.Recovery;

/// <summary>
/// Puts a backup in the place of the database before the server opens it (docs/backup.md, "Recovering"): the backup is unpacked and
/// checked first; a readable current database is backed up (<c>before-restore</c>), a damaged one is moved into a
/// <c>damaged-&lt;time&gt;</c> folder of the data folder (never deleted); then the backup's database and secret take their places and
/// the restored file is prepared (<see cref="DatabaseFiles.PrepareRestored"/>).
/// </summary>
public sealed class DatabaseRestore(string dataPath, string backupFolder, TimeProvider clock, ILogger logger)
{
    private static readonly TimeSpan BusyTimeout = TimeSpan.FromSeconds(10);

    public string DatabaseFile => Path.Combine(dataPath, DatabaseFiles.FileName);

    public string SecretFile => Path.Combine(dataPath, "secret.key");

    /// <summary>Restores <paramref name="backupFile"/>; throws <see cref="InvalidDataException"/> (nothing changed) when the backup is not usable</summary>
    public async Task<BackupManifest> RestoreAsync(string backupFile, string backupName, CancellationToken cancellationToken)
    {
        var temp = Path.Combine(dataPath, ".restore-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (manifest, database, secret) = BackupArchive.Extract(backupFile, temp);
            var inspection = DatabaseFiles.Inspect(database, full: true);
            if (!inspection.Ok)
            {
                throw new InvalidDataException("the database in the backup is damaged: " + inspection.Problem);
            }
            if (inspection.SchemaVersion > DatabaseFiles.LatestSchemaVersion)
            {
                throw new InvalidDataException($"the backup comes from a newer server ({manifest.ServerVersion}); update this server first");
            }
            await SetCurrentAsideAsync(cancellationToken);

            File.Move(database, DatabaseFile);
            if (secret is not null)
            {
                if (File.Exists(SecretFile) && !File.ReadAllBytes(SecretFile).AsSpan().SequenceEqual(File.ReadAllBytes(secret)))
                {
                    // kept: it signed the API keys and sessions made after the backup
                    File.Move(SecretFile, SecretFile + ".before-restore-" + Stamp(clock.GetUtcNow()));
                }
                else if (File.Exists(SecretFile))
                {
                    File.Delete(SecretFile);
                }
                File.Move(secret, SecretFile);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(SecretFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
            }
            DatabaseFiles.PrepareRestored(DatabaseFile, backupName, manifest.Created, clock.GetUtcNow());
            ClearUploads();
            logger.LogWarning("Restored backup {Name} from {Created:u}: changes made after that time are not in the database", backupName, manifest.Created);
            return manifest;
        }
        finally
        {
            DeleteFolder(temp);
        }
    }

    /// <summary>
    /// Moves the database files (and SQLite's companion files) into <c>&lt;label&gt;-&lt;time&gt;</c> in the data folder; returns that
    /// folder, or null when there was nothing to move
    /// </summary>
    public string? MoveAside(string label)
    {
        var files = DatabaseFiles.WithCompanions(DatabaseFile).Where(File.Exists).ToList();
        if (files.Count == 0)
        {
            return null;
        }
        var folder = Path.Combine(dataPath, label + "-" + Stamp(clock.GetUtcNow()));
        Directory.CreateDirectory(folder);
        foreach (var file in files)
        {
            File.Move(file, Path.Combine(folder, Path.GetFileName(file)));
        }
        logger.LogWarning("The database files were moved to {Folder}", folder);
        return folder;
    }

    /// <summary>A readable current database becomes a before-restore backup, a damaged one is moved aside</summary>
    private async Task SetCurrentAsideAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(DatabaseFile))
        {
            MoveAside("replaced");
            return;
        }
        if (DatabaseFiles.Inspect(DatabaseFile, full: false).Ok)
        {
            try
            {
                Directory.CreateDirectory(backupFolder);
                var name = await BackupWriter.WriteAsync(backupFolder, (copy, _) => Task.FromResult(DatabaseFiles.Snapshot(DatabaseFile, copy, BusyTimeout)),
                    SecretFile, BackupReasons.BeforeRestore, null, clock.GetUtcNow(), cancellationToken);
                logger.LogInformation("The database before the restore was saved as backup {Name}", name);
                foreach (var file in DatabaseFiles.WithCompanions(DatabaseFile).Where(File.Exists))
                {
                    File.Delete(file);
                }
                return;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "The database before the restore could not be backed up; it is moved aside instead");
            }
        }
        MoveAside("damaged");
    }

    /// <summary>Unfinished uploads and sync downloads: the restored database knows nothing of them</summary>
    private void ClearUploads()
    {
        var uploads = Path.Combine(dataPath, "uploads");
        if (!Directory.Exists(uploads))
        {
            return;
        }
        foreach (var file in Directory.EnumerateFiles(uploads))
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
                // the upload sweeper removes what it does not know
            }
        }
    }

    /// <summary>Removes the temp folders of interrupted restores</summary>
    public void CleanTemporaryFiles()
    {
        foreach (var folder in Directory.EnumerateDirectories(dataPath, ".restore-*"))
        {
            DeleteFolder(folder);
        }
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (IOException)
        {
            // removed at the next start
        }
    }

    public static string Stamp(DateTimeOffset time) => time.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
}
