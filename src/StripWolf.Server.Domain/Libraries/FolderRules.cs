namespace StripWolf.Server.Domain;

/// <summary>What a folder of a library stands for (docs/folder-structure.md)</summary>
public enum FolderKind
{
    /// <summary>It only holds other folders together; every folder with books in it is a series of its own (Komga's rule)</summary>
    Group,

    /// <summary>It is named after a person, who wrote the series below it</summary>
    Author,

    /// <summary>It is one series, with the books of all its sub-folders</summary>
    Series,
}

/// <summary>
/// The folder structure of a library as an admin described it: what the levels of a folder stand for, by how deep it lies, and the
/// folders marked otherwise. Folders are paths relative to the library folder, '/' separated. It only says how the files are read;
/// nothing on the disk changes.
/// </summary>
/// <param name="levels">
/// For the folders with books that lie this many levels deep: what each level stands for from the top, up to the one that is the
/// series (<c>3: Author, Series</c> is an author's series with its books in sub-folders). A depth without an entry has groups around
/// its series.
/// </param>
/// <param name="folders">The marked folders, which win over their level; the folders inside one are groups unless they are marked too</param>
public sealed class FolderRules(IReadOnlyDictionary<int, IReadOnlyList<FolderKind>> levels, IReadOnlyDictionary<string, FolderKind> folders)
{
    /// <summary>The most folders a library may mark</summary>
    public const int MaxFolders = 5000;

    /// <summary>The deepest folders whose levels can be described; deeper ones have groups around their series</summary>
    public const int MaxDepth = 8;

    private const int MaxPathLength = 1000;

    private readonly int _deepest = levels.Count == 0 ? 0 : levels.Keys.Max();

    /// <summary>Komga's rule: every folder with books is a series</summary>
    public static FolderRules Default { get; } = ForTop(FolderKind.Group, new Dictionary<string, FolderKind>(StringComparer.Ordinal));

    /// <summary>What the levels stand for, by the depth of the folder with the books</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<FolderKind>> Levels { get; } = levels;

    /// <summary>The marked folders</summary>
    public IReadOnlyDictionary<string, FolderKind> Folders { get; } = folders;

    /// <summary>Some folder may hold a series with its sub-folders</summary>
    public bool Merges { get; } = levels.Any(depth => depth.Value.Count < depth.Key) || folders.Values.Contains(FolderKind.Series);

    /// <summary>One choice for the folders at the top, at every depth (the form older versions stored)</summary>
    public static FolderRules ForTop(FolderKind top, IReadOnlyDictionary<string, FolderKind> folders) => new(
        top == FolderKind.Group ? new Dictionary<int, IReadOnlyList<FolderKind>>() : Enumerable.Range(2, MaxDepth - 1).ToDictionary(depth => depth, IReadOnlyList<FolderKind> (depth) =>
            top == FolderKind.Series ? [FolderKind.Series] : [top, .. Enumerable.Repeat(FolderKind.Group, depth - 2), FolderKind.Series]), folders);

    /// <summary>What a folder stands for on the way to books that lie <paramref name="depth"/> levels deep: its mark, a group inside a marked folder, else its level</summary>
    public FolderKind KindOf(string folder, int depth) =>
        Folders.TryGetValue(folder, out var kind) ? kind
            : Levels.TryGetValue(depth, out var levels) && !IsInMarked(folder) && DepthOf(folder) is var level && level <= levels.Count ? levels[level - 1] : FolderKind.Group;

    /// <summary>A folder above it is marked: it is arranged in another way, so the levels say nothing about what is inside</summary>
    private bool IsInMarked(string folder)
    {
        if (Folders.Count > 0)
        {
            for (var above = Parent(folder); above.Length > 0; above = Parent(above))
            {
                if (Folders.ContainsKey(above))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>The folder of the series that the books in <paramref name="folder"/> belong to: the outermost one that is a series, else the folder itself</summary>
    public string SeriesFolder(string folder) => SeriesFolder(folder, DepthOf(folder));

    private string SeriesFolder(string folder, int depth)
    {
        if (Merges)
        {
            foreach (var part in FromTop(folder))
            {
                if (KindOf(part, depth) == FolderKind.Series)
                {
                    return part;
                }
            }
        }
        return folder;
    }

    /// <summary>The folder can be a series with the books of its sub-folders</summary>
    public bool HoldsSubFolders(string folder)
    {
        if (!Merges || folder.Length == 0)
        {
            return false;
        }
        var level = DepthOf(folder);
        for (var depth = level + 1; depth <= Math.Max(level + 1, _deepest); depth++)
        {
            if (KindOf(folder, depth) == FolderKind.Series && SeriesFolder(folder, depth) == folder)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The folder a known series has now: its own while it can be one, else the one that took it in</summary>
    public string CurrentSeries(string seriesFolder) => HoldsSubFolders(seriesFolder) ? seriesFolder : SeriesFolder(seriesFolder);

    /// <summary>
    /// The nearest author folder above a series, null without one. How deep the books lie decides what the folders stand for, so the folders
    /// they are in are needed; those that belong to another series are passed over.
    /// </summary>
    public string? AuthorFolder(string seriesFolder, IEnumerable<string> bookFolders)
    {
        if (seriesFolder.Length == 0)
        {
            return null;
        }
        var depths = bookFolders.Distinct(StringComparer.Ordinal).Where(folder => folder.Length > 0 && SeriesFolder(folder) == seriesFolder).Select(DepthOf).Distinct().Order().ToList();
        return (depths.Count == 0 ? [DepthOf(seriesFolder)] : depths).Select(depth => NearestAuthor(Parent(seriesFolder), depth)).FirstOrDefault(folder => folder is not null);
    }

    /// <summary>The person the author folder of a series is named after (<see cref="AuthorFolder"/>)</summary>
    public string? AuthorOf(string seriesFolder, IEnumerable<string> bookFolders) => AuthorFolder(seriesFolder, bookFolders) is { } folder ? PersonName(Name(folder)) : null;

    /// <summary>The person the nearest author folder of a book without a series is named after; it lies in <paramref name="folder"/></summary>
    public string? AuthorOfBookIn(string folder) => NearestAuthor(folder, DepthOf(folder)) is { } author ? PersonName(Name(author)) : null;

    private string? NearestAuthor(string folder, int depth)
    {
        for (var part = folder; part.Length > 0; part = Parent(part))
        {
            if (KindOf(part, depth) == FolderKind.Author)
            {
                return part;
            }
        }
        return null;
    }

    /// <summary>How many levels deep a folder lies: 1 at the top, 0 for the library folder itself</summary>
    public static int DepthOf(string folder) => folder.Length == 0 ? 0 : folder.Count(c => c == '/') + 1;

    /// <summary>The folder a folder lies in, "" at the top</summary>
    public static string Parent(string folder) => folder.LastIndexOf('/') is var slash and > 0 ? folder[..slash] : "";

    /// <summary>The last part of a folder path</summary>
    public static string Name(string folder) => folder[(folder.LastIndexOf('/') + 1)..];

    /// <summary>A folder name as a person's name: "Arleston, Christophe" is "Christophe Arleston"</summary>
    public static string PersonName(string folderName)
    {
        var name = StripWolf.Formats.Catalogues.CreatorNames.Clean(folderName.Replace('_', ' '));
        var parts = name.Split(',', StringSplitOptions.TrimEntries);
        return parts is [{ Length: > 0 } last, { Length: > 0 } first] ? first + " " + last : name;
    }

    /// <summary>Why this description cannot be stored, null when it can</summary>
    public static string? Problem(IReadOnlyDictionary<int, IReadOnlyList<FolderKind>> levels, IReadOnlyCollection<string> folders)
    {
        if (levels.Any(depth => depth.Key is < 2 or > MaxDepth || depth.Value.Count == 0 || depth.Value.Count > depth.Key
            || depth.Value[^1] != FolderKind.Series || depth.Value.Take(depth.Value.Count - 1).Contains(FolderKind.Series)))
        {
            return $"The levels of a depth from 2 to {MaxDepth} are at most as many as the depth, and end with the one that is the SERIES";
        }
        if (folders.Count > MaxFolders)
        {
            return $"At most {MaxFolders} folders can be marked";
        }
        return folders.Any(folder => string.IsNullOrEmpty(folder) || folder.Length > MaxPathLength || folder.Split('/').Any(part => part is "" or "." or ".."))
            ? "A folder must be a path inside the library, like \"Author/Series\""
            : null;
    }

    private static IEnumerable<string> FromTop(string folder)
    {
        for (var slash = folder.IndexOf('/'); slash > 0; slash = folder.IndexOf('/', slash + 1))
        {
            yield return folder[..slash];
        }
        if (folder.Length > 0)
        {
            yield return folder;
        }
    }
}
