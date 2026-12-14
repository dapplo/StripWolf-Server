namespace StripWolf.Server.Application.Scanning;

/// <summary>What a path is, as far as the server's user can tell (<see cref="FolderBrowser.Probe"/>)</summary>
public enum FolderState
{
    /// <summary>A folder the server can list</summary>
    Readable,

    /// <summary>A folder the server is not allowed to list (no read or no search permission, e.g. a Synology ACL)</summary>
    NoPermission,

    /// <summary>Nothing there</summary>
    Missing,

    /// <summary>Something that is not a folder (a file)</summary>
    NotAFolder,

    /// <summary>
    /// Unknown: a folder on the way may not be opened by the server, so it cannot tell whether the path exists (it is a permission
    /// problem either way)
    /// </summary>
    Unreachable,
}

/// <summary>One entry of a <see cref="FolderListing"/></summary>
/// <param name="Name">The file or folder name</param>
/// <param name="Path">Its path: the listed folder's path (as asked for, not canonical) and the name</param>
/// <param name="IsFolder">A folder (else a file)</param>
/// <param name="Readable">The server may list the folder (or open the file); false shows a permission problem</param>
public sealed record FolderEntry(string Name, string Path, bool IsFolder, bool Readable);

/// <summary>A folder's sub-folders (and files when asked for)</summary>
/// <param name="Path">The listed folder (as asked for, normalized); null for the top level</param>
/// <param name="Parent">The folder above, "" when the top level is above, null at the top level (Komga's <c>parent</c>)</param>
/// <param name="Folders">The sub-folders by name (case-insensitive)</param>
/// <param name="Files">The files by name when asked for, else empty</param>
/// <param name="Truncated">More entries than <see cref="FolderBrowser.MaxEntries"/>: the rest is left out</param>
public sealed record FolderListing(string? Path, string? Parent, IReadOnlyList<FolderEntry> Folders, IReadOnlyList<FolderEntry> Files, bool Truncated);

/// <summary>
/// The folder browser of the library editor (admins only, like Komga's <c>POST /api/v1/filesystem</c>): lists the server's folders
/// so a library root or write folder can be picked instead of typed. The top level is the file-system root, or the allowed
/// library roots when <c>StripWolf:LibraryRoots</c> is set; nothing outside them can be listed then (links are resolved before that
/// check, and a link that leads outside is left out). The data folder is never listed nor shown. Hidden entries (dot names, and
/// Synology's <c>@eaDir</c>) are left out like the scanner does. Folders the server may not read are shown as not readable, so a
/// permission problem is visible instead of a folder that seems missing.
/// </summary>
public sealed class FolderBrowser(StripWolfOptions options, ServerPaths paths)
{
    /// <summary>At most this many entries (folders and files together) per listing</summary>
    public const int MaxEntries = 2000;

    private readonly IReadOnlyList<(string Configured, string Canonical)> _allowed = options.LibraryRoots
        .Where(root => !string.IsNullOrWhiteSpace(root))
        .Select(root => (root.TrimEnd('/', '\\') is { Length: > 0 } trimmed ? trimmed : root, PathSafety.GetCanonicalPath(root)))
        .ToList();

    /// <summary>The 400 message of a folder that exists but may not be read</summary>
    public const string NoPermissionMessage = "The folder exists, but the server is not allowed to read it (check its permissions for the user the server runs as)";

    /// <summary>The 400 message of a path the server cannot look at because a folder on the way may not be opened</summary>
    public const string UnreachableMessage = "The server is not allowed to open a folder on this path (check the permissions for the user the server runs as)";

    /// <summary>What the path is for the server's user: tells a missing folder from one the server may not read</summary>
    public static FolderState Probe(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (UnauthorizedAccessException)
        {
            return FolderState.Unreachable;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or NotSupportedException)
        {
            return FolderState.Missing;
        }
        if (!attributes.HasFlag(FileAttributes.Directory))
        {
            return FolderState.NotAFolder;
        }
        return CanList(path) ? FolderState.Readable : FolderState.NoPermission;
    }

    /// <summary>Lists <paramref name="path"/>; null or empty: the top level. A path to a file lists its folder (as Komga)</summary>
    /// <exception cref="ServiceException">400: not absolute, outside the allowed roots, the data folder, missing or not readable</exception>
    public FolderListing List(string? path, bool showFiles)
    {
        if (string.IsNullOrEmpty(path))
        {
            return TopLevel();
        }
        if (path.Length > 4096 || path.Contains('\0') || !Path.IsPathFullyQualified(path))
        {
            throw ServiceException.BadRequest("Path must be absolute");
        }
        var normalized = Path.GetFullPath(path);
        string canonical;
        try
        {
            canonical = PathSafety.GetCanonicalPath(normalized);
        }
        catch (UnauthorizedAccessException)
        {
            throw ServiceException.BadRequest(UnreachableMessage);
        }
        catch (IOException)
        {
            throw ServiceException.BadRequest("Path could not be resolved");
        }
        if (!IsAllowed(canonical))
        {
            throw ServiceException.BadRequest("Path is outside the allowed library roots");
        }
        switch (Probe(canonical))
        {
            case FolderState.NotAFolder:
                // a file: its folder, as Komga does
                return List(Path.GetDirectoryName(normalized), showFiles);
            case FolderState.Missing:
                throw ServiceException.BadRequest("Path does not exist");
            case FolderState.NoPermission:
                throw ServiceException.BadRequest(NoPermissionMessage);
            case FolderState.Unreachable:
                throw ServiceException.BadRequest(UnreachableMessage);
        }

        var folders = new List<FolderEntry>();
        var files = new List<FolderEntry>();
        var truncated = false;
        var enumeration = new EnumerationOptions
        {
            AttributesToSkip = 0,
            IgnoreInaccessible = true,
            MatchType = MatchType.Simple,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false,
        };
        try
        {
            foreach (var item in new DirectoryInfo(canonical).EnumerateFileSystemInfos("*", enumeration))
            {
                if (IsHidden(item))
                {
                    continue;
                }
                var isFolder = item is DirectoryInfo;
                var linkTarget = item.LinkTarget is null ? null : ResolveLink(item.FullName);
                if (item.LinkTarget is not null)
                {
                    if (linkTarget is null || !IsAllowed(linkTarget))
                    {
                        // a broken link, a loop, or one that leads outside (or into the data folder)
                        continue;
                    }
                    isFolder = Directory.Exists(linkTarget);
                }
                else if (isFolder && !IsAllowed(item.FullName))
                {
                    // the data folder itself
                    continue;
                }
                if (!isFolder && !showFiles)
                {
                    continue;
                }
                if (folders.Count + files.Count >= MaxEntries)
                {
                    truncated = true;
                    break;
                }
                var entryPath = Path.Join(normalized, item.Name);
                if (isFolder)
                {
                    folders.Add(new FolderEntry(item.Name, entryPath, true, CanList(linkTarget ?? item.FullName)));
                }
                else
                {
                    files.Add(new FolderEntry(item.Name, entryPath, false, CanRead(linkTarget ?? item.FullName)));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw ServiceException.BadRequest("The folder could not be read");
        }
        folders.Sort(ByName);
        files.Sort(ByName);
        return new FolderListing(normalized, ParentOf(normalized, canonical), folders, files, truncated);
    }

    /// <summary>The file-system roots, or the allowed library roots when they are set</summary>
    private FolderListing TopLevel()
    {
        List<FolderEntry> folders;
        if (_allowed.Count > 0)
        {
            folders = _allowed
                .Where(root => IsAllowed(root.Canonical))
                .Select(root => new FolderEntry(root.Configured, root.Configured, true, CanList(root.Canonical)))
                .ToList();
        }
        else
        {
            folders = DriveInfo.GetDrives()
                .Select(drive => drive.RootDirectory.FullName)
                .Distinct(StringComparer.Ordinal)
                .Where(root => OperatingSystem.IsWindows() || root == "/")
                .Select(root => new FolderEntry(root, root, true, CanList(root)))
                .ToList();
            if (folders.Count == 0)
            {
                var root = Path.GetPathRoot(Environment.CurrentDirectory) ?? "/";
                folders.Add(new FolderEntry(root, root, true, CanList(root)));
            }
        }
        folders.Sort(ByName);
        return new FolderListing(null, null, folders, [], false);
    }

    /// <summary>The folder above; "" when that is the top level (an allowed root, or the file-system root)</summary>
    private string ParentOf(string normalized, string canonical)
    {
        if (_allowed.Any(root => root.Canonical == canonical))
        {
            return "";
        }
        var parent = Path.GetDirectoryName(normalized);
        if (parent is null)
        {
            return "";
        }
        try
        {
            return IsAllowed(PathSafety.GetCanonicalPath(parent)) ? parent : "";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>Inside an allowed root (when set), and neither the data folder nor inside it</summary>
    private bool IsAllowed(string canonical) =>
        !PathSafety.IsUnder(canonical, paths.DataPath)
        && (_allowed.Count == 0 || _allowed.Any(root => PathSafety.IsUnder(canonical, root.Canonical)));

    private static string? ResolveLink(string path)
    {
        try
        {
            return PathSafety.GetCanonicalPath(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsHidden(FileSystemInfo item) =>
        item.Name.StartsWith('.')
        || item.Name.Equals("@eaDir", StringComparison.Ordinal)
        || (OperatingSystem.IsWindows() && item.Attributes.HasFlag(FileAttributes.Hidden));

    /// <summary>The server may list the folder: opening it is enough to see a missing read permission</summary>
    private static bool CanList(string folder)
    {
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            entries.MoveNext();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool CanRead(string file)
    {
        try
        {
            using var handle = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int ByName(FolderEntry a, FolderEntry b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
}
