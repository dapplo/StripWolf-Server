namespace StripWolf.Server.Client.Logic;

/// <summary>Which books of a series the Missing books page ticks (docs/missing-books.md); a number is only ever ticked once</summary>
public static class MissingPicks
{
    /// <summary>The first copy of its number: the one that is ticked by itself</summary>
    public static bool IsBest(MissingSeriesDto series, MissingFoundDto book) => series.Found.First(other => other.Number == book.Number) == book;

    /// <summary>Whether the book can be downloaded: not on its way or here already</summary>
    public static bool CanRetrieve(MissingFoundDto book) => book.ImportState is null or RemoteImportStates.Failed;

    /// <summary>The best copy of every missing number, for all series at once; newer books are left to the person</summary>
    public static IEnumerable<MissingFoundDto> Missing(MissingSeriesDto series) => All(series).Where(book => book.Number <= series.Last);

    /// <summary>"Select all" of one series: the best copy of every number that is listed, the newer ones too</summary>
    public static IEnumerable<MissingFoundDto> All(MissingSeriesDto series) => series.Found.Where(book => IsBest(series, book) && CanRetrieve(book));
}
