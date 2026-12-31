namespace StripWolf.Server.Client.Logic;

/// <summary>A folder as the "Folders" page of a library lists it</summary>
/// <param name="Path">Relative to the library folder, '/' separated</param>
/// <param name="Name">Its own name</param>
/// <param name="Depth">How many listed folders are above it</param>
/// <param name="Folders">How many folders with books are below it</param>
/// <param name="Books">The books in it and below it</param>
/// <param name="HasChildren">Other folders of the list are inside it</param>
/// <param name="Open">Those are shown</param>
/// <param name="Within">The folder above it that is one series with everything in it, so what this one is marked as does not count</param>
public sealed record FolderRow(string Path, string Name, int Depth, int Folders, int Books, bool HasChildren, bool Open, string? Within);

/// <summary>
/// The folders of a library that hold other folders, with what they are marked as (docs/folder-structure.md): which rows the page
/// shows, and the description that is previewed and saved
/// </summary>
public sealed class FolderTree(FolderOverviewDto overview)
{
    public const string Group = "GROUP";
    public const string Author = "AUTHOR";
    public const string Series = "SERIES";

    /// <summary>What a folder can stand for, in the order they are offered</summary>
    public static readonly string[] Kinds = [Group, Author, Series];

    private readonly Dictionary<string, string> _marks = new(overview.Rules.Marks, StringComparer.Ordinal);
    private readonly HashSet<string> _open = new(StringComparer.Ordinal);
    private readonly HashSet<string> _known = overview.Folders.Select(folder => folder.Path).ToHashSet(StringComparer.Ordinal);
    private readonly HashSet<string> _parents = overview.Folders.Select(folder => Parent(folder.Path)).ToHashSet(StringComparer.Ordinal);

    /// <summary>What an unmarked folder at the top stands for</summary>
    public string TopFolders { get; set; } = overview.Rules.TopFolders;

    public bool IsEmpty => overview.Folders.Count == 0;

    public int MarkCount => _marks.Count;

    /// <summary>Marks of folders that are gone, or no longer hold other folders</summary>
    public IReadOnlyList<string> Unused => _marks.Keys.Where(path => !_known.Contains(path)).Order(StringComparer.Ordinal).ToList();

    /// <summary>The description differs from the one the server has</summary>
    public bool Changed => TopFolders != overview.Rules.TopFolders || _marks.Count != overview.Rules.Marks.Count
        || _marks.Any(mark => overview.Rules.Marks.GetValueOrDefault(mark.Key) != mark.Value);

    public FolderRulesDto Rules => new(TopFolders, new Dictionary<string, string>(_marks, StringComparer.Ordinal));

    /// <summary>What the folder is marked as; null when it is not</summary>
    public string? MarkOf(string path) => _marks.GetValueOrDefault(path);

    /// <summary>What the folder stands for while it is not marked</summary>
    public string DefaultOf(string path) => path.Contains('/') ? Group : TopFolders;

    /// <summary>Marks a folder; null (or empty) takes the mark away</summary>
    public void Mark(string path, string? kind)
    {
        if (string.IsNullOrEmpty(kind))
        {
            _marks.Remove(path);
        }
        else
        {
            _marks[path] = kind;
        }
    }

    public void RemoveUnused()
    {
        foreach (var path in Unused)
        {
            _marks.Remove(path);
        }
    }

    public void Toggle(string path)
    {
        if (!_open.Remove(path))
        {
            _open.Add(path);
        }
    }

    /// <summary>
    /// The rows to show: the top folders and what is inside the opened ones. With a text to find or only the marked ones, the folders
    /// that match with those above them.
    /// </summary>
    public IReadOnlyList<FolderRow> Rows(string? find, bool markedOnly)
    {
        find = find?.Trim();
        var searching = markedOnly || !string.IsNullOrEmpty(find);
        HashSet<string>? shown = null;
        if (searching)
        {
            shown = new(StringComparer.Ordinal);
            foreach (var folder in overview.Folders)
            {
                if ((markedOnly && !_marks.ContainsKey(folder.Path)) || (!string.IsNullOrEmpty(find) && !Name(folder.Path).Contains(find, StringComparison.CurrentCultureIgnoreCase)))
                {
                    continue;
                }
                for (var path = folder.Path; path.Length > 0 && shown.Add(path); path = Parent(path))
                {
                }
            }
        }
        var rows = new List<FolderRow>();
        foreach (var folder in overview.Folders)
        {
            if (shown is not null ? shown.Contains(folder.Path) : Above(folder.Path).All(_open.Contains))
            {
                var open = shown is not null ? overview.Folders.Any(inside => Parent(inside.Path) == folder.Path && shown.Contains(inside.Path)) : _open.Contains(folder.Path);
                rows.Add(new FolderRow(folder.Path, Name(folder.Path), folder.Path.Count(c => c == '/'), folder.Folders, folder.Books, _parents.Contains(folder.Path), open,
                    Above(folder.Path).LastOrDefault(path => (MarkOf(path) ?? DefaultOf(path)) == Series)));
            }
        }
        return rows;
    }

    /// <summary>The folder above, "" for one at the top</summary>
    public static string Parent(string path) => path.LastIndexOf('/') is >= 0 and var slash ? path[..slash] : "";

    public static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    /// <summary>The folders above, the nearest first</summary>
    private static IEnumerable<string> Above(string path)
    {
        for (var above = Parent(path); above.Length > 0; above = Parent(above))
        {
            yield return above;
        }
    }
}
