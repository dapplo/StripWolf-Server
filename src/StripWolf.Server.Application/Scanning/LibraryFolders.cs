
namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// The two folders of a library for the scanner: its root and its write folder (<see cref="Library.WritePath"/>), both canonical.
/// The write folder is an extension of the root: a folder there with the same relative path as a folder of the root is the same
/// series. Its series urls are therefore the root's paths (a series only in the write folder has a url whose folder does not exist
/// under the root), while its books keep their real paths.
/// </summary>
public sealed class LibraryFolders
{
    private LibraryFolders(string root, string? write, bool writeAvailable, FolderRules rules)
    {
        Rules = rules;
        Root = root;
        Write = write;
        WriteAvailable = writeAvailable;
    }

    /// <summary>What the folders stand for</summary>
    public FolderRules Rules { get; }

    /// <summary>The canonical root</summary>
    public string Root { get; }

    /// <summary>The write folder (canonical when it can be resolved), null when the library has none</summary>
    public string? Write { get; }

    /// <summary>
    /// The write folder exists and can be walked. When it is missing (an unmounted share) the scanner records it as an unreadable
    /// folder, so its books are kept as they are, never deleted.
    /// </summary>
    public bool WriteAvailable { get; }

    /// <summary>The folders of a library</summary>
    public static LibraryFolders Of(Library library)
    {
        var root = PathSafety.GetCanonicalPath(library.Root);
        if (string.IsNullOrEmpty(library.WritePath))
        {
            return new LibraryFolders(root, null, false, library.FolderRules);
        }
        string write;
        try
        {
            write = PathSafety.GetCanonicalPath(library.WritePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            write = Path.TrimEndingDirectorySeparator(library.WritePath);
        }
        // a write folder that overlaps the root would be walked twice (the library endpoints refuse it)
        if (PathSafety.IsUnder(write, root) || PathSafety.IsUnder(root, write))
        {
            return new LibraryFolders(root, null, false, library.FolderRules);
        }
        return new LibraryFolders(root, write, Directory.Exists(write), library.FolderRules);
    }

    /// <summary>True when <paramref name="path"/> lies in the write folder</summary>
    public bool InWrite(string path) => Write is not null && PathSafety.IsUnder(path, Write);

    /// <summary>
    /// The series url of a folder: a folder of the write folder maps to the same relative path under the root, and a sub-folder of a
    /// folder that is one series (<see cref="FolderKind.Series"/>) to that folder
    /// </summary>
    public string SeriesUrl(string folder)
    {
        if (Rules.Merges && Relative(folder) is { Length: > 0 } relative)
        {
            return Path.Join(Root, Rules.SeriesFolder(relative).Replace('/', Path.DirectorySeparatorChar));
        }
        return InWrite(folder) ? Join(Root, Path.GetRelativePath(Write!, folder)) : folder;
    }

    /// <summary>The books in the sub-folders of this series belong to it</summary>
    public bool HoldsSubFolders(string seriesUrl) => Rules.Merges && Relative(seriesUrl) is { Length: > 0 } relative && Rules.HoldsSubFolders(relative);

    /// <summary>
    /// The url a known series has by now: its own, or that of the folder that took it in. Not the same as <see cref="SeriesUrl"/> of its
    /// folder, which is about books directly in it: those can lie at another depth than the books of the series.
    /// </summary>
    public string CurrentSeries(string seriesUrl) => HoldsSubFolders(seriesUrl) ? seriesUrl : SeriesUrl(seriesUrl);

    /// <summary>A folder relative to the root or the write folder it lies in, '/' separated; "" for these two, null outside both</summary>
    public string? Relative(string folder)
    {
        var top = InWrite(folder) ? Write! : PathSafety.IsUnder(folder, Root) ? Root : null;
        if (top is null)
        {
            return null;
        }
        return Path.GetRelativePath(top, folder) is var relative and not "." ? relative.Replace(Path.DirectorySeparatorChar, '/') : "";
    }

    /// <summary>
    /// The other half of a series folder: for a folder under the root the same relative path in the write folder, and the other way
    /// round; null when the library has no write folder or the path is outside both
    /// </summary>
    public string? Twin(string folder)
    {
        if (Write is null)
        {
            return null;
        }
        if (InWrite(folder))
        {
            return Join(Root, Path.GetRelativePath(Write, folder));
        }
        return PathSafety.IsUnder(folder, Root) ? Join(Write, Path.GetRelativePath(Root, folder)) : null;
    }

    /// <summary>The folder of a series is there: under the root or in the write folder</summary>
    public bool HasSeriesFolder(string seriesUrl) => Directory.Exists(seriesUrl) || (Twin(seriesUrl) is { } twin && Directory.Exists(twin));

    /// <summary>True for the root and the write folder themselves (books there are one-shots)</summary>
    public bool IsTop(string folder) => Same(folder, Root) || (Write is not null && Same(folder, Write));

    private static bool Same(string a, string b) => string.Equals(a.TrimEnd(Path.DirectorySeparatorChar), b.TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal);

    private static string Join(string top, string relative) => relative == "." ? top.TrimEnd(Path.DirectorySeparatorChar) : Path.Join(top, relative);

    /// <summary>
    /// One walk of the root and the write folder: the write folder's series get their root urls and join the root's series of the same
    /// path (their books in one list), its one-shots stay one-shots. The sub-folders of a folder that is one series join it. The write folder's artwork is not collected (local artwork lives
    /// next to the originals).
    /// </summary>
    public LibraryScan Merge(LibraryScan root, LibraryScan? write)
    {
        if (write is null && !Rules.Merges)
        {
            return root;
        }
        var series = new List<WalkedSeries>(root.Series.Count);
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var part in root.Series.Concat((write?.Series ?? []).Select(part => part with { Artwork = [] })))
        {
            var url = SeriesUrl(part.Path);
            if (index.TryGetValue(url, out var at))
            {
                series[at] = series[at] with { Books = [.. series[at].Books, .. part.Books], Artwork = [.. series[at].Artwork ?? [], .. part.Artwork ?? []] };
            }
            else
            {
                index[url] = series.Count;
                series.Add(part with { Path = url, Name = Path.GetFileName(url) });
            }
        }
        return new LibraryScan
        {
            Root = root.Root,
            Series = series,
            OneShots = [.. root.OneShots, .. write?.OneShots ?? []],
            RootArtwork = root.RootArtwork,
            Errors = [.. root.Errors, .. write?.Errors ?? []],
        };
    }
}
