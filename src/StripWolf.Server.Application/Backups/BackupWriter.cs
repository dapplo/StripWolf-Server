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
        var zip = temp + ".zip";
        try
        {
            var inspection = await snapshot(copy, cancellationToken).ConfigureAwait(false);
            if (!inspection.Ok || inspection.Counts is null)
            {
                throw new InvalidDataException("The copy of the database failed its check: " + inspection.Problem);
            }
            var secret = File.Exists(secretFile) ? secretFile : null;
            var manifest = new BackupManifest(created, reason, ServerVersion.Current, inspection.SchemaVersion, inspection.Bytes,
                BackupArchive.Sha256(copy), secret is not null, inspection.ChangeMarker, inspection.Counts, previousVersion);
            await Task.Run(() => BackupArchive.Write(zip, copy, secret, manifest), cancellationToken).ConfigureAwait(false);
            File.Delete(copy);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(zip, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            var name = FreeName(folder, created, reason);
            File.Move(zip, Path.Combine(folder, name));
            return name;
        }
        finally
        {
            DeleteQuietly(copy);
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
