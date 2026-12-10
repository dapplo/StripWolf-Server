using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StripWolf.Server.Tests.Server;

// Copies of the StripWolf client's Komga models (StripWolf.Core/Models/Komga), made strict: every property the client declares
// non-nullable is required and must not be null, so a missing or null field fails the test instead of silently defaulting.

public sealed class ClientLibrary
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public string Root { get; set; } = "";
    [JsonRequired] public bool ImportComicInfoBook { get; set; }
    [JsonRequired] public bool ImportComicInfoSeries { get; set; }
    [JsonRequired] public bool ImportComicInfoCollection { get; set; }
    [JsonRequired] public bool ImportComicInfoReadList { get; set; }
    [JsonRequired] public bool ImportEpubBook { get; set; }
    [JsonRequired] public bool ImportEpubSeries { get; set; }
    [JsonRequired] public bool ImportMylarSeries { get; set; }
    [JsonRequired] public bool ImportLocalArtwork { get; set; }
    [JsonRequired] public bool ImportBarcodeIsbn { get; set; }
    [JsonRequired] public bool ScanForceModifiedTime { get; set; }
    [JsonRequired] public bool RepairExtensions { get; set; }
    [JsonRequired] public bool ConvertToCbz { get; set; }
    [JsonRequired] public bool EmptyTrashAfterScan { get; set; }
    [JsonRequired] public string SeriesCover { get; set; } = "";
    [JsonRequired] public bool HashFiles { get; set; }
    [JsonRequired] public bool HashPages { get; set; }
    public string? OneshotsDirectory { get; set; }
    [JsonRequired] public bool Unavailable { get; set; }
}

public sealed class ClientPage<T>
{
    [JsonRequired] public List<T> Content { get; set; } = [];
    [JsonRequired] public ClientPageable Pageable { get; set; } = new();
    [JsonRequired] public int TotalElements { get; set; }
    [JsonRequired] public int TotalPages { get; set; }
    [JsonRequired] public int Size { get; set; }
    [JsonRequired] public int Number { get; set; }
    [JsonRequired] public int NumberOfElements { get; set; }
    [JsonRequired] public bool First { get; set; }
    [JsonRequired] public bool Last { get; set; }
    [JsonRequired] public bool Empty { get; set; }
}

public sealed class ClientPageable
{
    [JsonRequired] public ClientSort Sort { get; set; } = new();
    [JsonRequired] public int Offset { get; set; }
    [JsonRequired] public int PageNumber { get; set; }
    [JsonRequired] public int PageSize { get; set; }
    [JsonRequired] public bool Paged { get; set; }
    [JsonRequired] public bool Unpaged { get; set; }
}

public sealed class ClientSort
{
    [JsonRequired] public bool Sorted { get; set; }
    [JsonRequired] public bool Unsorted { get; set; }
    [JsonRequired] public bool Empty { get; set; }
}

public sealed class ClientSeries
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string LibraryId { get; set; } = "";
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public string Url { get; set; } = "";
    [JsonRequired] public DateTime Created { get; set; }
    [JsonRequired] public DateTime LastModified { get; set; }
    [JsonRequired] public DateTime FileLastModified { get; set; }
    [JsonRequired] public int BooksCount { get; set; }
    [JsonRequired] public int BooksReadCount { get; set; }
    [JsonRequired] public int BooksUnreadCount { get; set; }
    [JsonRequired] public int BooksInProgressCount { get; set; }
    [JsonRequired] public ClientSeriesMetadata Metadata { get; set; } = new();
    [JsonRequired] public bool Deleted { get; set; }
    [JsonRequired] public bool Oneshot { get; set; }
}

public sealed class ClientSeriesMetadata
{
    [JsonRequired] public string Status { get; set; } = "";
    [JsonRequired] public bool StatusLock { get; set; }
    [JsonRequired] public string Title { get; set; } = "";
    [JsonRequired] public bool TitleLock { get; set; }
    [JsonRequired] public string TitleSort { get; set; } = "";
    [JsonRequired] public bool TitleSortLock { get; set; }
    [JsonRequired] public string Summary { get; set; } = "";
    [JsonRequired] public bool SummaryLock { get; set; }
    public string? ReadingDirection { get; set; }
    [JsonRequired] public bool ReadingDirectionLock { get; set; }
    [JsonRequired] public string Publisher { get; set; } = "";
    [JsonRequired] public bool PublisherLock { get; set; }
    public int? AgeRating { get; set; }
    [JsonRequired] public bool AgeRatingLock { get; set; }
    [JsonRequired] public string Language { get; set; } = "";
    [JsonRequired] public bool LanguageLock { get; set; }
    [JsonRequired] public List<string> Genres { get; set; } = [];
    [JsonRequired] public bool GenresLock { get; set; }
    [JsonRequired] public List<string> Tags { get; set; } = [];
    [JsonRequired] public bool TagsLock { get; set; }
    public int? TotalBookCount { get; set; }
    [JsonRequired] public bool TotalBookCountLock { get; set; }
    [JsonRequired] public List<string> SharingLabels { get; set; } = [];
    [JsonRequired] public bool SharingLabelsLock { get; set; }
    [JsonRequired] public List<ClientWebLink> Links { get; set; } = [];
    [JsonRequired] public bool LinksLock { get; set; }
    [JsonRequired] public List<ClientAlternateTitle> AlternateTitles { get; set; } = [];
    [JsonRequired] public bool AlternateTitlesLock { get; set; }
    [JsonRequired] public DateTime Created { get; set; }
    [JsonRequired] public DateTime LastModified { get; set; }
}

public sealed class ClientBook
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string SeriesId { get; set; } = "";
    [JsonRequired] public string SeriesTitle { get; set; } = "";
    [JsonRequired] public string LibraryId { get; set; } = "";
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public string Url { get; set; } = "";
    [JsonRequired] public float Number { get; set; }
    [JsonRequired] public DateTime Created { get; set; }
    [JsonRequired] public DateTime LastModified { get; set; }
    [JsonRequired] public DateTime FileLastModified { get; set; }
    [JsonRequired] public long SizeBytes { get; set; }
    [JsonRequired] public string Size { get; set; } = "";
    public ClientMedia? Media { get; set; }
    public ClientBookMetadata? Metadata { get; set; }
    public ClientReadProgress? ReadProgress { get; set; }
    [JsonRequired] public bool Deleted { get; set; }
    [JsonRequired] public string FileHash { get; set; } = "";
    [JsonRequired] public bool Oneshot { get; set; }
}

public sealed class ClientMedia
{
    [JsonRequired] public string Status { get; set; } = "";
    [JsonRequired] public string MediaType { get; set; } = "";
    [JsonRequired] public int PagesCount { get; set; }
    [JsonRequired] public string Comment { get; set; } = "";
    [JsonRequired] public bool EpubDivinaCompatible { get; set; }
}

public sealed class ClientBookMetadata
{
    [JsonRequired] public string Title { get; set; } = "";
    [JsonRequired] public bool TitleLock { get; set; }
    [JsonRequired] public string Summary { get; set; } = "";
    [JsonRequired] public bool SummaryLock { get; set; }
    [JsonRequired] public string Number { get; set; } = "";
    [JsonRequired] public bool NumberLock { get; set; }
    [JsonRequired] public float NumberSort { get; set; }
    [JsonRequired] public bool NumberSortLock { get; set; }
    public string? ReleaseDate { get; set; }
    [JsonRequired] public bool ReleaseDateLock { get; set; }
    [JsonRequired] public List<ClientAuthor> Authors { get; set; } = [];
    [JsonRequired] public bool AuthorsLock { get; set; }
    [JsonRequired] public List<string> Tags { get; set; } = [];
    [JsonRequired] public bool TagsLock { get; set; }
    [JsonRequired] public string Isbn { get; set; } = "";
    [JsonRequired] public bool IsbnLock { get; set; }
    [JsonRequired] public List<ClientWebLink> Links { get; set; } = [];
    [JsonRequired] public bool LinksLock { get; set; }
    [JsonRequired] public DateTime Created { get; set; }
    [JsonRequired] public DateTime LastModified { get; set; }
}

public sealed class ClientReadProgress
{
    [JsonRequired] public int Page { get; set; }
    [JsonRequired] public bool Completed { get; set; }
    public DateTime? ReadDate { get; set; }
    [JsonRequired] public DateTime Created { get; set; }
    [JsonRequired] public DateTime LastModified { get; set; }
    [JsonRequired] public string DeviceId { get; set; } = "";
    [JsonRequired] public string DeviceName { get; set; } = "";
}

public sealed class ClientPageInfo
{
    [JsonRequired] public int Number { get; set; }
    [JsonRequired] public string FileName { get; set; } = "";
    [JsonRequired] public string MediaType { get; set; } = "";
    [JsonRequired] public int Width { get; set; }
    [JsonRequired] public int Height { get; set; }
    [JsonRequired] public long SizeBytes { get; set; }
    [JsonRequired] public string Size { get; set; } = "";
}

public sealed class ClientReadList
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public string Summary { get; set; } = "";
    [JsonRequired] public bool Ordered { get; set; }
    [JsonRequired] public List<string> BookIds { get; set; } = [];
    [JsonRequired] public DateTime CreatedDate { get; set; }
    [JsonRequired] public DateTime LastModifiedDate { get; set; }
    [JsonRequired] public bool Filtered { get; set; }
}

public sealed class ClientAuthor
{
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public string Role { get; set; } = "";
}

public sealed class ClientWebLink
{
    [JsonRequired] public string Label { get; set; } = "";
    [JsonRequired] public string Url { get; set; } = "";
}

public sealed class ClientAlternateTitle
{
    [JsonRequired] public string Label { get; set; } = "";
    [JsonRequired] public string Title { get; set; } = "";
}

/// <summary>Strict parsing with the client's expectations plus format checks of every timestamp</summary>
public static partial class ClientJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.Strict,
    };

    private static readonly HashSet<string> TimestampNames = ["created", "lastModified", "fileLastModified", "readDate", "createdDate", "lastModifiedDate"];

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {text}");
        Assert.StartsWith("application/json", response.Content.Headers.ContentType?.MediaType);
        CheckTimestamps(JsonNode.Parse(text));
        return JsonSerializer.Deserialize<T>(text, Options)!;
    }

    /// <summary>Every timestamp is <c>yyyy-MM-ddTHH:mm:ssZ</c>; release dates are <c>yyyy-MM-dd</c></summary>
    public static void CheckTimestamps(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (name, value) in obj)
                {
                    if (TimestampNames.Contains(name) && value is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                    {
                        Assert.Matches(Timestamp(), v.GetValue<string>());
                    }
                    if (name == "releaseDate" && value is JsonValue date)
                    {
                        Assert.Matches(Date(), date.GetValue<string>());
                    }
                    CheckTimestamps(value);
                }
                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    CheckTimestamps(item);
                }
                break;
        }
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$")]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex Date();
}
