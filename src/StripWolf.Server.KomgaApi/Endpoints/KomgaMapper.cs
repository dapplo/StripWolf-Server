using Riok.Mapperly.Abstractions;

namespace StripWolf.Server.KomgaApi.Endpoints;

/// <summary>
/// Maps the domain's read models to Komga's DTOs and Komga's request bodies back to the domain's commands. Generated at compile time
/// (Mapperly): plain property copies, no reflection. Every DTO field must come from the domain (the domain's StripWolf-only
/// fields are left out); a request body fills the domain fields Komga knows, the others keep their defaults (absent).
/// </summary>
[Mapper(EnumMappingStrategy = EnumMappingStrategy.ByName, RequiredMappingStrategy = RequiredMappingStrategy.Target)]
public static partial class KomgaMapper
{
    public static partial AgeRestrictionDto ToDto(this AgeRestriction source);
    public static partial AlternateTitleDto ToDto(this AlternateTitle source);
    public static partial ApiKeyDto ToDto(this ApiKey source);
    public static partial AuthorDto ToDto(this Author source);
    public static partial BookDto ToDto(this Book source);
    public static partial BookMetadataDto ToDto(this BookMetadata source);
    public static partial BookMetadataAggregationDto ToDto(this BookMetadataAggregation source);
    public static partial ThumbnailBookDto ToDto(this BookThumbnail source);
    public static partial CollectionDto ToDto(this Collection source);
    public static partial ThumbnailSeriesCollectionDto ToDto(this CollectionThumbnail source);
    public static partial GroupCountDto ToDto(this GroupCount source);
    public static partial LibraryDto ToDto(this Library source);
    public static partial MediaDto ToDto(this Media source);
    public static partial NotableEntityDto ToDto(this NotableEntity source);
    public static partial PageDto ToDto(this PageDetails source);
    public static partial ReadListDto ToDto(this ReadList source);
    public static partial ThumbnailReadListDto ToDto(this ReadListThumbnail source);
    public static partial ReadProgressDto ToDto(this ReadProgress source);
    public static partial SeriesDto ToDto(this Series source);
    public static partial SeriesMetadataDto ToDto(this SeriesMetadata source);
    public static partial ThumbnailSeriesDto ToDto(this SeriesThumbnail source);
    [MapperIgnoreSource(nameof(User.Shelves))]
    public static partial UserDto ToDto(this User source);
    public static partial WebLinkDto ToDto(this WebLink source);

    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial AgeRestrictionUpdate ToDomain(this AgeRestrictionUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial AlternateTitleUpdate ToDomain(this AlternateTitleUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial ApiKeyRequest ToDomain(this ApiKeyRequestDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial AuthorUpdate ToDomain(this AuthorUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial BookMetadataUpdate ToDomain(this BookMetadataUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial CollectionCreation ToDomain(this CollectionCreationDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial CollectionUpdate ToDomain(this CollectionUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial LibraryCreation ToDomain(this LibraryCreationDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial LibraryUpdate ToDomain(this LibraryUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial NotableEntityUpdate ToDomain(this NotableEntityUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial ReadListCreation ToDomain(this ReadListCreationDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial ReadListUpdate ToDomain(this ReadListUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial ReadProgressRequest ToDomain(this ReadProgressUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial SeriesMetadataUpdate ToDomain(this SeriesMetadataUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial SharedLibrariesUpdate ToDomain(this SharedLibrariesUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial UserCreation ToDomain(this UserCreationDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial UserUpdate ToDomain(this UserUpdateDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial WebLinkUpdate ToDomain(this WebLinkUpdateDto source);

    // Optional (PATCH fields): absent stays absent, an explicit value (null included) is kept
    private static Domain.Optional<string?> Map(KomgaApi.Json.Optional<string?> value) => value.IsSet ? new(value.Value) : default;
    private static Domain.Optional<int?> Map(KomgaApi.Json.Optional<int?> value) => value.IsSet ? new(value.Value) : default;
    private static Domain.Optional<DateOnly?> Map(KomgaApi.Json.Optional<DateOnly?> value) => value.IsSet ? new(value.Value) : default;
    private static Domain.Optional<IReadOnlyList<string>?> Map(KomgaApi.Json.Optional<IReadOnlyList<string>?> value) => value.IsSet ? new(value.Value) : default;
    private static Domain.Optional<Domain.ReadingDirection?> Map(KomgaApi.Json.Optional<KomgaApi.Dtos.ReadingDirection?> value) => value.IsSet ? new(value.Value is { } v ? Enum.Parse<Domain.ReadingDirection>(v.ToString()) : null) : default;
    private static Domain.Optional<AgeRestrictionUpdate?> Map(KomgaApi.Json.Optional<AgeRestrictionUpdateDto?> value) => value.IsSet ? new(value.Value?.ToDomain()) : default;
    private static Domain.Optional<SharedLibrariesUpdate?> Map(KomgaApi.Json.Optional<SharedLibrariesUpdateDto?> value) => value.IsSet ? new(value.Value?.ToDomain()) : default;
    private static Domain.Optional<IReadOnlyList<AlternateTitleUpdate>?> Map(KomgaApi.Json.Optional<IReadOnlyList<AlternateTitleUpdateDto>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDomain()).ToList()) : default;
    private static Domain.Optional<IReadOnlyList<AuthorUpdate>?> Map(KomgaApi.Json.Optional<IReadOnlyList<AuthorUpdateDto>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDomain()).ToList()) : default;
    private static Domain.Optional<IReadOnlyList<NotableEntityUpdate>?> Map(KomgaApi.Json.Optional<IReadOnlyList<NotableEntityUpdateDto>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDomain()).ToList()) : default;
    private static Domain.Optional<IReadOnlyList<WebLinkUpdate>?> Map(KomgaApi.Json.Optional<IReadOnlyList<WebLinkUpdateDto>?> value) => value.IsSet ? new(value.Value?.Select(item => item.ToDomain()).ToList()) : default;

    /// <summary>A result page as Spring's <c>Page</c> JSON, its items mapped by <paramref name="map"/></summary>
    public static KomgaPage<TDto> ToDto<T, TDto>(this ResultPage<T> page, Func<T, TDto> map) =>
        KomgaPage.Create(page.Content.Select(map).ToList(), page.PageNumber, page.PageSize, page.TotalElements, page.Sorted);

    /// <summary>A list, its items mapped by <paramref name="map"/></summary>
    public static List<TDto> ToDto<T, TDto>(this IEnumerable<T> items, Func<T, TDto> map) => items.Select(map).ToList();
}
