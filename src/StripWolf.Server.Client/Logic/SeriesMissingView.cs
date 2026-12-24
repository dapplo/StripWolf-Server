using System.Globalization;

namespace StripWolf.Server.Client.Logic;

/// <summary>What the line "Missing books" says</summary>
public enum SeriesMissingState
{
    /// <summary>No gaps, but no catalogue was asked which numbers exist</summary>
    Unchecked,

    /// <summary>The catalogue's issue list is on its way</summary>
    Checking,

    Missing,

    /// <summary>Compared with a catalogue: all are here</summary>
    Nothing,

    /// <summary>An admin marked the series complete</summary>
    Complete,
}

/// <summary>What the "Missing books" part of a series page shows (docs/missing-books.md, "On the series page")</summary>
public static class SeriesMissingView
{
    /// <summary>At most this many numbers and ranges in the line of the series' details; all of them are in the dialog</summary>
    private const int ShortParts = 6;

    /// <summary>The line among the series' details</summary>
    /// <param name="Numbers">Everything known to be missing: the gaps, what the catalogue has more and newer books on remote servers, by number</param>
    /// <param name="InCatalogue">A catalogue's issue list was compared, not only the numbers here</param>
    public sealed record Summary(SeriesMissingState State, List<string> Numbers, bool InCatalogue);

    public static Summary Summarize(SeriesMissingDto data)
    {
        var listed = data.Catalogue?.CheckedDate is not null;
        if (data.Complete)
        {
            return new(SeriesMissingState.Complete, [], listed);
        }
        var newer = (data.Numbers?.Found ?? []).Where(book => book.Number > data.Numbers!.Last).Select(book => book.Number);
        var numbers = (data.Numbers?.Missing ?? []).Concat(newer).Select(number => number.ToString(CultureInfo.InvariantCulture))
            .Concat((data.Catalogue?.Missing ?? []).Select(issue => issue.Number)).Distinct(StringComparer.Ordinal)
            .OrderBy(number => int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue).ToList();
        return new(numbers.Count > 0 ? SeriesMissingState.Missing
            : listed ? SeriesMissingState.Nothing
            : data.Catalogue is not null ? SeriesMissingState.Checking
            : SeriesMissingState.Unchecked, numbers, listed);
    }

    /// <summary>A number or range as an issue number, "#3" or "#10–17": a bare "3" reads as three missing books</summary>
    public static string Hash(string part) => "#" + part;

    /// <summary>The numbers as ranges, cut off with "…" when they are many</summary>
    public static string Short(IReadOnlyList<string> numbers)
    {
        var parts = NumberRanges.Parts(numbers);
        return string.Join(", ", parts.Take(ShortParts).Select(Hash)) + (parts.Count > ShortParts ? ", …" : "");
    }

    /// <summary>The numbers one library of a remote server can still give, without those that were retrieved already</summary>
    /// <param name="Library">The library there, "" while unknown</param>
    /// <param name="Missing">Numbers of the gaps</param>
    /// <param name="Newer">Numbers after the highest one here</param>
    public sealed record Offer(string RemoteId, string RemoteName, string Library, List<int> Missing, List<int> Newer);

    /// <summary>Whether there is anything to say: a series whose numbers do not run on and that is in no catalogue has nothing</summary>
    public static bool HasContent(SeriesMissingDto data) => data.Complete || data.Numbers is not null || data.Catalogue is not null;

    /// <summary>What each library of each remote server offers, in the servers' order; a server without a book to retrieve is left out</summary>
    public static List<Offer> Offers(SeriesMissingDto data)
    {
        if (data.Numbers is not { } numbers)
        {
            return [];
        }
        // one copy on its way is enough: the other copies of the number are not offered
        var taken = OnTheirWay(data).ToHashSet();
        return data.Remotes.SelectMany(remote => numbers.Found.Where(book => book.RemoteId == remote.Id && !taken.Contains(book.Number))
            .GroupBy(book => book.RemoteLibrary).OrderBy(library => library.Key, StringComparer.CurrentCultureIgnoreCase).Select(library =>
        {
            var offered = library.Select(book => book.Number).Distinct().Order().ToList();
            return new Offer(remote.Id, remote.Name, library.Key, [.. offered.Where(number => number <= numbers.Last)], [.. offered.Where(number => number > numbers.Last)]);
        })).ToList();
    }

    /// <summary>Numbers that were retrieved from a remote and are not in the library yet</summary>
    public static List<int> OnTheirWay(SeriesMissingDto data) =>
        (data.Numbers?.Found ?? []).Where(book => !MissingPicks.CanRetrieve(book)).Select(book => book.Number).Distinct().Order().ToList();

    /// <summary>The issues of the catalogue the series lacks and that its gaps do not name already</summary>
    public static List<string> OnlyInCatalogue(SeriesMissingDto data)
    {
        var gaps = (data.Numbers?.Missing ?? []).Select(number => number.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
        return (data.Catalogue?.Missing ?? []).Select(issue => issue.Number).Where(number => !gaps.Contains(number)).ToList();
    }

    /// <summary>Whether something is on its way that changes what is shown: worth asking the server again soon</summary>
    public static bool IsChanging(SeriesMissingDto data) =>
        data.Catalogue is { CheckedDate: null } || data.Numbers is { } numbers
            && (numbers.Checking || numbers.Found.Any(book => book.ImportState is RemoteImportStates.Queued or RemoteImportStates.Downloading));
}
