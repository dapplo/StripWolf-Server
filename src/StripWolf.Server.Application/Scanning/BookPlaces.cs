namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// Which series the book files of a library belong to (docs/loose-books.md): the series of the folder they lie in (a one-shot in the
/// library's root or one-shots folder), unless an admin put the file in another series (<c>loose_book_join</c>, book path to series
/// url). Such a join counts while the folder of its series is there, or cannot be read right now; otherwise the file is back where it lies.
/// </summary>
internal sealed class BookPlaces
{
    private readonly Library _library;
    private readonly LibraryFolders _folders;
    private readonly IReadOnlyDictionary<string, string> _joins;
    private readonly IReadOnlyList<string> _unreadable;
    private readonly ILookup<string, string> _bySeries;
    private readonly Dictionary<string, bool> _usable = new(StringComparer.Ordinal);

    /// <param name="unreadable">The folders the walk could not read</param>
    public BookPlaces(Library library, LibraryFolders folders, IReadOnlyDictionary<string, string> joins, IReadOnlyList<string>? unreadable = null)
    {
        _library = library;
        _folders = folders;
        _joins = joins;
        _unreadable = unreadable ?? [];
        _bySeries = joins.ToLookup(join => folders.CurrentSeries(join.Value), join => join.Key, StringComparer.Ordinal);
    }

    /// <summary>The joins, book path to series url</summary>
    public IReadOnlyDictionary<string, string> Joins => _joins;

    /// <summary>The series url an admin put this file in, null when it has no join or that series' folder is gone</summary>
    public string? JoinedTo(string bookUrl) => _joins.TryGetValue(bookUrl, out var folder) && _folders.CurrentSeries(folder) is var series && Usable(series) ? series : null;

    /// <summary>The file lies in the folder of <paramref name="seriesUrl"/> but an admin put it in another series</summary>
    public bool IsElsewhere(string bookUrl, string seriesUrl) => JoinedTo(bookUrl) is { } series && series != seriesUrl;

    /// <summary>The files an admin put in a series, wherever they lie</summary>
    public IEnumerable<string> JoinedBooks(string seriesUrl) => _bySeries[seriesUrl];

    /// <summary>The series url of the folder a file lies in; null for a one-shot (its series is the file itself)</summary>
    public string? FolderSeries(string bookUrl)
    {
        var folder = Path.GetDirectoryName(bookUrl) ?? _folders.Root;
        return _folders.IsTop(folder) || _folders.SeriesUrl(folder) is var series && IsOneshotsFolder(series) ? null : series;
    }

    /// <summary>The series url a file belongs to; null for a one-shot</summary>
    public string? SeriesOf(string bookUrl) => JoinedTo(bookUrl) ?? FolderSeries(bookUrl);

    private bool IsOneshotsFolder(string folder) =>
        !string.IsNullOrEmpty(_library.OneshotsDirectory) && string.Equals(Path.GetFileName(folder), _library.OneshotsDirectory, StringComparison.OrdinalIgnoreCase);

    private bool Usable(string seriesUrl)
    {
        if (!_usable.TryGetValue(seriesUrl, out var usable))
        {
            usable = !IsOneshotsFolder(seriesUrl) && (_folders.HasSeriesFolder(seriesUrl) || IsUnreadable(seriesUrl));
            _usable[seriesUrl] = usable;
        }
        return usable;
    }

    /// <summary>The folder of a series, or its half in the write folder, lies in a folder that cannot be read right now</summary>
    public bool IsUnreadable(string seriesUrl) =>
        (_folders.Write is not null && !_folders.WriteAvailable) || _unreadable.Any(folder => PathSafety.IsUnder(seriesUrl, folder)
            || (_folders.Twin(seriesUrl) is { } twin && PathSafety.IsUnder(twin, folder)));
}
