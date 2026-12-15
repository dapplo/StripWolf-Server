namespace StripWolf.Server.Application.Backups;

/// <summary>Checks a backup file completely before it is stored or restored</summary>
public static class BackupVerifier
{
    /// <summary>
    /// Unpacks <paramref name="file"/> into <paramref name="tempFolder"/> (removed afterwards) and checks it as a restore would: the
    /// manifest, the size and SHA-256 of the database, its integrity, and that this server knows its schema. Throws a bad-request
    /// <see cref="ServiceException"/> with the reason when it is not usable.
    /// </summary>
    public static BackupManifest Verify(string file, string tempFolder, Func<string, DatabaseInspection> inspect, int latestSchemaVersion)
    {
        try
        {
            var (manifest, databaseFile, _) = BackupArchive.Extract(file, tempFolder);
            var inspection = inspect(databaseFile);
            if (!inspection.Ok)
            {
                throw ServiceException.BadRequest("The database in the backup is damaged: " + inspection.Problem);
            }
            if (inspection.SchemaVersion > latestSchemaVersion)
            {
                throw ServiceException.BadRequest($"The backup comes from a newer server ({manifest.ServerVersion}); update this server first");
            }
            return manifest;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            throw ServiceException.BadRequest("Not a usable backup: " + exception.Message);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempFolder))
                {
                    Directory.Delete(tempFolder, recursive: true);
                }
            }
            catch (IOException)
            {
                // a leftover temp folder is removed with the next start's cleanup
            }
        }
    }
}
