namespace StripWolf.Server.Domain;

/// <summary>Komga's <c>ReadList</c>; <see cref="Filtered"/> is true when books the caller cannot see were left out</summary>
public sealed record ReadList
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Summary { get; init; } = "";
    public bool Ordered { get; init; }
    public IReadOnlyList<string> BookIds { get; init; } = [];
    public DateTime CreatedDate { get; init; }
    public DateTime LastModifiedDate { get; init; }
    public bool Filtered { get; init; }
}

/// <summary>Body of <c>POST /api/v1/readlists</c></summary>
public sealed record ReadListCreation
{
    public string Name { get; init; } = "";
    public string Summary { get; init; } = "";
    public bool Ordered { get; init; } = true;
    public IReadOnlyList<string> BookIds { get; init; } = [];
}

/// <summary>Body of <c>PATCH /api/v1/readlists/{id}</c>: null fields are kept</summary>
public sealed record ReadListUpdate(string? Name, string? Summary, IReadOnlyList<string>? BookIds, bool? Ordered);

/// <summary>Komga's <c>Collection</c>; <see cref="Filtered"/> is true when series the caller cannot see were left out</summary>
public sealed record Collection
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public bool Ordered { get; init; }
    public IReadOnlyList<string> SeriesIds { get; init; } = [];
    public DateTime CreatedDate { get; init; }
    public DateTime LastModifiedDate { get; init; }
    public bool Filtered { get; init; }
}

/// <summary>Body of <c>POST /api/v1/collections</c></summary>
public sealed record CollectionCreation
{
    public string Name { get; init; } = "";
    public bool Ordered { get; init; }
    public IReadOnlyList<string> SeriesIds { get; init; } = [];
}

/// <summary>Body of <c>PATCH /api/v1/collections/{id}</c>: null fields are kept</summary>
public sealed record CollectionUpdate(string? Name, bool? Ordered, IReadOnlyList<string>? SeriesIds);

/// <summary>A book thumbnail (<c>GET /api/v1/books/{id}/thumbnails</c>); type is GENERATED, SIDECAR or USER_UPLOADED</summary>
public sealed record BookThumbnail(string Id, string BookId, string Type, bool Selected, string MediaType, long FileSize, int Width, int Height);

/// <summary>A series thumbnail</summary>
public sealed record SeriesThumbnail(string Id, string SeriesId, string Type, bool Selected, string MediaType, long FileSize, int Width, int Height);

/// <summary>A read list thumbnail</summary>
public sealed record ReadListThumbnail(string Id, string ReadListId, string Type, bool Selected, string MediaType, long FileSize, int Width, int Height);

/// <summary>A collection thumbnail</summary>
public sealed record CollectionThumbnail(string Id, string CollectionId, string Type, bool Selected, string MediaType, long FileSize, int Width, int Height);
