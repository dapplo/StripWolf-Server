namespace StripWolf.Server.Client.Logic;

/// <summary>What the "Missing books" part of a series page shows (docs/missing-books.md, "On the series page")</summary>
public static class SeriesMissingView
{
    /// <summary>The numbers one remote server can still give, without those that were retrieved already</summary>
    /// <param name="Missing">Numbers of the gaps</param>
    /// <param name="Newer">Numbers after the highest one here</param>
    public sealed record Offer(string RemoteName, List<int> Missing, List<int> Newer);

    /// <summary>Whether there is anything to say: a series whose numbers do not run on and that is in no catalogue has nothing</summary>
    public static bool HasContent(SeriesMissingDto data) => data.Complete || data.Numbers is not null || data.Catalogue is not null;

    /// <summary>What each remote server offers, in the servers' order; a server without a book to retrieve is left out</summary>
    public static List<Offer> Offers(SeriesMissingDto data)
    {
        if (data.Numbers is not { } numbers)
        {
            return [];
        }
        // one copy on its way is enough: the other copies of the number are not offered
        var taken = OnTheirWay(data).ToHashSet();
        return data.Remotes.Select(remote =>
        {
            var offered = numbers.Found.Where(book => book.RemoteId == remote.Id && !taken.Contains(book.Number)).Select(book => book.Number).Distinct().Order().ToList();
            return new Offer(remote.Name, [.. offered.Where(number => number <= numbers.Last)], [.. offered.Where(number => number > numbers.Last)]);
        }).Where(offer => offer.Missing.Count + offer.Newer.Count > 0).ToList();
    }

    /// <summary>Numbers that were retrieved from a remote and are not in the library yet</summary>
    public static List<int> OnTheirWay(SeriesMissingDto data) =>
        (data.Numbers?.Found ?? []).Where(book => !MissingPicks.CanRetrieve(book)).Select(book => book.Number).Distinct().Order().ToList();

    /// <summary>The issues of the catalogue the series lacks and that its gaps do not name already</summary>
    public static List<string> OnlyInCatalogue(SeriesMissingDto data)
    {
        var gaps = (data.Numbers?.Missing ?? []).Select(number => number.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
        return (data.Catalogue?.Missing ?? []).Select(issue => issue.Number).Where(number => !gaps.Contains(number)).ToList();
    }

    /// <summary>Whether something is on its way that changes what is shown: worth asking the server again soon</summary>
    public static bool IsChanging(SeriesMissingDto data) =>
        data.Catalogue is { CheckedDate: null } || data.Numbers is { } numbers
            && (numbers.Checking || numbers.Found.Any(book => book.ImportState is RemoteImportStates.Queued or RemoteImportStates.Downloading));
}
