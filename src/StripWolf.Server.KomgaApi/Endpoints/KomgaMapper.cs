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
    public static partial ApiKeyRequest ToDomain(this ApiKeyRequestDto source);
    [MapperRequiredMapping(RequiredMappingStrategy.Source)]
    public static partial ReadProgressRequest ToDomain(this ReadProgressUpdateDto source);

    /// <summary>A result page as Spring's <c>Page</c> JSON, its items mapped by <paramref name="map"/></summary>
    public static KomgaPage<TDto> ToDto<T, TDto>(this ResultPage<T> page, Func<T, TDto> map) =>
        KomgaPage.Create(page.Content.Select(map).ToList(), page.PageNumber, page.PageSize, page.TotalElements, page.Sorted);

    /// <summary>A list, its items mapped by <paramref name="map"/></summary>
    public static List<TDto> ToDto<T, TDto>(this IEnumerable<T> items, Func<T, TDto> map) => items.Select(map).ToList();
}
