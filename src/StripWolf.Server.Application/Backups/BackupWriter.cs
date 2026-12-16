namespace StripWolf.Server.Application.Backups;

/// <summary>
/// Writes one backup file: a checked copy of the database, its SHA-256 and the manifest, zipped with the server secret under a temp
/// name and renamed when complete (mode 600: it holds the secret and the password hashes). Shared by <see cref="BackupService"/> and
/// the start of the server, which backs up before an upgrade and before a restore, when no <see cref="BackupService"/> exists yet.
/// </summary>
public static class BackupWriter
{
    /// <summary>Writes the backup and returns its file name</summary>
    /// <param name="folder">The backup folder (exists)</param>
    /// <param name="snapshot">Writes a checked copy of the database to the given file</param>
    /// <param name="secretFile">The server secret, left out when the file does not exist</param>
    public static async Task<string> WriteAsync(string folder, Func<string, CancellationToken, Task<DatabaseInspection>> snapshot, string secretFile,
        string reason, string? previousVersion, DateTimeOffset created, CancellationToken cancellationToken = default)
    {
        var temp = Path.Combine(folder, ".tmp-" + Guid.NewGuid().ToString("N"));
        var copy = temp + ".db";
        try
        {
            var inspection = await snapshot(copy, cancellationToken).ConfigureAwait(false);
            return await PackAsync(folder, copy, inspection, secretFile, reason, previousVersion, created, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DeleteQuietly(copy);
        }
    }

    /// <summary>
    /// Writes the backup of a copy of the database that is already checked (<paramref name="inspection"/>) and returns its file name.
    /// The copy is deleted once the backup is complete; it stays when this fails or is cancelled.
    /// </summary>
    public static async Task<string> PackAsync(string folder, string copy, DatabaseInspection inspection, string secretFile, string reason,
        string? previousVersion, DateTimeOffset created, CancellationToken cancellationToken = default)
    {
        var zip = Path.Combine(folder, ".tmp-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            if (!inspection.Ok || inspection.Counts is null)
            {
                throw new InvalidDataException("The copy of the database failed its check: " + inspection.Problem);
            }
            var secret = File.Exists(secretFile) ? secretFile : null;
            // the checksum and the zip read the whole copy and compress it: minutes of CPU on a NAS, at the background priority
            var sha256 = await Infrastructure.BackgroundThreads.RunLowered(() => BackupArchive.Sha256(copy), "StripWolf backup").WaitAsync(cancellationToken).ConfigureAwait(false);
            var manifest = new BackupManifest(created, reason, ServerVersion.Current, inspection.SchemaVersion, inspection.Bytes,
                sha256, secret is not null, inspection.ChangeMarker, inspection.Counts,
                // a copy made before an upgrade still names the version that wrote it
                previousVersion ?? (reason == BackupReasons.Upgrade ? inspection.ServerVersion : null));
            await Infrastructure.BackgroundThreads.RunLowered(() =>
            {
                BackupArchive.Write(zip, copy, secret, manifest);
                return true;
            }, "StripWolf backup").WaitAsync(cancellationToken).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(zip, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            var name = FreeName(folder, created, reason);
            File.Move(zip, Path.Combine(folder, name));
            DeleteQuietly(copy);
            return name;
        }
        finally
        {
            DeleteQuietly(zip);
        }
    }

    private static string FreeName(string folder, DateTimeOffset created, string reason)
    {
        // two backups in one second (a restart right after a backup) get the next free second
        var time = created;
        while (File.Exists(Path.Combine(folder, BackupArchive.FileName(time, reason))))
        {
            time = time.AddSeconds(1);
        }
        return BackupArchive.FileName(time, reason);
    }

    private static void DeleteQuietly(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // removed by BackupService.CleanTemporaryFiles at the next start
        }
    }
}
