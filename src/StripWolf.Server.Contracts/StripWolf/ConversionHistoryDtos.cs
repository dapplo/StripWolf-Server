namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>Why a book was converted (<see cref="ConversionHistoryDto.Reason"/>)</summary>
public static class ConversionReasons
{
    /// <summary>After a scan (or at startup, resuming): a library conversion (<c>convertToCbz</c>) or ahead of time (StripWolf:ConvertOnScan)</summary>
    public const string Scan = "SCAN";

    /// <summary>Someone read the book in the browser reader (a PDF or a solid archive was opened)</summary>
    public const string Reader = "READER";

    /// <summary>Asked for explicitly: a CBZ download (<c>?format=cbz</c>), <c>POST books/{id}/conversion</c>, or "convert now" / "retry"</summary>
    public const string Requested = "REQUESTED";
}

/// <summary>Where a CBZ went (<see cref="ConversionHistoryDto.Destination"/>)</summary>
public static class ConversionDestinations
{
    /// <summary>Stored as a book of the conversion target library (next to the original in a writable library, or in the target)</summary>
    public const string Library = "LIBRARY";

    /// <summary>The conversion cache, kept until the book changes (converted ahead of time, within the pinned share)</summary>
    public const string CachePinned = "CACHE_PINNED";

    /// <summary>The conversion cache, least recently used first out when it is full</summary>
    public const string Cache = "CACHE";

    /// <summary>Nowhere: the conversion failed (<see cref="ConversionHistoryDto.Error"/>)</summary>
    public const string None = "NONE";
}

/// <summary>A finished conversion to CBZ (<c>GET conversions/history</c>; the newest 2,000 are kept)</summary>
/// <param name="Id">Increasing; the cursor of the next page (<c>before</c>)</param>
/// <param name="EndedAt">When it finished</param>
/// <param name="BookId">The source book (it may be gone by now)</param>
/// <param name="BookName">Its name when it was converted</param>
/// <param name="LibraryId">Its library</param>
/// <param name="Source">One of <see cref="ConversionSources"/></param>
/// <param name="Reason">One of <see cref="ConversionReasons"/></param>
/// <param name="Destination">One of <see cref="ConversionDestinations"/></param>
/// <param name="TargetLibraryId">For <see cref="ConversionDestinations.Library"/>: the library the CBZ is a book of</param>
/// <param name="TargetBookId">For <see cref="ConversionDestinations.Library"/>: the CBZ's book</param>
/// <param name="TargetFile">For <see cref="ConversionDestinations.Library"/>: the CBZ's path relative to its library's folder</param>
/// <param name="Pages">Pages of the book</param>
/// <param name="Bytes">Size of the CBZ (0 when it failed)</param>
/// <param name="Seconds">How long the conversion took</param>
/// <param name="Error">Why it failed, null when it worked</param>
public sealed record ConversionHistoryDto(
    long Id,
    DateTime EndedAt,
    string BookId,
    string BookName,
    string LibraryId,
    string Source,
    string Reason,
    string Destination,
    string? TargetLibraryId,
    string? TargetBookId,
    string? TargetFile,
    int Pages,
    long Bytes,
    double Seconds,
    string? Error)
{
    /// <summary>The source library's name now ("" when it is gone)</summary>
    public string LibraryName { get; init; } = "";

    /// <summary>The target library's name now (null without a target, "" when it is gone)</summary>
    public string? TargetLibraryName { get; init; }
}

/// <summary>A page of <see cref="ConversionHistoryDto"/>, newest first</summary>
/// <param name="Content">The entries</param>
/// <param name="NextBefore">Pass as <c>before</c> for the next (older) page; null when there is none</param>
public sealed record ConversionHistoryPageDto(IReadOnlyList<ConversionHistoryDto> Content, long? NextBefore);
