using System.Text.Json.Serialization;

namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// Source-generated JSON for the admin API (<c>/api/stripwolf/v1/admin/...</c>) and the sync source; the same conventions as
/// <see cref="StripWolfJsonContext"/> (camelCase, nulls written, Komga's timestamp format), because these bodies embed its books
/// and series.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    PropertyNameCaseInsensitive = true,
    NumberHandling = JsonNumberHandling.Strict,
    Converters = [typeof(KomgaDateTimeConverter), typeof(KomgaDateOnlyConverter)])]
[JsonSerializable(typeof(AdminLibraryDto))]
[JsonSerializable(typeof(List<AdminLibraryDto>))]
[JsonSerializable(typeof(LibraryCreationDto))]
[JsonSerializable(typeof(LibraryUpdateDto))]
[JsonSerializable(typeof(DirectoryRequestDto))]
[JsonSerializable(typeof(DirectoryListingDto))]
[JsonSerializable(typeof(UserCreationDto))]
[JsonSerializable(typeof(UserUpdateDto))]
[JsonSerializable(typeof(AgeRestrictionUpdateDto))]
[JsonSerializable(typeof(SharedLibrariesUpdateDto))]
[JsonSerializable(typeof(KomgaPage<IgnoredFileDto>))]
[JsonSerializable(typeof(IgnoredSummaryDto))]
[JsonSerializable(typeof(KomgaPage<DuplicateGroupDto>))]
[JsonSerializable(typeof(DuplicateChoiceDto))]
[JsonSerializable(typeof(KomgaPage<PageHashKnownDto>))]
[JsonSerializable(typeof(KomgaPage<PageHashUnknownDto>))]
[JsonSerializable(typeof(KomgaPage<PageHashMatchDto>))]
[JsonSerializable(typeof(PageHashMatchDto))]
[JsonSerializable(typeof(PageHashCreationDto))]
[JsonSerializable(typeof(ConversionOverviewDto))]
[JsonSerializable(typeof(ConversionHistoryPageDto))]
[JsonSerializable(typeof(ScanProgressDto))]
[JsonSerializable(typeof(TasksProgressDto))]
[JsonSerializable(typeof(List<LibraryStatsDto>))]
[JsonSerializable(typeof(List<IsbnCatalogueDto>))]
[JsonSerializable(typeof(ServerStatusDto))]
[JsonSerializable(typeof(ServerSettingsDto))]
[JsonSerializable(typeof(ServerSettingsUpdateDto))]
[JsonSerializable(typeof(List<SyncRemoteDto>))]
[JsonSerializable(typeof(SyncRemoteDto))]
[JsonSerializable(typeof(SyncRemoteRequestDto))]
[JsonSerializable(typeof(SyncRemoteTestDto))]
[JsonSerializable(typeof(SyncRemoteTestResultDto))]
[JsonSerializable(typeof(List<RemoteLibraryDto>))]
[JsonSerializable(typeof(RemoteSeriesPageDto))]
[JsonSerializable(typeof(List<SyncExclusionDto>))]
[JsonSerializable(typeof(SyncExclusionsRequestDto))]
[JsonSerializable(typeof(SyncRunRequestDto))]
[JsonSerializable(typeof(SyncRunDto))]
[JsonSerializable(typeof(SyncRunPageDto))]
[JsonSerializable(typeof(SyncRunDetailDto))]
[JsonSerializable(typeof(SyncSettingsDto))]
[JsonSerializable(typeof(SyncSourceDto))]
[JsonSerializable(typeof(SyncSourcePageDto<SyncSourceSeriesDto>))]
[JsonSerializable(typeof(SyncSourcePageDto<SyncSourceBookDto>))]
[JsonSerializable(typeof(List<SyncReviewDto>))]
[JsonSerializable(typeof(SyncReviewRequestDto))]
[JsonSerializable(typeof(List<SyncPlacementDto>))]
[JsonSerializable(typeof(SyncSeriesIdsDto))]
[JsonSerializable(typeof(List<GoneSeriesDto>))]
[JsonSerializable(typeof(ShelfCreationDto))]
[JsonSerializable(typeof(ShelfUpdateDto))]
[JsonSerializable(typeof(ShelfSeriesDto))]
[JsonSerializable(typeof(UserShelvesDto))]
[JsonSerializable(typeof(List<ImportFolderDto>))]
[JsonSerializable(typeof(ImportFolderDto))]
[JsonSerializable(typeof(ImportFolderRequestDto))]
[JsonSerializable(typeof(List<ImportItemDto>))]
[JsonSerializable(typeof(ImportItemDto))]
[JsonSerializable(typeof(ImportPlaceDto))]
[JsonSerializable(typeof(List<ImportOperationDto>))]
[JsonSerializable(typeof(ImportOriginalsDeletedDto))]
[JsonSerializable(typeof(KomgaErrorDto))]
// element types of Optional<T> patch fields
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(string))]
public sealed partial class AdminJsonContext : JsonSerializerContext;
