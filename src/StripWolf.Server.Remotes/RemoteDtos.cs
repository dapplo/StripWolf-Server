using System.Text.Json.Serialization;

namespace StripWolf.Server.Remotes;

// The few fields of the remote answers this adapter reads. Komga's are Komga's own names (gotson/komga, interfaces/api/rest/dto);
// the StripWolf ones are those of the sync source API (docs/remote-sync.md). Unknown fields are ignored.

internal sealed record KomgaLibrary(string Id, string Name);

internal sealed record KomgaSeriesMetadata(string? Title, List<string>? SharingLabels);

internal sealed record KomgaSeries(string Id, string LibraryId, string Name, int BooksCount, KomgaSeriesMetadata? Metadata);

internal sealed record KomgaBookMetadata(string? Isbn, string? Title, string? Number);

internal sealed record KomgaBook(string Id, string SeriesId, string? SeriesTitle, string LibraryId, string Name, string? Url, long SizeBytes, string? FileHash,
    bool Oneshot, bool Deleted, KomgaBookMetadata? Metadata);

internal sealed record KomgaPage<T>(List<T> Content, bool Last);

internal sealed record KomgaCapabilities(string? Server);

internal sealed record SourceLibrary(string Id, string Name, int Books, long Bytes);

internal sealed record SourceOverview(string Server, string Version, List<SourceLibrary> Libraries);

internal sealed record SourceSeries(string Id, string LibraryId, string Title, int Books, List<string>? Labels);

internal sealed record SourceBook(string Id, string SeriesId, string LibraryId, string SeriesTitle, string Folder, string FileName, long Size, string Hash, string Isbn, bool Oneshot,
    List<string>? KnownHashes);

internal sealed record SourcePage<T>(List<T> Content, string? Next);

/// <summary>Komga's search body: a condition and a full-text search</summary>
internal sealed record KomgaSearch(KomgaCondition? Condition, string? FullTextSearch);

internal sealed record KomgaCondition(KomgaIs? LibraryId);

internal sealed record KomgaIs(string Operator, string Value);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(List<KomgaLibrary>))]
[JsonSerializable(typeof(KomgaPage<KomgaSeries>))]
[JsonSerializable(typeof(KomgaPage<KomgaBook>))]
[JsonSerializable(typeof(KomgaCapabilities))]
[JsonSerializable(typeof(KomgaSearch))]
[JsonSerializable(typeof(SourceOverview))]
[JsonSerializable(typeof(SourcePage<SourceSeries>))]
[JsonSerializable(typeof(SourcePage<SourceBook>))]
internal sealed partial class RemoteJsonContext : JsonSerializerContext;
