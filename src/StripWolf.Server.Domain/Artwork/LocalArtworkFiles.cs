using StripWolf.Formats.Sorting;

namespace StripWolf.Server.Domain.Artwork;

/// <summary>An image file next to books that may be local artwork (found by <c>LibraryWalker</c>; never opened by it).</summary>
/// <param name="Path">The path as reached from the library root (inside the root).</param>
/// <param name="FileName">The file name.</param>
/// <param name="Size">Size in bytes (of the link target for a symbolic link).</param>
/// <param name="LastWriteUtc">Last modification time, UTC.</param>
public sealed record ScannedArtwork(string Path, string FileName, long Size, DateTime LastWriteUtc);

/// <summary>
/// Komga's local artwork rules (<c>LocalArtworkProvider</c>), by file name only:
/// <list type="bullet">
/// <item>candidates have the extension <c>png</c>, <c>jpeg</c>, <c>jpg</c>, <c>tbn</c>, <c>webp</c> or <c>gif</c> (any case);</item>
/// <item>a series' artwork is a candidate in its folder named <c>cover</c>, <c>default</c>, <c>folder</c>, <c>poster</c> or
/// <c>series</c> (any case); one-shots have no series artwork;</item>
/// <item>a book's artwork is a candidate in the book's folder whose name without extension is the book's name without extension,
/// optionally followed by <c>-</c> and digits (<c>Saga 01.jpg</c>, <c>saga 01-2.png</c> for <c>Saga 01.cbz</c>), ignoring case.</item>
/// </list>
/// Matches are returned in natural order of their names (without extension, then with); the first one is the one that may become the selected cover.
/// </summary>
public static class LocalArtworkFiles
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpeg", ".jpg", ".tbn", ".webp", ".gif" };

    private static readonly HashSet<string> SeriesNames = new(StringComparer.OrdinalIgnoreCase) { "cover", "default", "folder", "poster", "series" };

    /// <summary>A file the walker keeps as a possible artwork (extension only).</summary>
    public static bool IsCandidate(string fileName) => Extensions.Contains(System.IO.Path.GetExtension(fileName));

    /// <summary>A series artwork name (<c>cover.jpg</c> and so on).</summary>
    public static bool IsSeriesArtwork(string fileName) =>
        IsCandidate(fileName) && SeriesNames.Contains(System.IO.Path.GetFileNameWithoutExtension(fileName));

    /// <summary>An artwork name of the book file <paramref name="bookFileName"/>.</summary>
    public static bool IsBookArtwork(string bookFileName, string fileName)
    {
        if (!IsCandidate(fileName))
        {
            return false;
        }
        var baseName = System.IO.Path.GetFileNameWithoutExtension(bookFileName);
        var name = System.IO.Path.GetFileNameWithoutExtension(fileName);
        if (baseName.Length == 0 || !name.StartsWith(baseName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var rest = name.AsSpan(baseName.Length);
        if (rest.IsEmpty)
        {
            return true;
        }
        if (rest.Length < 2 || rest[0] != '-')
        {
            return false;
        }
        foreach (var c in rest[1..])
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The series artwork among a folder's candidates, in natural order.</summary>
    public static IReadOnlyList<ScannedArtwork> ForSeries(IEnumerable<ScannedArtwork> candidates) =>
        Sorted(candidates.Where(file => IsSeriesArtwork(file.FileName)));

    /// <summary>The artwork of one book among its folder's candidates, in natural order.</summary>
    public static IReadOnlyList<ScannedArtwork> ForBook(string bookFileName, IEnumerable<ScannedArtwork> candidates) =>
        Sorted(candidates.Where(file => IsBookArtwork(bookFileName, file.FileName)));

    /// <summary>
    /// Indexes a folder's candidates by the book name they can belong to (their name, and their name without a trailing
    /// <c>-digits</c>), ignoring case, so <see cref="ForBook(string, ILookup{string, ScannedArtwork}, IReadOnlySet{string})"/> costs one lookup per book
    /// instead of a pass over the folder.
    /// </summary>
    public static ILookup<string, ScannedArtwork> IndexForBooks(IEnumerable<ScannedArtwork> candidates)
    {
        var keyed = new List<(string Key, ScannedArtwork File)>();
        foreach (var file in candidates)
        {
            if (!IsCandidate(file.FileName))
            {
                continue;
            }
            var name = System.IO.Path.GetFileNameWithoutExtension(file.FileName);
            keyed.Add((name, file));
            var dash = name.LastIndexOf('-');
            if (dash > 0 && dash < name.Length - 1 && name.AsSpan(dash + 1).IndexOfAnyExceptInRange('0', '9') < 0)
            {
                keyed.Add((name[..dash], file));
            }
        }
        return keyed.ToLookup(item => item.Key, item => item.File, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The artwork of one book from <see cref="IndexForBooks"/>, in natural order. A file belongs to one book only, as in Komga: when
    /// <paramref name="folderBookNames"/> (the names without extension of every book in the folder, any case) has a book named exactly
    /// like the file (<c>Saga 1-2.jpg</c> and a book <c>Saga 1-2.cbz</c>), the file is that book's, not <c>Saga 1.cbz</c>'s.
    /// </summary>
    public static IReadOnlyList<ScannedArtwork> ForBook(string bookFileName, ILookup<string, ScannedArtwork> index, IReadOnlySet<string>? folderBookNames = null)
    {
        var baseName = System.IO.Path.GetFileNameWithoutExtension(bookFileName);
        return Sorted(index[baseName].Where(file =>
        {
            if (!IsBookArtwork(bookFileName, file.FileName))
            {
                return false;
            }
            var name = System.IO.Path.GetFileNameWithoutExtension(file.FileName);
            return folderBookNames is null || name.Equals(baseName, StringComparison.OrdinalIgnoreCase) || !folderBookNames.Contains(name);
        }).Distinct());
    }

    /// <summary>The names without extension of a folder's books, for <see cref="ForBook(string, ILookup{string, ScannedArtwork}, IReadOnlySet{string})"/></summary>
    public static IReadOnlySet<string> BookNames(IEnumerable<string> bookFileNames) =>
        bookFileNames.Select(System.IO.Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase)!;

    private static List<ScannedArtwork> Sorted(IEnumerable<ScannedArtwork> files)
    {
        var list = files.ToList();
        // by name without extension first, so "Saga 1.jpg" comes before "Saga 1-2.jpg" ('-' sorts before '.')
        list.Sort((x, y) =>
        {
            var byName = NaturalComparer.Instance.Compare(System.IO.Path.GetFileNameWithoutExtension(x.FileName), System.IO.Path.GetFileNameWithoutExtension(y.FileName));
            return byName != 0 ? byName : NaturalComparer.Instance.Compare(x.FileName, y.FileName);
        });
        return list;
    }
}
