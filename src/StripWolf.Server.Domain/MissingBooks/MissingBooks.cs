using System.Globalization;

namespace StripWolf.Server.Domain;

/// <summary>A series with the numbers its books really have (docs/missing-books.md)</summary>
/// <param name="SeriesId">The series</param>
/// <param name="LibraryId">Its library</param>
/// <param name="Title">Its title</param>
/// <param name="Folder">The name of its folder</param>
/// <param name="Books">How many books it has</param>
/// <param name="Numbers">The numbers from the file names, ComicInfo or an edit; never a mere position in the series</param>
public sealed record SeriesNumbers(string SeriesId, string LibraryId, string Title, string Folder, int Books, IReadOnlyList<string> Numbers);

/// <summary>What an admin decided about the missing numbers of a series</summary>
/// <param name="Complete">Nothing of the series is missing: it is left out</param>
/// <param name="Ignored">Numbers that are not missing (never published, not wanted)</param>
public sealed record MissingChoice(bool Complete, IReadOnlyList<int> Ignored)
{
    public static readonly MissingChoice None = new(false, []);
}

/// <summary>When a series was looked up on a remote server</summary>
/// <param name="Numbers">The numbers that were missing then: a number that is new since then makes the look-up due again</param>
/// <param name="Error">Why the look-up failed, null when it worked</param>
public sealed record MissingRemoteCheck(string SeriesId, string RemoteId, DateTime CheckedDate, IReadOnlyList<int> Numbers, string? Error);

/// <summary>A book of a remote server that this server lacks</summary>
/// <param name="SeriesId">The local series it belongs to</param>
/// <param name="RemoteId">The remote server</param>
/// <param name="BookId">The book on the remote</param>
/// <param name="RemoteSeriesId">Its series on the remote</param>
/// <param name="Number">Its number, as its file name gives it</param>
/// <param name="Title">Its title on the remote, "" when unknown</param>
/// <param name="FileName">Its file name</param>
/// <param name="Size">Its size in bytes</param>
/// <param name="ImportState">How far its newest retrieval got (<see cref="RemoteImportStates"/>), null when it was never retrieved</param>
/// <param name="ImportError">Why that failed</param>
/// <param name="RemoteLibrary">The name of its library on the remote, "" when it was found before the names were kept</param>
public sealed record MissingRemoteBook(string SeriesId, string RemoteId, string BookId, string RemoteSeriesId, int Number, string Title, string FileName, long Size,
    string? ImportState = null, string? ImportError = null, string RemoteLibrary = "");

/// <summary>The gaps in the numbers of a series</summary>
/// <param name="First">Where the series is taken to begin: 1, or its first owned number when it holds only a later part</param>
/// <param name="Last">The highest owned number</param>
/// <param name="Owned">How many different whole numbers from <paramref name="First"/> on are here</param>
/// <param name="Missing">The numbers between <paramref name="First"/> and <paramref name="Last"/> no book has</param>
public sealed record NumberGaps(int First, int Last, int Owned, IReadOnlyList<int> Missing);

/// <summary>Finds the missing numbers of a series (docs/missing-books.md, "Which numbers are missing"). Pure.</summary>
public static class GapFinder
{
    /// <summary>Larger numbers are dates or codes, not places in a series</summary>
    public const int MaxNumber = 9999;

    /// <summary>A number after the last owned one belongs to the series when it is at most this far from the one before it</summary>
    public const int MaxStep = 5;

    /// <summary>
    /// The place a number takes in its series: "7", "007", "7.0" and an edition of it ("7a") are 7; null for none, for numbers between
    /// two ("7.5", "½"), for 0 and for anything above <see cref="MaxNumber"/>
    /// </summary>
    public static int? Place(string? number)
    {
        var text = (number ?? "").AsSpan().Trim();
        var digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits]))
        {
            digits++;
        }
        var rest = text[digits..];
        var whole = rest.IsEmpty || (rest.Length == 1 && char.IsAsciiLetter(rest[0])) || (rest.Length > 1 && rest[0] == '.' && rest[1..].Trim('0').IsEmpty);
        return digits > 0 && whole && int.TryParse(text[..digits], NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value is >= 1 and <= MaxNumber
            ? value : null;
    }

    /// <summary>
    /// The gaps of a series with these numbers. It is taken to begin at 1 when at least half of 1 to its highest number is here;
    /// else at its first number when at least half from there on is here (a run that starts later). Null when neither holds (a
    /// reading order or a mixed folder, whose numbers jump) and when fewer than two numbers are here.
    /// </summary>
    public static NumberGaps? Find(IEnumerable<string> numbers)
    {
        var owned = new SortedSet<int>(numbers.Select(Place).OfType<int>());
        if (owned.Count < 2)
        {
            return null;
        }
        var last = owned.Max;
        var first = owned.Count * 2 >= last ? 1 : owned.Min;
        return owned.Count * 2 >= last - first + 1
            ? new NumberGaps(first, last, owned.Count, [.. Enumerable.Range(first, last - first + 1).Where(number => !owned.Contains(number))])
            : null;
    }

    /// <summary>
    /// Of <paramref name="numbers"/>, those that go on after <paramref name="last"/> without a jump of more than <see cref="MaxStep"/>:
    /// newer books of the series, not a special numbered 100
    /// </summary>
    public static IReadOnlySet<int> Following(int last, IEnumerable<int> numbers)
    {
        var following = new HashSet<int>();
        foreach (var number in numbers.Where(number => number > last).Distinct().Order())
        {
            if (number - last > MaxStep)
            {
                break;
            }
            following.Add(number);
            last = number;
        }
        return following;
    }
}
