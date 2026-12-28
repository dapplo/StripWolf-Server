using System.Text.Json.Serialization;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Contracts.Json;

/// <summary>
/// Source-generated JSON for the Komga-compatible API. camelCase, nulls are written (Komga emits <c>"readProgress": null</c>,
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
[JsonSerializable(typeof(List<LibraryDto>))]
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
[JsonSerializable(typeof(CollectionUpdateDto))]
[JsonSerializable(typeof(UserDto))]
[JsonSerializable(typeof(List<UserDto>))]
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
[JsonSerializable(typeof(KomgaErrorDto))]
// server-sent events (GET /sse/v1/events)
[JsonSerializable(typeof(LibrarySseDto))]
[JsonSerializable(typeof(SeriesSseDto))]
[JsonSerializable(typeof(BookSseDto))]
[JsonSerializable(typeof(ReadListSseDto))]
[JsonSerializable(typeof(CollectionSseDto))]
[JsonSerializable(typeof(ReadProgressSseDto))]
[JsonSerializable(typeof(ReadProgressSeriesSseDto))]
[JsonSerializable(typeof(TaskQueueSseDto))]
[JsonSerializable(typeof(SessionExpiredSseDto))]
// element types of Optional<T> patch fields
[JsonSerializable(typeof(IReadOnlyList<WebLinkUpdateDto>))]
[JsonSerializable(typeof(IReadOnlyList<AlternateTitleUpdateDto>))]
[JsonSerializable(typeof(IReadOnlyList<AuthorUpdateDto>))]
[JsonSerializable(typeof(IReadOnlyList<NotableEntityUpdateDto>))]
[JsonSerializable(typeof(ReadingDirection?))]
[JsonSerializable(typeof(DateOnly?))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(string))]
public sealed partial class KomgaJsonContext : JsonSerializerContext;

/// <summary>
/// Source-generated JSON for the StripWolf extensions (<c>/api/stripwolf/v1/...</c>); same conventions as <see cref="KomgaJsonContext"/>
/// because these bodies embed Komga DTOs the client parses with its Komga models.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    PropertyNameCaseInsensitive = true,
    NumberHandling = JsonNumberHandling.Strict,
    Converters = [typeof(KomgaDateTimeConverter), typeof(KomgaDateOnlyConverter)])]
[JsonSerializable(typeof(CapabilitiesDto))]
[JsonSerializable(typeof(SyncResponseDto))]
[JsonSerializable(typeof(LibrarySeriesListDto))]
[JsonSerializable(typeof(SeriesBookListDto))]
[JsonSerializable(typeof(ReadProgressBatchRequestDto))]
[JsonSerializable(typeof(SeriesBulkEditDto))]
[JsonSerializable(typeof(BookBulkEditDto))]
[JsonSerializable(typeof(BulkEditResultDto))]
[JsonSerializable(typeof(SeriesReadProgressBulkDto))]
[JsonSerializable(typeof(ReadProgressBatchResponseDto))]
[JsonSerializable(typeof(ThumbnailBatchRequestDto))]
[JsonSerializable(typeof(UploadCreateDto))]
[JsonSerializable(typeof(UploadSessionDto))]
[JsonSerializable(typeof(UploadCheckDto))]
[JsonSerializable(typeof(UploadCheckResultDto))]
[JsonSerializable(typeof(BookFileStateDto))]
[JsonSerializable(typeof(ConversionStatusDto))]
[JsonSerializable(typeof(BookRenditionsDto))]
[JsonSerializable(typeof(PagePanelsUpdateDto))]
[JsonSerializable(typeof(PagePanelsDto))]
[JsonSerializable(typeof(BookPanelsDto))]
[JsonSerializable(typeof(PanelFileDto))]
[JsonSerializable(typeof(PageTypeUpdateDto))]
[JsonSerializable(typeof(BookCoverDto))]
[JsonSerializable(typeof(BookCoverUpdateDto))]
[JsonSerializable(typeof(SeriesCoverDto))]
[JsonSerializable(typeof(AutomaticCoversDto))]
[JsonSerializable(typeof(AutomaticCoversResultDto))]
[JsonSerializable(typeof(LibraryFoldersDto))]
[JsonSerializable(typeof(PairingRequestDto))]
[JsonSerializable(typeof(PairingDto))]
[JsonSerializable(typeof(PairingStatusDto))]
[JsonSerializable(typeof(PairingRedeemDto))]
[JsonSerializable(typeof(PairingSignInDto))]
[JsonSerializable(typeof(PairingResultDto))]
[JsonSerializable(typeof(BookDto))]
[JsonSerializable(typeof(IsbnLookupResultDto))]
[JsonSerializable(typeof(BookIsbnLookupDto))]
[JsonSerializable(typeof(CatalogueSearchDto))]
[JsonSerializable(typeof(CatalogueDetailsDto))]
[JsonSerializable(typeof(KomgaErrorDto))]
[JsonSerializable(typeof(ShelfDto))]
[JsonSerializable(typeof(List<ShelfDto>))]
[JsonSerializable(typeof(RecentStateDto))]
[JsonSerializable(typeof(RecentSeenDto))]
[JsonSerializable(typeof(PageBookmarkDto))]
[JsonSerializable(typeof(List<PageBookmarkDto>))]
[JsonSerializable(typeof(PageBookmarkUpdateDto))]
[JsonSerializable(typeof(PageBookmarkBatchRequestDto))]
[JsonSerializable(typeof(PageBookmarkBatchResponseDto))]
[JsonSerializable(typeof(KomgaPage<BookmarkedBookDto>))]
[JsonSerializable(typeof(List<ReadingMarkDto>))]
[JsonSerializable(typeof(ReadingMarkBatchRequestDto))]
[JsonSerializable(typeof(ReadingMarkBatchResponseDto))]
[JsonSerializable(typeof(KomgaPage<WantToReadDto>))]
[JsonSerializable(typeof(KomgaPage<ReadingHistoryDto>))]
public sealed partial class StripWolfJsonContext : JsonSerializerContext;
