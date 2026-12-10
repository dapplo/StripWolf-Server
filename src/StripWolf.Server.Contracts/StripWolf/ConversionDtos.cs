namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>Kinds of conversion jobs (<see cref="ConversionJobDto.Kind"/>)</summary>
public static class ConversionKinds
{
    /// <summary>A reader or client asked for the CBZ (converted cache, least recently used go first)</summary>
    public const string OnDemand = "ON_DEMAND";

    /// <summary>Converted ahead of time after a scan (StripWolf:ConvertOnScan) into the converted cache, pinned within its budget</summary>
    public const string AheadOfTime = "AHEAD_OF_TIME";

    /// <summary>A library conversion (<c>convertToCbz</c>): the CBZ is stored as a book of the conversion target</summary>
    public const string Library = "LIBRARY";
}

/// <summary>A waiting or running conversion</summary>
/// <param name="BookId">The source book (PDF or EPUB)</param>
/// <param name="Name">The book's name, or "" when it is gone</param>
/// <param name="LibraryId">The book's library</param>
/// <param name="Kind">One of <see cref="ConversionKinds"/></param>
/// <param name="Running">True for the job the worker is on</param>
/// <param name="PagesDone">Pages written so far</param>
/// <param name="PagesTotal">Pages of the book (0 until the job starts)</param>
public sealed record ConversionJobDto(string BookId, string Name, string LibraryId, string Kind, bool Running, int PagesDone, int PagesTotal);

/// <summary>A conversion that failed (kept in memory, the latest 200)</summary>
/// <param name="Reason">Why, in words</param>
/// <param name="Time">When it failed</param>
public sealed record ConversionFailureDto(string BookId, string Name, string LibraryId, string Kind, string Reason, DateTime Time);

/// <summary>
/// <c>GET /api/stripwolf/v1/conversions</c> (admins): the conversion worker at a glance.
/// </summary>
/// <param name="ConvertOnScan">The server option StripWolf:ConvertOnScan</param>
/// <param name="Waiting">Jobs waiting (not counting the running one)</param>
/// <param name="Current">The running job, or null</param>
/// <param name="Next">The next waiting jobs in order (at most 10)</param>
/// <param name="Failures">Recent failures, newest first</param>
/// <param name="NotPreConverted">Comic PDFs and EPUBs that were not converted ahead of time because the converted cache's share for
/// them is full (they are converted when first read)</param>
/// <param name="CacheBytes">Bytes in the converted cache</param>
/// <param name="CacheMaxBytes">Its limit (StripWolf:ConvertedCacheMaxBytes)</param>
/// <param name="PinnedBytes">Bytes of CBZs converted ahead of time</param>
/// <param name="PinnedMaxBytes">The share of the cache they may use</param>
public sealed record ConversionOverviewDto(
    bool ConvertOnScan,
    int Waiting,
    ConversionJobDto? Current,
    IReadOnlyList<ConversionJobDto> Next,
    IReadOnlyList<ConversionFailureDto> Failures,
    int NotPreConverted,
    long CacheBytes,
    long CacheMaxBytes,
    long PinnedBytes,
    long PinnedMaxBytes);
