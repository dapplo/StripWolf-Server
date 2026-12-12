namespace StripWolf.Server.Contracts.Komga;

/// <summary>Komga's <c>SeriesDto</c> (field order as Komga)</summary>
public sealed record SeriesDto
{
    public string Id { get; init; } = "";
    public string LibraryId { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>The folder path; Komga sends "" to non-admins</summary>
    public string Url { get; init; } = "";
    public DateTime Created { get; init; }
    public DateTime LastModified { get; init; }
    public DateTime FileLastModified { get; init; }
    public int BooksCount { get; init; }
    public int BooksReadCount { get; init; }
    public int BooksUnreadCount { get; init; }
    public int BooksInProgressCount { get; init; }
    public SeriesMetadataDto Metadata { get; init; } = new();
    public BookMetadataAggregationDto BooksMetadata { get; init; } = new();
    public bool Deleted { get; init; }
    public bool Oneshot { get; init; }
    /// <summary>
    /// StripWolf addition (after Komga's fields): the id of the thumbnail <c>GET .../thumbnail</c> serves the caller now (the series'
    /// own poster, else the cover of the book the library's seriesCover picks, which may depend on the caller's read progress), null
    /// when there is none. As <c>?v=</c> of the cover URL it makes the cover cacheable for a year.
    /// </summary>
    public string? ThumbnailId { get; init; }
}

/// <summary>Komga's <c>SeriesMetadataDto</c></summary>
public sealed record SeriesMetadataDto
{
    /// <summary>ENDED, ONGOING, ABANDONED or HIATUS</summary>
    public string Status { get; init; } = "ONGOING";
    public bool StatusLock { get; init; }
    public string Title { get; init; } = "";
    public bool TitleLock { get; init; }
    public string TitleSort { get; init; } = "";
    public bool TitleSortLock { get; init; }
    public string Summary { get; init; } = "";
    public bool SummaryLock { get; init; }
    /// <summary>LEFT_TO_RIGHT, RIGHT_TO_LEFT, VERTICAL, WEBTOON or "" when unknown (Komga sends "", never null)</summary>
    public string ReadingDirection { get; init; } = "";
    public bool ReadingDirectionLock { get; init; }
    public string Publisher { get; init; } = "";
    public bool PublisherLock { get; init; }
    public int? AgeRating { get; init; }
    public bool AgeRatingLock { get; init; }
    public string Language { get; init; } = "";
    public bool LanguageLock { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public bool GenresLock { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public bool TagsLock { get; init; }
    public int? TotalBookCount { get; init; }
    public bool TotalBookCountLock { get; init; }
    public IReadOnlyList<string> SharingLabels { get; init; } = [];
    public bool SharingLabelsLock { get; init; }
    public IReadOnlyList<WebLinkDto> Links { get; init; } = [];
    public bool LinksLock { get; init; }
    public IReadOnlyList<AlternateTitleDto> AlternateTitles { get; init; } = [];
    public bool AlternateTitlesLock { get; init; }
    public DateTime Created { get; init; }
    public DateTime LastModified { get; init; }
}

/// <summary>Komga's <c>BookMetadataAggregationDto</c>: the metadata of a series' books, aggregated</summary>
public sealed record BookMetadataAggregationDto
{
    public IReadOnlyList<AuthorDto> Authors { get; init; } = [];
    public IReadOnlyList<NotableEntityDto> NotableEntities { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public DateOnly? ReleaseDate { get; init; }
    public string Summary { get; init; } = "";
    public string SummaryNumber { get; init; } = "";
    public DateTime Created { get; init; }
    public DateTime LastModified { get; init; }
}
