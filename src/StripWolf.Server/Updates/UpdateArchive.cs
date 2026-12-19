using System.Formats.Tar;
using System.IO.Compression;

namespace StripWolf.Server.Updates;

/// <summary>
/// Unpacks a downloaded release archive (zip for Windows, tar.gz elsewhere, as <c>build/package.sh</c> packs them) into an empty
/// folder. The archive is untrusted input like any download: every entry must land inside the folder (no absolute paths, no
/// <c>..</c>), only plain files and folders are taken (no links, devices or pipes), and the number of entries and the unpacked size
/// are bounded. File modes from a tar keep the permission bits only (no setuid).
/// </summary>
public static class UpdateArchive
{
    /// <summary>More entries than this are refused (a release has about 300)</summary>
    public const int MaxEntries = 20_000;

    /// <summary>More unpacked bytes than this are refused (a release is about 70 MB unpacked)</summary>
    public const long MaxBytes = 2L * 1024 * 1024 * 1024;

    private const UnixFileMode PermissionBits = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>Unpacks <paramref name="archive"/> (a zip, else a tar.gz) into <paramref name="target"/></summary>
    public static void Extract(string archive, bool zip, string target, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(target);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)) + Path.DirectorySeparatorChar;
        var budget = new Budget();
        if (zip)
        {
            ExtractZip(archive, root, budget, cancellationToken);
        }
        else
        {
            ExtractTarGz(archive, root, budget, cancellationToken);
        }
    }

    private static void ExtractZip(string archive, string root, Budget budget, CancellationToken cancellationToken)
    {
        using var zip = ZipFile.OpenRead(archive);
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            budget.Entry();
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                if (Resolve(root, entry.FullName) is { } folder)
                {
                    Directory.CreateDirectory(folder);
                }
                continue;
            }
            var path = Resolve(root, entry.FullName) ?? throw new InvalidDataException("The archive holds a file without a name");
            // a link stored by a Unix zip (its mode in the upper bits of the external attributes)
            if (((entry.ExternalAttributes >> 16) & 0xF000) is 0xA000)
            {
                throw new InvalidDataException($"The archive holds a link ({entry.FullName})");
            }
            budget.Bytes(entry.Length);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var source = entry.Open();
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            CopyBounded(source, file, entry.Length);
        }
    }

    private static void ExtractTarGz(string archive, string root, Budget budget, CancellationToken cancellationToken)
    {
        using var file = File.OpenRead(archive);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        while (tar.GetNextEntry() is { } entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            budget.Entry();
            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    if (Resolve(root, entry.Name) is { } folder)
                    {
                        Directory.CreateDirectory(folder);
                    }
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    budget.Bytes(entry.Length);
                    var path = Resolve(root, entry.Name) ?? throw new InvalidDataException("The archive holds a file without a name");
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    {
                        if (entry.DataStream is { } data)
                        {
                            CopyBounded(data, target, entry.Length);
                        }
                    }
                    if (!OperatingSystem.IsWindows())
                    {
                        File.SetUnixFileMode(path, (entry.Mode & PermissionBits) | UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                    break;
                // pax and GNU headers that only describe the next entry
                case TarEntryType.ExtendedAttributes or TarEntryType.GlobalExtendedAttributes or TarEntryType.LongPath or TarEntryType.LongLink:
                    break;
                default:
                    throw new InvalidDataException($"The archive holds a {entry.EntryType} entry ({entry.Name}); only files and folders are allowed");
            }
        }
    }

    /// <summary>The full path of an entry, which must be inside <paramref name="root"/>; null for the archive's own folder (<c>./</c>)</summary>
    internal static string? Resolve(string root, string name)
    {
        var relative = name.Replace('\\', '/');
        while (relative.StartsWith("./", StringComparison.Ordinal))
        {
            relative = relative[2..];
        }
        relative = relative.TrimEnd('/');
        if (relative is "" or ".")
        {
            return null;
        }
        if (relative.StartsWith('/') || Path.IsPathRooted(relative) || relative.Contains(':') || relative.Split('/').Any(part => part is ".." or ""))
        {
            throw new InvalidDataException($"The archive holds an entry outside its folder ({name})");
        }
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new InvalidDataException($"The archive holds an entry outside its folder ({name})");
        }
        return full;
    }

    // never more than the entry says it holds (a lying header must not fill the disk)
    private static void CopyBounded(Stream source, Stream target, long length)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = source.Read(buffer)) > 0)
        {
            total += read;
            if (total > length)
            {
                throw new InvalidDataException("An archive entry is larger than its header says");
            }
            target.Write(buffer, 0, read);
        }
    }

    private sealed class Budget
    {
        private int _entries;
        private long _bytes;

        public void Entry()
        {
            if (++_entries > MaxEntries)
            {
                throw new InvalidDataException($"The archive holds more than {MaxEntries} entries");
            }
        }

        public void Bytes(long length)
        {
            if (length < 0 || (_bytes += length) > MaxBytes)
            {
                throw new InvalidDataException($"The archive unpacks to more than {MaxBytes} bytes");
            }
        }
    }
}
