using Riok.Mapperly.Abstractions;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;
using ContractsJson = StripWolf.Server.Contracts.Json;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Maps the domain's read models to the API's JSON contracts and request bodies back to the domain's commands. Generated at compile
/// time (Mapperly): plain property copies, no reflection.
/// </summary>
[Mapper(EnumMappingStrategy = EnumMappingStrategy.ByName)]
public static partial class ContractMapper
{
    public static partial AgeRestrictionDto ToDto(this AgeRestriction source);
    public static partial AgeRestrictionUpdateDto ToDto(this AgeRestrictionUpdate source);
    public static partial AlternateTitleDto ToDto(this AlternateTitle source);
    public static partial AlternateTitleUpdateDto ToDto(this AlternateTitleUpdate source);
    public static partial ApiKeyDto ToDto(this ApiKey source);
    public static partial ApiKeyRequestDto ToDto(this ApiKeyRequest source);
    public static partial AuthorDto ToDto(this Author source);
    public static partial AuthorUpdateDto ToDto(this AuthorUpdate source);
    public static partial BookDto ToDto(this Book source);
    public static partial BookComicInfoDto ToDto(this BookComicInfo source);
    public static partial BookFileStateDto ToDto(this BookFileStateInfo source);
    public static partial BookIsbnLookupDto ToDto(this BookIsbnLookup source);
    public static partial BookMetadataDto ToDto(this BookMetadata source);
    public static partial BookMetadataAggregationDto ToDto(this BookMetadataAggregation source);
    public static partial BookMetadataUpdateDto ToDto(this BookMetadataUpdate source);
    public static partial ThumbnailBookDto ToDto(this BookThumbnail source);
    public static partial CapabilitiesLimitsDto ToDto(this CapabilitiesLimits source);
    public static partial CollectionDto ToDto(this Collection source);
    public static partial CollectionCreationDto ToDto(this CollectionCreation source);
    public static partial ThumbnailSeriesCollectionDto ToDto(this CollectionThumbnail source);
    public static partial CollectionUpdateDto ToDto(this CollectionUpdate source);
    [MapperIgnoreSource(nameof(ConversionFailure.PageSize))]
    public static partial ConversionFailureDto ToDto(this ConversionFailure source);
    public static partial ConversionHistoryDto ToDto(this ConversionHistory source);
    public static partial ConversionHistoryPageDto ToDto(this ConversionHistoryPage source);
    public static partial ConversionJobDto ToDto(this ConversionJob source);
    public static partial ConversionOverviewDto ToDto(this ConversionOverview source);
    public static partial ConversionStatusDto ToDto(this ConversionStatus source);
    public static partial ConversionTargetProblemDto ToDto(this ConversionTargetProblem source);
    public static partial ConversionPauseDto ToDto(this ConversionPause source);
    public static partial DuplicateBookDto ToDto(this DuplicateBook source);
    public static partial DuplicateChoiceDto ToDto(this DuplicateChoice source);
    public static partial DuplicateGroupDto ToDto(this DuplicateGroup source);
    public static partial GroupCountDto ToDto(this GroupCount source);
    public static partial IgnoredFileDto ToDto(this IgnoredFile source);
    public static partial IgnoredSummaryDto ToDto(this IgnoredSummary source);
    public static partial IgnoredCheckAgainDto ToDto(this IgnoredCheckAgain source);
    public static partial IsbnCatalogueDto ToDto(this IsbnCatalogue source);
    public static partial IsbnFilledFieldDto ToDto(this IsbnFilledField source);
    public static partial IsbnLookupResultDto ToDto(this IsbnLookupResult source);
    public static partial IsbnUnavailableCatalogueDto ToDto(this IsbnUnavailableCatalogue source);
    /// <summary>A library for every client: Komga's fields, <c>writable</c> and <c>acceptsUploads</c>; the settings are in <see cref="ToAdminDto"/></summary>
    public static LibraryDto ToDto(this Library source) => source.ToClientDto() with { AcceptsUploads = source.Writable || source.WritePath is not null };

    [MapperIgnoreSource(nameof(Library.WritePath))]
    [MapperIgnoreSource(nameof(Library.ConvertTextBooks))]
    [MapperIgnoreSource(nameof(Library.IncludeTextBooks))]
    [MapperIgnoreSource(nameof(Library.ConvertSolidArchives))]
    [MapperIgnoreSource(nameof(Library.WatchForChanges))]
    [MapperIgnoreSource(nameof(Library.WatchSettleSeconds))]
    [MapperIgnoreSource(nameof(Library.NamingLanguages))]
    [MapperIgnoreSource(nameof(Library.LookupIsbnMetadata))]
    [MapperIgnoreSource(nameof(Library.ImportOcrIsbn))]
    [MapperIgnoreSource(nameof(Library.ScanDiskReads))]
    [MapperIgnoreSource(nameof(Library.ScanWorkers))]
    [MapperIgnoreSource(nameof(Library.ScanReadKilobytes))]
    [MapperIgnoreSource(nameof(Library.BackgroundPriority))]
    [MapperIgnoreSource(nameof(Library.WriteDetailsToFiles))]
    [MapperIgnoreSource(nameof(Library.MatchIsbnByTitle))]
    [MapperIgnoreSource(nameof(Library.ConvertArchives))]
    [MapperIgnoreSource(nameof(Library.FolderRules))]
    [MapperIgnoreSource(nameof(Library.FolderTarget))]
    [MapperIgnoreTarget(nameof(LibraryDto.AcceptsUploads))]
    private static partial LibraryDto ToClientDto(this Library source);

    [MapperIgnoreSource(nameof(Library.FolderRules))]
    [MapperIgnoreSource(nameof(Library.FolderTarget))]
    public static partial AdminLibraryDto ToAdminDto(this Library source);
    public static partial LibraryCountsDto ToDto(this LibraryCounts source);
    public static partial LibraryCreationDto ToDto(this LibraryCreation source);
    public static partial LibraryFoldersDto ToDto(this LibraryFolderList source);
    public static partial LibrarySeriesRowDto ToDto(this LibrarySeriesRow source);
    public static partial LibraryStatsDto ToDto(this LibraryStats source);
    public static partial LibraryDetailStatsDto ToDto(this LibraryDetailStats source);
    [MapperIgnoreSource(nameof(LibraryUpdate.FolderRules))]
    [MapperIgnoreSource(nameof(LibraryUpdate.FolderTarget))]
    public static partial LibraryUpdateDto ToDto(this LibraryUpdate source);
    public static partial MediaDto ToDto(this Media source);
    public static partial NotableEntityDto ToDto(this NotableEntity source);
    public static partial NotableEntityUpdateDto ToDto(this NotableEntityUpdate source);
    public static partial PageDto ToDto(this PageDetails source);
    public static partial PairingDto ToDto(this Pairing source);
    public static partial PairingRedeemDto ToDto(this PairingRedeem source);
    public static partial PairingRequestDto ToDto(this PairingRequest source);
    public static partial PairingResultDto ToDto(this PairingResult source);
    public static partial PairingSignInDto ToDto(this PairingSignIn source);
    public static partial PairingStatusDto ToDto(this PairingStatus source);
    public static partial PairingUserDto ToDto(this PairingUser source);
    public static partial ReadListDto ToDto(this ReadList source);
    public static partial ReadListCreationDto ToDto(this ReadListCreation source);
    public static partial ThumbnailReadListDto ToDto(this ReadListThumbnail source);
    public static partial ReadListUpdateDto ToDto(this ReadListUpdate source);
    public static partial ReadProgressDto ToDto(this ReadProgress source);
    public static partial ReadProgressBatchItemDto ToDto(this ReadProgressBatchItem source);
    public static partial ReadProgressBatchRequestDto ToDto(this ReadProgressBatchRequest source);
    public static partial ReadProgressBatchResponseDto ToDto(this ReadProgressBatchResponse source);
    public static partial ReadProgressBatchResultDto ToDto(this ReadProgressBatchResult source);
    public static partial ReadProgressUpdateDto ToDto(this ReadProgressRequest source);
    public static partial ScanProgressDto ToDto(this ScanProgressInfo source);
    public static partial ScanHistoryEntryDto ToDto(this ScanHistoryEntry source);
    public static partial ScanSettingValuesDto ToDto(this ScanSettingValues source);
    public static partial ScanTestRunDto ToDto(this ScanTestRun source);
    public static partial ScanTestDto ToDto(this ScanTest source);
    public static partial IdentificationTestRunDto ToDto(this IdentificationTestRun source);
    public static partial IdentificationTestDto ToDto(this IdentificationTest source);
    public static partial SeriesDto ToDto(this Series source);
    public static partial SeriesBookListDto ToDto(this SeriesBookList source);
    public static partial SeriesBookRowDto ToDto(this SeriesBookRow source);
    public static partial SeriesMetadataDto ToDto(this SeriesMetadata source);
    public static partial SeriesMetadataUpdateDto ToDto(this SeriesMetadataUpdate source);
    public static partial ThumbnailSeriesDto ToDto(this SeriesThumbnail source);
    public static partial CapabilitiesDto ToDto(this ServerCapabilities source);
    public static partial ServerCpuDto ToDto(this ServerCpu source);
    public static partial ServerMemoryDto ToDto(this ServerMemory source);
    public static partial ServerStatusDto ToDto(this ServerStatusReport source);
    public static partial ServerStorageDto ToDto(this ServerStorage source);
    public static partial SharedLibrariesUpdateDto ToDto(this SharedLibrariesUpdate source);
    public static partial PageBookmarkDto ToDto(this PageBookmark source);
    public static partial BookBookmarksDto ToDto(this SyncBookmarks source);
    public static partial SyncDeletedDto ToDto(this SyncDeleted source);
    public static partial SyncReadProgressDto ToDto(this SyncReadProgress source);
    public static partial SyncResponseDto ToDto(this SyncResult source);
    public static partial TasksProgressDto ToDto(this TasksProgress source);
    public static partial BackgroundTaskDto ToDto(this BackgroundTaskInfo source);
    public static partial ThumbnailBatchItemDto ToDto(this ThumbnailBatchItem source);
    public static partial ThumbnailBatchRequestDto ToDto(this ThumbnailBatchRequest source);
    public static partial UploadCapabilitiesDto ToDto(this UploadCapabilities source);
    public static partial UploadCreateDto ToDto(this UploadCreate source);
    public static partial UploadSessionDto ToDto(this UploadSession source);
    [MapperIgnoreSource(nameof(User.Shelves))]
    public static partial UserDto ToDto(this User source);
    public static partial UserCreationDto ToDto(this UserCreation source);
    public static partial UserUpdateDto ToDto(this UserUpdate source);
    public static partial WebLinkDto ToDto(this WebLink source);
    public static partial WebLinkUpdateDto ToDto(this WebLinkUpdate source);

    public static partial AgeRestriction ToDomain(this AgeRestrictionDto source);
    public static partial AgeRestrictionUpdate ToDomain(this AgeRestrictionUpdateDto source);
    public static partial AlternateTitle ToDomain(this AlternateTitleDto source);
    public static partial AlternateTitleUpdate ToDomain(this AlternateTitleUpdateDto source);
    public static partial ApiKey ToDomain(this ApiKeyDto source);
    public static partial ApiKeyRequest ToDomain(this ApiKeyRequestDto source);
    public static partial Author ToDomain(this AuthorDto source);
    public static partial AuthorUpdate ToDomain(this AuthorUpdateDto source);
    public static partial Book ToDomain(this BookDto source);
    public static partial BookComicInfo ToDomain(this BookComicInfoDto source);
    public static partial BookFileStateInfo ToDomain(this BookFileStateDto source);
    public static partial BookIsbnLookup ToDomain(this BookIsbnLookupDto source);
    public static partial BookMetadata ToDomain(this BookMetadataDto source);
    public static partial BookMetadataAggregation ToDomain(this BookMetadataAggregationDto source);
    public static partial BookMetadataUpdate ToDomain(this BookMetadataUpdateDto source);
    public static partial BookThumbnail ToDomain(this ThumbnailBookDto source);
    public static partial CapabilitiesLimits ToDomain(this CapabilitiesLimitsDto source);
    public static partial Collection ToDomain(this CollectionDto source);
    public static partial CollectionCreation ToDomain(this CollectionCreationDto source);
    public static partial CollectionThumbnail ToDomain(this ThumbnailSeriesCollectionDto source);
    public static partial CollectionUpdate ToDomain(this CollectionUpdateDto source);
    [MapperIgnoreTarget(nameof(ConversionFailure.PageSize))]
    public static partial ConversionFailure ToDomain(this ConversionFailureDto source);
    public static partial ConversionHistory ToDomain(this ConversionHistoryDto source);
    public static partial ConversionHistoryPage ToDomain(this ConversionHistoryPageDto source);
    public static partial ConversionJob ToDomain(this ConversionJobDto source);
    public static partial ConversionOverview ToDomain(this ConversionOverviewDto source);
    public static partial ConversionStatus ToDomain(this ConversionStatusDto source);
    public static partial ConversionTargetProblem ToDomain(this ConversionTargetProblemDto source);
    public static partial ConversionPause ToDomain(this ConversionPauseDto source);
    public static partial DuplicateBook ToDomain(this DuplicateBookDto source);
    public static partial DuplicateChoice ToDomain(this DuplicateChoiceDto source);
    public static partial DuplicateGroup ToDomain(this DuplicateGroupDto source);
    public static partial GroupCount ToDomain(this GroupCountDto source);
    public static partial IgnoredFile ToDomain(this IgnoredFileDto source);
    public static partial IgnoredSummary ToDomain(this IgnoredSummaryDto source);
    public static partial IsbnCatalogue ToDomain(this IsbnCatalogueDto source);
    public static partial IsbnFilledField ToDomain(this IsbnFilledFieldDto source);
    public static partial IsbnLookupResult ToDomain(this IsbnLookupResultDto source);
    public static partial IsbnUnavailableCatalogue ToDomain(this IsbnUnavailableCatalogueDto source);
    [MapperIgnoreTarget(nameof(Library.FolderRules))]
    [MapperIgnoreTarget(nameof(Library.FolderTarget))]
    public static partial Library ToDomain(this AdminLibraryDto source);
    public static partial LibraryCounts ToDomain(this LibraryCountsDto source);
    public static partial LibraryCreation ToDomain(this LibraryCreationDto source);
    public static partial LibraryFolderList ToDomain(this LibraryFoldersDto source);
    public static partial LibrarySeriesRow ToDomain(this LibrarySeriesRowDto source);
    public static partial LibraryStats ToDomain(this LibraryStatsDto source);
    // changed with its own endpoint (FolderStructureEndpoints)
    [MapperIgnoreTarget(nameof(LibraryUpdate.FolderRules))]
    [MapperIgnoreTarget(nameof(LibraryUpdate.FolderTarget))]
    public static partial LibraryUpdate ToDomain(this LibraryUpdateDto source);
    public static partial Media ToDomain(this MediaDto source);
    public static partial NotableEntity ToDomain(this NotableEntityDto source);
    public static partial NotableEntityUpdate ToDomain(this NotableEntityUpdateDto source);
    public static partial PageDetails ToDomain(this PageDto source);
    public static partial Pairing ToDomain(this PairingDto source);
    public static partial PairingRedeem ToDomain(this PairingRedeemDto source);
    public static partial PairingRequest ToDomain(this PairingRequestDto source);
    public static partial PairingResult ToDomain(this PairingResultDto source);
    public static partial PairingSignIn ToDomain(this PairingSignInDto source);
    public static partial PairingStatus ToDomain(this PairingStatusDto source);
    public static partial PairingUser ToDomain(this PairingUserDto source);
    public static partial ReadList ToDomain(this ReadListDto source);
    public static partial ReadListCreation ToDomain(this ReadListCreationDto source);
    public static partial ReadListThumbnail ToDomain(this ThumbnailReadListDto source);
    public static partial ReadListUpdate ToDomain(this ReadListUpdateDto source);
    public static partial ReadProgress ToDomain(this ReadProgressDto source);
    public static partial ReadProgressBatchItem ToDomain(this ReadProgressBatchItemDto source);
    public static partial ReadProgressBatchRequest ToDomain(this ReadProgressBatchRequestDto source);
    public static partial SeriesBulkEdit ToDomain(this SeriesBulkEditDto source);
    public static partial BookBulkEdit ToDomain(this BookBulkEditDto source);
    public static partial SeriesReadProgressBulk ToDomain(this SeriesReadProgressBulkDto source);
    public static partial BulkEditResultDto ToDto(this BulkEditResult source);
    public static partial ReadProgressBatchResponse ToDomain(this ReadProgressBatchResponseDto source);
    public static partial ReadProgressBatchResult ToDomain(this ReadProgressBatchResultDto source);
    public static partial ReadProgressRequest ToDomain(this ReadProgressUpdateDto source);
    public static partial ScanProgressInfo ToDomain(this ScanProgressDto source);
    public static partial Series ToDomain(this SeriesDto source);
    public static partial SeriesBookList ToDomain(this SeriesBookListDto source);
    public static partial SeriesBookRow ToDomain(this SeriesBookRowDto source);
    public static partial SeriesMetadata ToDomain(this SeriesMetadataDto source);
    public static partial SeriesMetadataUpdate ToDomain(this SeriesMetadataUpdateDto source);
    public static partial SeriesThumbnail ToDomain(this ThumbnailSeriesDto source);
    public static partial ServerCapabilities ToDomain(this CapabilitiesDto source);
    public static partial ServerCpu ToDomain(this ServerCpuDto source);
    public static partial ServerMemory ToDomain(this ServerMemoryDto source);
    public static partial ServerStatusReport ToDomain(this ServerStatusDto source);
    public static partial ServerStorage ToDomain(this ServerStorageDto source);
    public static partial SharedLibrariesUpdate ToDomain(this SharedLibrariesUpdateDto source);
    public static PageBookmark ToDomain(this PageBookmarkDto source) => new(source.Page, source.Note, source.Created.UtcDateTime, source.LastModified.UtcDateTime);
    public static partial SyncBookmarks ToDomain(this BookBookmarksDto source);
    public static partial SyncDeleted ToDomain(this SyncDeletedDto source);
    public static partial SyncReadProgress ToDomain(this SyncReadProgressDto source);
    public static partial SyncResult ToDomain(this SyncResponseDto source);
    public static partial TasksProgress ToDomain(this TasksProgressDto source);
    public static partial ThumbnailBatchItem ToDomain(this ThumbnailBatchItemDto source);
    public static partial ThumbnailBatchRequest ToDomain(this ThumbnailBatchRequestDto source);
    public static partial UploadCapabilities ToDomain(this UploadCapabilitiesDto source);
    public static partial UploadCreate ToDomain(this UploadCreateDto source);
    public static partial UploadSession ToDomain(this UploadSessionDto source);
    [MapperIgnoreTarget(nameof(User.Shelves))]
    public static partial User ToDomain(this UserDto source);
    public static partial UserCreation ToDomain(this UserCreationDto source);
    public static partial UserUpdate ToDomain(this UserUpdateDto source);
    public static partial WebLink ToDomain(this WebLinkDto source);
    public static partial WebLinkUpdate ToDomain(this WebLinkUpdateDto source);

    // Optional (PATCH fields): absent stays absent, an explicit value (null included) is kept
    private static Optional<string?> Map(ContractsJson.Optional<string?> value) => value.IsSet ? new(value.Value) : default;
    private static ContractsJson.Optional<string?> Map(Optional<string?> value) => value.IsSet ? new(value.Value) : default;
    private static Optional<int?> Map(ContractsJson.Optional<int?> value) => value.IsSet ? new(value.Value) : default;
    private static ContractsJson.Optional<int?> Map(Optional<int?> value) => value.IsSet ? new(value.Value) : default;
    private static Optional<DateOnly?> Map(ContractsJson.Optional<DateOnly?> value) => value.IsSet ? new(value.Value) : default;
    private static ContractsJson.Optional<DateOnly?> Map(Optional<DateOnly?> value) => value.IsSet ? new(value.Value) : default;
    private static Optional<IReadOnlyList<string>?> Map(ContractsJson.Optional<IReadOnlyList<string>?> value) => value.IsSet ? new(value.Value) : default;
    private static ContractsJson.Optional<IReadOnlyList<string>?> Map(Optional<IReadOnlyList<string>?> value) => value.IsSet ? new(value.Value) : default;
    private static Optional<Domain.ReadingDirection?> Map(ContractsJson.Optional<Contracts.Komga.ReadingDirection?> value) => value.IsSet ? new(value.Value is { } v ? Enum.Parse<Domain.ReadingDirection>(v.ToString()) : null) : default;
    private static ContractsJson.Optional<Contracts.Komga.ReadingDirection?> Map(Optional<Domain.ReadingDirection?> value) => value.IsSet ? new(value.Value is { } v ? Enum.Parse<Contracts.Komga.ReadingDirection>(v.ToString()) : null) : default;
    private static Optional<AgeRestrictionUpdate?> Map(ContractsJson.Optional<AgeRestrictionUpdateDto?> value) => value.IsSet ? new(value.Value?.ToDomain()) : default;
    private static ContractsJson.Optional<AgeRestrictionUpdateDto?> Map(Optional<AgeRestrictionUpdate?> value) => value.IsSet ? new(value.Value?.ToDto()) : default;
    private static Optional<SharedLibrariesUpdate?> Map(ContractsJson.Optional<SharedLibrariesUpdateDto?> value) => value.IsSet ? new(value.Value?.ToDomain()) : default;
    private static ContractsJson.Optional<SharedLibrariesUpdateDto?> Map(Optional<SharedLibrariesUpdate?> value) => value.IsSet ? new(value.Value?.ToDto()) : default;
    private static Optional<IReadOnlyList<AlternateTitleUpdate>?> Map(ContractsJson.Optional<IReadOnlyList<AlternateTitleUpdateDto>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDomain()).ToList()) : default;
    private static ContractsJson.Optional<IReadOnlyList<AlternateTitleUpdateDto>?> Map(Optional<IReadOnlyList<AlternateTitleUpdate>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDto()).ToList()) : default;
    private static Optional<IReadOnlyList<AuthorUpdate>?> Map(ContractsJson.Optional<IReadOnlyList<AuthorUpdateDto>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDomain()).ToList()) : default;
    private static ContractsJson.Optional<IReadOnlyList<AuthorUpdateDto>?> Map(Optional<IReadOnlyList<AuthorUpdate>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDto()).ToList()) : default;
    private static Optional<IReadOnlyList<NotableEntityUpdate>?> Map(ContractsJson.Optional<IReadOnlyList<NotableEntityUpdateDto>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDomain()).ToList()) : default;
    private static ContractsJson.Optional<IReadOnlyList<NotableEntityUpdateDto>?> Map(Optional<IReadOnlyList<NotableEntityUpdate>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDto()).ToList()) : default;
    private static Optional<IReadOnlyList<WebLinkUpdate>?> Map(ContractsJson.Optional<IReadOnlyList<WebLinkUpdateDto>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDomain()).ToList()) : default;
    private static ContractsJson.Optional<IReadOnlyList<WebLinkUpdateDto>?> Map(Optional<IReadOnlyList<WebLinkUpdate>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDto()).ToList()) : default;

    /// <summary>A result page as Spring's <c>Page</c> JSON, its items mapped by <paramref name="map"/></summary>
    public static KomgaPage<TDto> ToDto<T, TDto>(this ResultPage<T> page, Func<T, TDto> map) =>
        KomgaPage.Create(page.Content.Select(map).ToList(), page.PageNumber, page.PageSize, page.TotalElements, page.Sorted);

    /// <summary>A list, its items mapped by <paramref name="map"/></summary>
    public static List<TDto> ToDto<T, TDto>(this IEnumerable<T> items, Func<T, TDto> map) => items.Select(map).ToList();
}
