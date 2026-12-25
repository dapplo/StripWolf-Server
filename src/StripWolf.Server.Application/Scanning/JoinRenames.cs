namespace StripWolf.Server.Application.Scanning;

/// <summary>A join whose file or series folder was renamed or moved: its paths before and after</summary>
public sealed record JoinRename(string BookUrl, string NewBookUrl, string NewSeriesUrl);

/// <summary>
/// Joins follow renames (docs/loose-books.md): a join names a book file and a series folder by their paths, so when one of them is
/// renamed or moved on the disk, its new path is found among the files of the walk, by size and modification time as the scan finds
/// moved books.
/// </summary>
public static class JoinRenames
{
    /// <param name="joins">Book path to series url</param>
    /// <param name="stored">The books of the library as the database knows them, deleted ones included</param>
    /// <param name="walked">The files of the walk, each with the series url of the folder it lies in (null for a one-shot)</param>
    /// <param name="seriesOf">The series url of the folder a stored book lies in (null for a one-shot)</param>
    /// <param name="fileGone">The file is not there any more (false when its folder cannot be read)</param>
    /// <param name="seriesGone">The series folder is not there any more (false when it cannot be read)</param>
    public static List<JoinRename> Find(IReadOnlyDictionary<string, string> joins, IReadOnlyList<BookFileRow> stored,
        IEnumerable<(WalkedBook Book, string? Series)> walked, Func<string, string?> seriesOf, Func<string, bool> fileGone, Func<string, bool> seriesGone)
    {
        var goneBooks = joins.Keys.Where(fileGone).ToHashSet(StringComparer.Ordinal);
        var goneSeries = joins.Values.Distinct(StringComparer.Ordinal).Where(seriesGone).ToHashSet(StringComparer.Ordinal);
        if (goneBooks.Count == 0 && goneSeries.Count == 0)
        {
            return [];
        }
        var live = stored.Where(book => !book.Deleted).Select(book => book.Url).ToHashSet(StringComparer.Ordinal);
        // only files the library does not know yet can be a renamed one
        var added = walked.Where(file => !live.Contains(file.Book.Path)).ToLookup(file => Stamp(file.Book.Size, file.Book.LastWriteUtc));
        var books = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var book in stored.Where(book => goneBooks.Contains(book.Url)))
        {
            var found = added[Stamp(book.FileSize, book.FileLastModified)].Where(file => !joins.ContainsKey(file.Book.Path)).Select(file => file.Book.Path).ToList();
            var same = found.Where(path => Path.GetFileName(path) == Path.GetFileName(book.Url)).ToList();
            if ((same.Count > 0 ? same : found) is [var path])
            {
                books[book.Url] = path;
            }
        }
        var series = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var old in stored.Where(book => seriesOf(book.Url) is { } url && goneSeries.Contains(url)).GroupBy(book => seriesOf(book.Url)!, StringComparer.Ordinal))
        {
            // the books it had until now; all it ever had when an earlier scan of changes saw the folder go already
            var before = old.Any(book => !book.Deleted) ? old.Where(book => !book.Deleted).ToList() : old.ToList();
            var places = before.SelectMany(book => added[Stamp(book.FileSize, book.FileLastModified)]
                    .Where(file => file.Series is not null && Path.GetFileName(file.Book.Path) == Path.GetFileName(book.Url)).Select(file => file.Series!)
                    .Distinct(StringComparer.Ordinal))
                .GroupBy(url => url, StringComparer.Ordinal).OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal).ToList();
            // most of its books are in one folder now: that is the series
            if (places.Count > 0 && places[0].Count() * 2 >= before.Count)
            {
                series[old.Key] = places[0].Key;
            }
        }
        return joins.Where(join => books.ContainsKey(join.Key) || series.ContainsKey(join.Value))
            .Select(join => new JoinRename(join.Key, books.GetValueOrDefault(join.Key, join.Key), series.GetValueOrDefault(join.Value, join.Value))).ToList();
    }

    /// <summary>Size and modification time; the database keeps the time to the millisecond</summary>
    private static (long Size, long Time) Stamp(long size, DateTime modified) => (size, modified.Ticks / TimeSpan.TicksPerMillisecond);
}
