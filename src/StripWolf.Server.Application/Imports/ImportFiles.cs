namespace StripWolf.Server.Application.Imports;

/// <summary>
/// The files of an import folder: which are looked at, which are no comics, and moving one into a hidden folder. Every path is checked to
/// stay inside the folder, and links are never followed.
/// </summary>
internal static class ImportFiles
{
    /// <summary>The hidden folder in an import folder that keeps the originals of placed files</summary>
    internal const string ImportedFolderName = ".imported";

    /// <summary>The hidden folder in an import folder that holds the files an admin set aside</summary>
    internal const string RejectedFolderName = ".rejected";

    /// <summary>Files looked at per walk of one folder; more are found by later walks once these are done</summary>
    internal const int MaxFilesPerWalk = 2_000;

    /// <summary>Endings of files that are still being written by a browser, a download tool or a copy</summary>
    private static readonly string[] PartialEndings = [".part", ".partial", ".crdownload", ".download", ".tmp", ".temp", ".filepart", ".!qb", ".opdownload"];

    /// <summary>
    /// The book files of an import folder by path relative to it ('/' separated): no dot files or folders (<c>.imported</c>,
    /// <c>.rejected</c>), no NAS system folders, no links, no files still being downloaded; at most <see cref="MaxFilesPerWalk"/>
    /// </summary>
    internal static Dictionary<string, FileInfo> Walk(string root)
    {
        var found = new Dictionary<string, FileInfo>(StringComparer.Ordinal);
        foreach (var file in Entries(root).OfType<FileInfo>().Where(file => BookFormats.IsBookFile(file.Name) && !IsPartial(file.Name)).Take(MaxFilesPerWalk))
        {
            found[RelativePath(root, file)] = file;
        }
        return found;
    }

    /// <summary>
    /// The files of an import folder with one of these endings, at most <see cref="MaxFilesPerWalk"/>. A download is judged as a whole
    /// (everything in one folder at the top of the import folder, or the files that lie loose in it): as long as anything in it changed
    /// after <paramref name="settledBefore"/>, or a file in it is still being downloaded, none of its files are returned. A folder's own
    /// time counts too: it says when a file was put there, which an unpacked file's time does not.
    /// </summary>
    internal static List<FileInfo> FindCleanUp(string root, IReadOnlyCollection<string> endings, DateTime settledBefore)
    {
        if (endings.Count == 0)
        {
            return [];
        }
        var busy = new HashSet<string>(StringComparer.Ordinal);
        var found = new List<(string Download, FileInfo File)>();
        if (Directory.GetLastWriteTimeUtc(root) > settledBefore)
        {
            busy.Add("");
        }
        foreach (var entry in Entries(root))
        {
            var relative = RelativePath(root, entry);
            var slash = relative.IndexOf('/', StringComparison.Ordinal);
            var download = slash >= 0 ? relative[..slash] : entry is DirectoryInfo ? relative : "";
            if (entry.LastWriteTimeUtc > settledBefore || (entry is FileInfo && IsPartial(entry.Name)))
            {
                busy.Add(download);
            }
            if (entry is FileInfo file && endings.Contains(file.Extension, StringComparer.OrdinalIgnoreCase) && !BookFormats.IsBookFile(file.Name))
            {
                found.Add((download, file));
            }
        }
        return found.Where(entry => !busy.Contains(entry.Download)).Select(entry => entry.File).Take(MaxFilesPerWalk).ToList();
    }

    private static bool IsPartial(string name) => PartialEndings.Any(ending => name.EndsWith(ending, StringComparison.OrdinalIgnoreCase));

    internal static string RelativePath(string root, FileSystemInfo entry) => Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');

    /// <summary>The files and folders below an import folder: no dot files or folders, no NAS system folders, no links</summary>
    private static IEnumerable<FileSystemInfo> Entries(string root)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        var enumeration = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint };
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            List<FileSystemInfo> entries;
            try
            {
                entries = directory.EnumerateFileSystemInfos("*", enumeration).ToList();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries.OrderBy(entry => entry.Name, StringComparer.Ordinal))
            {
                if (entry.Name.StartsWith('.') || entry.Name is "@eaDir" or "#recycle" or "#snapshot" || entry.LinkTarget is not null)
                {
                    continue;
                }
                if (entry is DirectoryInfo sub)
                {
                    pending.Push(sub);
                }
                yield return entry;
            }
        }
    }

    /// <summary>The full path of a file of an import folder; refused when it would leave the folder</summary>
    internal static string FullPath(ImportFolder folder, string relative)
    {
        var path = Path.GetFullPath(Path.Join(folder.Path, relative));
        if (!PathSafety.IsUnder(path, folder.Path) || relative.Split('/').Any(component => component is "" or "." or ".."))
        {
            throw new InvalidOperationException("The path leaves the import folder");
        }
        return path;
    }

    /// <summary>The file is inside the import folder, also after following links</summary>
    internal static bool Inside(ImportFolder folder, string path)
    {
        try
        {
            return PathSafety.IsUnder(PathSafety.GetCanonicalPath(path), folder.Path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Moves a file of the import folder into its hidden <paramref name="aside"/> folder, at the same relative path (a free name when taken)</summary>
    internal static string MoveAside(ImportFolder folder, string relative, string aside)
    {
        var source = FullPath(folder, relative);
        var target = Path.Join(folder.Path, aside, relative);
        if (!PathSafety.IsUnder(Path.GetFullPath(target), Path.Join(folder.Path, aside)))
        {
            throw new IOException("The path leaves the import folder");
        }
        using var lease = FolderLease.OpenFor(folder.Path, target);
        var extension = Path.GetExtension(target);
        var stem = target[..^extension.Length];
        for (var attempt = 2; File.Exists(target) || Directory.Exists(target); attempt++)
        {
            target = $"{stem} ({attempt.ToString(System.Globalization.CultureInfo.InvariantCulture)}){extension}";
        }
        File.Move(source, target);
        FolderLease.DeleteEmpty(folder.Path, Path.GetDirectoryName(source));
        return target;
    }

    /// <summary>Times are compared at the millisecond the database keeps</summary>
    internal static DateTime Truncate(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return new DateTime(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
    }
}
