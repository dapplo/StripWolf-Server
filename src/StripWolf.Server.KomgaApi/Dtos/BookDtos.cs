namespace StripWolf.Server.KomgaApi.Dtos;

/// <summary>Komga's <c>BookDto</c> (field order as Komga)</summary>
public sealed record BookDto
{
    public string Id { get; init; } = "";
    public string SeriesId { get; init; } = "";
    public string SeriesTitle { get; init; } = "";
    public string LibraryId { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>The file path; Komga sends only the file name to non-admins</summary>
    public string Url { get; init; } = "";
    /// <summary>1-based position of the book in its series (natural order of the file names)</summary>
    public int Number { get; init; }
    public DateTime Created { get; init; }
    public DateTime LastModified { get; init; }
    public DateTime FileLastModified { get; init; }
    public long SizeBytes { get; init; }
    public string Size { get; init; } = "";
    public MediaDto Media { get; init; } = new();
    public BookMetadataDto Metadata { get; init; } = new();
    /// <summary>The caller's progress; null when unread (Komga emits <c>"readProgress": null</c>)</summary>
    public ReadProgressDto? ReadProgress { get; init; }
    public bool Deleted { get; init; }
    public string FileHash { get; init; } = "";
    public bool Oneshot { get; init; }
}

/// <summary>Komga's <c>MediaDto</c>, including the computed <c>mediaProfile</c></summary>
public sealed record MediaDto
{
    /// <summary>UNKNOWN, ERROR, READY, UNSUPPORTED or OUTDATED</summary>
    public string Status { get; init; } = "UNKNOWN";
    public string MediaType { get; init; } = "";
    public int PagesCount { get; init; }
    public string Comment { get; init; } = "";
    public bool EpubDivinaCompatible { get; init; }
    public bool EpubIsKepub { get; init; }
    /// <summary>DIVINA, PDF, EPUB or "" (derived from <see cref="MediaType"/>, see <see cref="MediaProfiles"/>)</summary>
    public string MediaProfile { get; init; } = "";

}

/// <summary>Komga's <c>BookMetadataDto</c></summary>
public sealed record BookMetadataDto
{
    public string Title { get; init; } = "";
    public bool TitleLock { get; init; }
    public string Summary { get; init; } = "";
    public bool SummaryLock { get; init; }
    public string Number { get; init; } = "";
    public bool NumberLock { get; init; }
    public float NumberSort { get; init; }
    public bool NumberSortLock { get; init; }
    public DateOnly? ReleaseDate { get; init; }
    public bool ReleaseDateLock { get; init; }
    public IReadOnlyList<AuthorDto> Authors { get; init; } = [];
    public bool AuthorsLock { get; init; }
    public IReadOnlyList<NotableEntityDto> NotableEntities { get; init; } = [];
    public bool NotableEntitiesLock { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public bool TagsLock { get; init; }
    public string Isbn { get; init; } = "";
    public bool IsbnLock { get; init; }
    public IReadOnlyList<WebLinkDto> Links { get; init; } = [];
    public bool LinksLock { get; init; }
    public DateTime Created { get; init; }
    public DateTime LastModified { get; init; }

}

/// <summary>Komga's <c>ReadProgressDto</c>; <see cref="Page"/> is 1-based</summary>
public sealed record ReadProgressDto
{
    public int Page { get; init; }
    public bool Completed { get; init; }
    public DateTime ReadDate { get; init; }
    public DateTime Created { get; init; }
    public DateTime LastModified { get; init; }
    public string DeviceId { get; init; } = "";
    public string DeviceName { get; init; } = "";
}

/// <summary>
/// Body of <c>PATCH /api/v1/books/{id}/read-progress</c>. Valid when <see cref="Page"/> is set or <see cref="Completed"/> is true
/// (Komga: "page must be specified if completed is false or null"), see <see cref="IsValid"/>.
/// </summary>
public sealed record ReadProgressUpdateDto(int? Page, bool? Completed)
{
    public bool IsValid() => (Page is { } p && p > 0) || (Page is null && Completed == true);
}

/// <summary>
/// One page of a book (<c>GET /api/v1/books/{id}/pages</c>). <see cref="Number"/> is 1-based.
/// Width, height and size are null when unknown, as in Komga.
/// </summary>
public sealed record PageDto
{
    public int Number { get; init; }
    public string FileName { get; init; } = "";
    public string MediaType { get; init; } = "";
    public int? Width { get; init; }
    public int? Height { get; init; }
    public long? SizeBytes { get; init; }
    public string Size { get; init; } = "";
}

/// <summary>Komga's media profiles, derived from a media type</summary>
public static class MediaProfiles
{
    public const string Divina = "DIVINA";
    public const string Pdf = "PDF";
    public const string Epub = "EPUB";

    /// <summary>Media types of comic archives (Komga's types plus the ones this server's analyzer may report)</summary>
    public static readonly IReadOnlyList<string> DivinaMediaTypes =
    [
        "application/zip",
        "application/x-rar-compressed",
        "application/x-rar-compressed; version=4",
        "application/x-rar-compressed; version=5",
        "application/vnd.comicbook+zip",
        "application/vnd.comicbook-rar",
        "application/x-cbz",
        "application/x-cbr",
        "application/x-cb7",
        "application/x-cbt",
        "application/x-7z-compressed",
        "application/x-tar",
        // a standalone ACBF document (StripWolf: its embedded images are the pages)
        "application/x-acbf+xml",
    ];

    public static readonly IReadOnlyList<string> PdfMediaTypes = ["application/pdf"];

    public static readonly IReadOnlyList<string> EpubMediaTypes = ["application/epub+zip"];

    /// <summary>The profile of a media type, "" when unknown (as Komga)</summary>
    public static string FromMediaType(string? mediaType)
    {
        if (string.IsNullOrEmpty(mediaType))
        {
            return "";
        }
        if (Contains(DivinaMediaTypes, mediaType)) return Divina;
        if (Contains(PdfMediaTypes, mediaType)) return Pdf;
        if (Contains(EpubMediaTypes, mediaType)) return Epub;
        return "";
    }

    /// <summary>The media types of a profile (for the <c>mediaProfile</c> search condition)</summary>
    public static IReadOnlyList<string> MediaTypesOf(string profile) => profile switch
    {
        Divina => DivinaMediaTypes,
        Pdf => PdfMediaTypes,
        Epub => EpubMediaTypes,
        _ => [],
    };

    private static bool Contains(IReadOnlyList<string> list, string value)
    {
        foreach (var item in list)
        {
            if (string.Equals(item, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
