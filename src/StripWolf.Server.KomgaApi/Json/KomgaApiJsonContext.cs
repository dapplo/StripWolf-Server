using System.Text.Json.Serialization;

namespace StripWolf.Server.KomgaApi.Json;

/// <summary>
/// Source-generated JSON of the Komga API. camelCase, nulls are written (Komga emits <c>"readProgress": null</c>,
/// <c>"ageRating": null</c> ...), timestamps as <c>yyyy-MM-dd'T'HH:mm:ss'Z'</c> and dates as <c>yyyy-MM-dd</c>.
/// Reading is case-insensitive like Komga's Jackson setup.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    PropertyNameCaseInsensitive = true,
    NumberHandling = JsonNumberHandling.Strict,
    Converters = [typeof(KomgaDateTimeConverter), typeof(KomgaDateOnlyConverter)])]
[JsonSerializable(typeof(LibraryDto))]
[JsonSerializable(typeof(KomgaPage<PageHashKnownDto>))]
[JsonSerializable(typeof(KomgaPage<PageHashUnknownDto>))]
[JsonSerializable(typeof(KomgaPage<PageHashMatchDto>))]
[JsonSerializable(typeof(PageHashMatchDto))]
[JsonSerializable(typeof(PageHashCreationDto))]
[JsonSerializable(typeof(List<LibraryDto>))]
[JsonSerializable(typeof(LibraryCreationDto))]
[JsonSerializable(typeof(LibraryUpdateDto))]
[JsonSerializable(typeof(SeriesDto))]
[JsonSerializable(typeof(List<SeriesDto>))]
[JsonSerializable(typeof(KomgaPage<SeriesDto>))]
[JsonSerializable(typeof(BookDto))]
[JsonSerializable(typeof(List<BookDto>))]
[JsonSerializable(typeof(KomgaPage<BookDto>))]
[JsonSerializable(typeof(PageDto))]
[JsonSerializable(typeof(List<PageDto>))]
[JsonSerializable(typeof(ReadProgressDto))]
[JsonSerializable(typeof(ReadProgressUpdateDto))]
[JsonSerializable(typeof(SeriesMetadataUpdateDto))]
[JsonSerializable(typeof(BookMetadataUpdateDto))]
[JsonSerializable(typeof(ReadListDto))]
[JsonSerializable(typeof(List<ReadListDto>))]
[JsonSerializable(typeof(KomgaPage<ReadListDto>))]
[JsonSerializable(typeof(ReadListCreationDto))]
[JsonSerializable(typeof(ReadListUpdateDto))]
[JsonSerializable(typeof(CollectionDto))]
[JsonSerializable(typeof(List<CollectionDto>))]
[JsonSerializable(typeof(KomgaPage<CollectionDto>))]
[JsonSerializable(typeof(CollectionCreationDto))]
[JsonSerializable(typeof(DirectoryRequestDto))]
[JsonSerializable(typeof(DirectoryListingDto))]
[JsonSerializable(typeof(CollectionUpdateDto))]
[JsonSerializable(typeof(UserDto))]
[JsonSerializable(typeof(List<UserDto>))]
[JsonSerializable(typeof(UserCreationDto))]
[JsonSerializable(typeof(UserUpdateDto))]
[JsonSerializable(typeof(PasswordUpdateDto))]
[JsonSerializable(typeof(ApiKeyDto))]
[JsonSerializable(typeof(List<ApiKeyDto>))]
[JsonSerializable(typeof(ApiKeyRequestDto))]
[JsonSerializable(typeof(AuthorDto))]
[JsonSerializable(typeof(List<AuthorDto>))]
[JsonSerializable(typeof(KomgaPage<AuthorDto>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(KomgaPage<string>))]
[JsonSerializable(typeof(List<int>))]
[JsonSerializable(typeof(List<GroupCountDto>))]
[JsonSerializable(typeof(ThumbnailBookDto))]
[JsonSerializable(typeof(List<ThumbnailBookDto>))]
[JsonSerializable(typeof(ThumbnailSeriesDto))]
[JsonSerializable(typeof(List<ThumbnailSeriesDto>))]
[JsonSerializable(typeof(ThumbnailReadListDto))]
[JsonSerializable(typeof(List<ThumbnailReadListDto>))]
[JsonSerializable(typeof(ThumbnailSeriesCollectionDto))]
[JsonSerializable(typeof(List<ThumbnailSeriesCollectionDto>))]
[JsonSerializable(typeof(ClaimStatusDto))]
[JsonSerializable(typeof(ActuatorInfoDto))]
public sealed partial class KomgaApiJsonContext : JsonSerializerContext;
