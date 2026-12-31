namespace StripWolf.Server.Domain;

/// <summary>Series status values (<c>SeriesMetadata.Status</c>)</summary>
public enum SeriesStatus
{
    Ended,
    Ongoing,
    Abandoned,
    Hiatus,
}

/// <summary>Reading directions (<c>SeriesMetadata.ReadingDirection</c>)</summary>
public enum ReadingDirection
{
    LeftToRight,
    RightToLeft,
    Vertical,
    Webtoon,
}

/// <summary>The Komga wire names of <see cref="SeriesStatus"/> and <see cref="ReadingDirection"/></summary>
public static class EnumNames
{
    public static string Of(SeriesStatus value) => value switch
    {
        SeriesStatus.Ended => "ENDED",
        SeriesStatus.Abandoned => "ABANDONED",
        SeriesStatus.Hiatus => "HIATUS",
        _ => "ONGOING",
    };

    public static string Of(ReadingDirection value) => value switch
    {
        ReadingDirection.RightToLeft => "RIGHT_TO_LEFT",
        ReadingDirection.Vertical => "VERTICAL",
        ReadingDirection.Webtoon => "WEBTOON",
        _ => "LEFT_TO_RIGHT",
    };

    public static string Of(ScanInterval value) => value switch
    {
        ScanInterval.Disabled => "DISABLED",
        ScanInterval.Hourly => "HOURLY",
        ScanInterval.Every12H => "EVERY_12H",
        ScanInterval.Daily => "DAILY",
        ScanInterval.Weekly => "WEEKLY",
        _ => "EVERY_6H",
    };

    public static ScanInterval ParseScanInterval(string? value) => value switch
    {
        "DISABLED" => ScanInterval.Disabled,
        "HOURLY" => ScanInterval.Hourly,
        "EVERY_12H" => ScanInterval.Every12H,
        "DAILY" => ScanInterval.Daily,
        "WEEKLY" => ScanInterval.Weekly,
        _ => ScanInterval.Every6H,
    };

    public static string Of(SeriesCover value) => value switch
    {
        SeriesCover.FirstUnreadOrFirst => "FIRST_UNREAD_OR_FIRST",
        SeriesCover.FirstUnreadOrLast => "FIRST_UNREAD_OR_LAST",
        SeriesCover.Last => "LAST",
        _ => "FIRST",
    };

    public static string Of(FolderKind value) => value switch
    {
        FolderKind.Author => "AUTHOR",
        FolderKind.Series => "SERIES",
        _ => "GROUP",
    };

    public static FolderKind ParseFolderKind(string? value) => value switch
    {
        "AUTHOR" => FolderKind.Author,
        "SERIES" => FolderKind.Series,
        _ => FolderKind.Group,
    };

    public static string Of(FolderTarget value) => value switch
    {
        FolderTarget.Series => "SERIES",
        FolderTarget.AuthorSeries => "AUTHOR_SERIES",
        _ => "NONE",
    };

    public static FolderTarget ParseFolderTarget(string? value) => value switch
    {
        "SERIES" => FolderTarget.Series,
        "AUTHOR_SERIES" => FolderTarget.AuthorSeries,
        _ => FolderTarget.None,
    };

    public static SeriesCover ParseSeriesCover(string? value) => value switch
    {
        "FIRST_UNREAD_OR_FIRST" => SeriesCover.FirstUnreadOrFirst,
        "FIRST_UNREAD_OR_LAST" => SeriesCover.FirstUnreadOrLast,
        "LAST" => SeriesCover.Last,
        _ => SeriesCover.First,
    };
}

/// <summary>An author in a metadata patch</summary>
public sealed record AuthorUpdate(string? Name, string? Role);

/// <summary>A notable entity in a metadata patch (accepted, not stored)</summary>
public sealed record NotableEntityUpdate(string? Kind, string? Name);

/// <summary>A web link in a metadata patch</summary>
public sealed record WebLinkUpdate(string? Label, string? Url);

/// <summary>An alternate title in a metadata patch</summary>
public sealed record AlternateTitleUpdate(string? Label, string? Title);

/// <summary>
/// Body of <c>PATCH /api/v1/series/{id}/metadata</c>. Plain nullable fields: null or absent keeps the value.
/// <see cref="Optional{T}"/> fields (as Komga's <c>isSet</c> ones): absent keeps, explicit null clears.
/// </summary>
public sealed record SeriesMetadataUpdate
{
    public SeriesStatus? Status { get; init; }
    public bool? StatusLock { get; init; }
    public string? Title { get; init; }
    public bool? TitleLock { get; init; }
    public string? TitleSort { get; init; }
    public bool? TitleSortLock { get; init; }
    public string? Summary { get; init; }
    public bool? SummaryLock { get; init; }
    public string? Publisher { get; init; }
    public bool? PublisherLock { get; init; }
    public Optional<ReadingDirection?> ReadingDirection { get; init; }

    public bool? ReadingDirectionLock { get; init; }
    public Optional<int?> AgeRating { get; init; }

    public bool? AgeRatingLock { get; init; }
    public string? Language { get; init; }
    public bool? LanguageLock { get; init; }
    public Optional<IReadOnlyList<string>?> Genres { get; init; }

    public bool? GenresLock { get; init; }
    public Optional<IReadOnlyList<string>?> Tags { get; init; }

    public bool? TagsLock { get; init; }
    public Optional<int?> TotalBookCount { get; init; }

    public bool? TotalBookCountLock { get; init; }
    public Optional<IReadOnlyList<string>?> SharingLabels { get; init; }

    public bool? SharingLabelsLock { get; init; }
    public Optional<IReadOnlyList<WebLinkUpdate>?> Links { get; init; }

    public bool? LinksLock { get; init; }
    public Optional<IReadOnlyList<AlternateTitleUpdate>?> AlternateTitles { get; init; }

    public bool? AlternateTitlesLock { get; init; }
}

/// <summary>
/// Body of <c>PATCH /api/v1/books/{id}/metadata</c>; same conventions as <see cref="SeriesMetadataUpdate"/>.
/// An explicit null <see cref="Summary"/>/<see cref="Isbn"/> becomes "", null lists become empty (as Komga).
/// </summary>
public sealed record BookMetadataUpdate
{
    public string? Title { get; init; }
    public bool? TitleLock { get; init; }
    public Optional<string?> Summary { get; init; }

    public bool? SummaryLock { get; init; }
    public string? Number { get; init; }
    public bool? NumberLock { get; init; }
    public float? NumberSort { get; init; }
    public bool? NumberSortLock { get; init; }
    public Optional<DateOnly?> ReleaseDate { get; init; }

    public bool? ReleaseDateLock { get; init; }
    public Optional<IReadOnlyList<AuthorUpdate>?> Authors { get; init; }

    public bool? AuthorsLock { get; init; }
    public Optional<IReadOnlyList<NotableEntityUpdate>?> NotableEntities { get; init; }

    public bool? NotableEntitiesLock { get; init; }
    public Optional<IReadOnlyList<string>?> Tags { get; init; }

    public bool? TagsLock { get; init; }
    public Optional<string?> Isbn { get; init; }

    public bool? IsbnLock { get; init; }
    public Optional<IReadOnlyList<WebLinkUpdate>?> Links { get; init; }

    public bool? LinksLock { get; init; }

    /// <summary>StripWolf addition (StripWolf API only): the book's own publisher; null or "" clears it, so the series' publisher applies</summary>
    public Optional<string?> Publisher { get; init; }

    public bool? PublisherLock { get; init; }
    /// <summary>
    /// StripWolf addition: where a changed <see cref="Isbn"/> came from, <see cref="IsbnSources.User"/> (null: the default) or
    /// <see cref="IsbnSources.Matched"/> (picked from a catalogue search, docs/isbn-lookup.md "Fetch details")
    /// </summary>
    public string? IsbnSource { get; init; }
    /// <summary>
    /// StripWolf addition (StripWolf API only): the book's own reading direction; null clears it, so the series' direction applies
    /// </summary>
    public Optional<ReadingDirection?> ReadingDirection { get; init; }

    public bool? ReadingDirectionLock { get; init; }
}
