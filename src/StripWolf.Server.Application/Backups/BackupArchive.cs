using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StripWolf.Server.Application.Backups;

/// <summary>Why a backup was made (the last part of its file name)</summary>
public static class BackupReasons
{
    /// <summary>The schedule (StripWolf:Backup:IntervalHours)</summary>
    public const string Scheduled = "scheduled";

    /// <summary>An admin asked for it</summary>
    public const string Manual = "manual";

    /// <summary>The server started in a new version (kept apart, StripWolf:Backup:KeepUpgrades)</summary>
    public const string Upgrade = "upgrade";

    /// <summary>Before a library was deleted</summary>
    public const string BeforeDelete = "before-delete";

    /// <summary>The database as it was before a restore replaced it</summary>
    public const string BeforeRestore = "before-restore";

    /// <summary>A backup file an admin uploaded (never removed by the retention)</summary>
    public const string Uploaded = "uploaded";

    public static bool IsKnown(string reason) => reason is Scheduled or Manual or Upgrade or BeforeDelete or BeforeRestore or Uploaded;
}

/// <summary>What a backup holds, from its <c>manifest.json</c></summary>
/// <param name="Created">When the copy was taken</param>
/// <param name="Reason">One of <see cref="BackupReasons"/></param>
/// <param name="ServerVersion">The server that made it</param>
/// <param name="SchemaVersion">The schema version of the copy</param>
/// <param name="DatabaseBytes">Size of the database inside</param>
/// <param name="DatabaseSha256">Lowercase hex SHA-256 of the database inside</param>
/// <param name="HasSecret">The server secret (<c>secret.key</c>) is inside</param>
/// <param name="ChangeMarker">See <see cref="IDatabaseBackups.ChangeMarkerAsync"/></param>
/// <param name="Counts">What the copy holds</param>
/// <param name="PreviousVersion">For an upgrade backup: the version the database came from</param>
public sealed record BackupManifest(DateTimeOffset Created, string Reason, string ServerVersion, int SchemaVersion, long DatabaseBytes,
    string DatabaseSha256, bool HasSecret, long ChangeMarker, DatabaseCounts Counts, string? PreviousVersion = null);

/// <summary>
/// The backup file format (docs/backup.md): a zip with <c>stripwolf.db</c> (a standalone, checked copy), <c>secret.key</c> and
/// <c>manifest.json</c>. Written to a temp name and renamed when complete, so a crash never leaves a file that looks like a backup.
/// </summary>
public static partial class BackupArchive
{
    public const string DatabaseEntry = "stripwolf.db";
    public const string SecretEntry = "secret.key";
    public const string ManifestEntry = "manifest.json";
    public const int Format = 1;

    /// <summary>The largest manifest read (it is a few hundred bytes)</summary>
    private const int MaxManifestBytes = 64 * 1024;

    /// <summary>The largest secret read (it is 64 bytes)</summary>
    private const int MaxSecretBytes = 4096;

    /// <summary>File names of backups: <c>stripwolf-backup-20261215-030000-scheduled.zip</c> (UTC time, then the reason)</summary>
    [GeneratedRegex(@"^stripwolf-backup-(\d{8}-\d{6})-([a-z-]{1,20})\.zip$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    /// <summary>The file name of a backup taken at <paramref name="created"/></summary>
    public static string FileName(DateTimeOffset created, string reason) =>
        "stripwolf-backup-" + created.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + reason + ".zip";

    /// <summary>
    /// The time and reason in a backup file name; false for any other name. Every name a request carries goes through this, so a
    /// name can never point outside the backup folder.
    /// </summary>
    public static bool TryParseName(string name, out DateTimeOffset created, out string reason)
    {
        created = default;
        reason = "";
        var match = NamePattern().Match(name);
        if (!match.Success || !BackupReasons.IsKnown(match.Groups[2].Value)
            || !DateTime.TryParseExact(match.Groups[1].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time))
        {
            return false;
        }
        created = new DateTimeOffset(time, TimeSpan.Zero);
        reason = match.Groups[2].Value;
        return true;
    }

    /// <summary>Lowercase hex SHA-256 of a file</summary>
    public static string Sha256(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>Writes a backup zip to <paramref name="target"/> (it must not exist) from a checked database copy and the secret file</summary>
    public static void Write(string target, string databaseFile, string? secretFile, BackupManifest manifest)
    {
        using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            // the manifest first, so reading it needs only the start of the file
            var manifestEntry = zip.CreateEntry(ManifestEntry, CompressionLevel.Optimal);
            using (var output = manifestEntry.Open())
            {
                WriteManifest(output, manifest);
            }
            if (secretFile is not null)
            {
                zip.CreateEntryFromFile(secretFile, SecretEntry, CompressionLevel.NoCompression);
            }
            zip.CreateEntryFromFile(databaseFile, DatabaseEntry, CompressionLevel.Optimal);
        }
        stream.Flush(flushToDisk: true);
    }

    /// <summary>The manifest of a backup zip, null when the file is not a readable backup</summary>
    public static BackupManifest? ReadManifest(string file)
    {
        try
        {
            using var zip = ZipFile.OpenRead(file);
            return ReadManifest(zip);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static BackupManifest? ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry(ManifestEntry);
        if (entry is null || entry.Length > MaxManifestBytes || zip.GetEntry(DatabaseEntry) is null)
        {
            return null;
        }
        using var input = entry.Open();
        using var buffer = new MemoryStream();
        input.CopyTo(buffer);
        try
        {
            using var document = JsonDocument.Parse(buffer.ToArray());
            var root = document.RootElement;
            if (root.GetProperty("format").GetInt32() != Format)
            {
                return null;
            }
            var counts = root.GetProperty("counts");
            var reason = root.GetProperty("reason").GetString() ?? "";
            return new BackupManifest(
                root.GetProperty("created").GetDateTimeOffset(),
                BackupReasons.IsKnown(reason) ? reason : BackupReasons.Manual,
                root.GetProperty("serverVersion").GetString() ?? "",
                root.GetProperty("schemaVersion").GetInt32(),
                root.GetProperty("databaseBytes").GetInt64(),
                root.GetProperty("databaseSha256").GetString() ?? "",
                root.GetProperty("hasSecret").GetBoolean(),
                root.GetProperty("changeMarker").GetInt64(),
                new DatabaseCounts(counts.GetProperty("libraries").GetInt64(), counts.GetProperty("series").GetInt64(),
                    counts.GetProperty("books").GetInt64(), counts.GetProperty("users").GetInt64(), counts.GetProperty("readProgress").GetInt64(),
                    counts.GetProperty("collections").GetInt64(), counts.GetProperty("readLists").GetInt64()),
                root.TryGetProperty("previousVersion", out var previous) && previous.ValueKind == JsonValueKind.String ? previous.GetString() : null);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static void WriteManifest(Stream output, BackupManifest manifest)
    {
        using var json = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteNumber("format", Format);
        json.WriteString("created", manifest.Created.ToUniversalTime());
        json.WriteString("reason", manifest.Reason);
        json.WriteString("serverVersion", manifest.ServerVersion);
        if (manifest.PreviousVersion is not null)
        {
            json.WriteString("previousVersion", manifest.PreviousVersion);
        }
        json.WriteNumber("schemaVersion", manifest.SchemaVersion);
        json.WriteNumber("databaseBytes", manifest.DatabaseBytes);
        json.WriteString("databaseSha256", manifest.DatabaseSha256);
        json.WriteBoolean("hasSecret", manifest.HasSecret);
        json.WriteNumber("changeMarker", manifest.ChangeMarker);
        json.WriteStartObject("counts");
        json.WriteNumber("libraries", manifest.Counts.Libraries);
        json.WriteNumber("series", manifest.Counts.Series);
        json.WriteNumber("books", manifest.Counts.Books);
        json.WriteNumber("users", manifest.Counts.Users);
        json.WriteNumber("readProgress", manifest.Counts.ReadProgress);
        json.WriteNumber("collections", manifest.Counts.Collections);
        json.WriteNumber("readLists", manifest.Counts.ReadLists);
        json.WriteEndObject();
        json.WriteEndObject();
    }

    /// <summary>
    /// Unpacks a backup into <paramref name="folder"/> (created; must be empty) and checks the database against the manifest: its size
    /// and SHA-256. Returns the manifest and the unpacked files; throws <see cref="InvalidDataException"/> for a broken or foreign file.
    /// Entries are written only under fixed names, never under names from the zip.
    /// </summary>
    public static (BackupManifest Manifest, string DatabaseFile, string? SecretFile) Extract(string file, string folder)
    {
        using var zip = ZipFile.OpenRead(file);
        var manifest = ReadManifest(zip) ?? throw new InvalidDataException("not a StripWolf backup (no readable manifest.json)");
        Directory.CreateDirectory(folder);
        var database = Path.Combine(folder, DatabaseEntry);
        var entry = zip.GetEntry(DatabaseEntry)!;
        if (entry.Length != manifest.DatabaseBytes)
        {
            throw new InvalidDataException("the database in the backup does not have the size its manifest names");
        }
        // the declared size is checked while copying too (a zip bomb cannot write more than the manifest promised)
        using (var input = entry.Open())
        using (var output = new FileStream(database, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024))
        {
            CopyAtMost(input, output, manifest.DatabaseBytes);
        }
        if (!string.Equals(Sha256(database), manifest.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("the database in the backup is damaged (its SHA-256 does not match the manifest)");
        }
        string? secret = null;
        if (manifest.HasSecret && zip.GetEntry(SecretEntry) is { } secretEntry)
        {
            if (secretEntry.Length > MaxSecretBytes)
            {
                throw new InvalidDataException("the secret in the backup is too large");
            }
            secret = Path.Combine(folder, SecretEntry);
            using var input = secretEntry.Open();
            using var output = new FileStream(secret, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            CopyAtMost(input, output, MaxSecretBytes);
        }
        return (manifest, database, secret);
    }

    private static void CopyAtMost(Stream input, Stream output, long limit)
    {
        var buffer = new byte[1024 * 1024];
        long total = 0;
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            total += read;
            if (total > limit)
            {
                throw new InvalidDataException("an entry of the backup is larger than declared");
            }
            output.Write(buffer, 0, read);
        }
    }
}
