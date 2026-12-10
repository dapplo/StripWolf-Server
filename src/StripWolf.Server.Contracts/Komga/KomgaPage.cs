namespace StripWolf.Server.Contracts.Komga;

/// <summary>
/// Spring Data's <c>Page&lt;T&gt;</c> JSON as Komga returns it:
/// <c>content, pageable{sort{sorted,unsorted,empty},offset,pageNumber,pageSize,paged,unpaged}, last, totalElements, totalPages, first, size, number, sort{...}, numberOfElements, empty</c>.
/// Build it with <see cref="KomgaPage.Create{T}"/>.
/// </summary>
public sealed record KomgaPage<T>
{
    public IReadOnlyList<T> Content { get; init; } = [];
    public KomgaPageable Pageable { get; init; } = new();
    public bool Last { get; init; }
    public long TotalElements { get; init; }
    public int TotalPages { get; init; }
    public bool First { get; init; }
    public int Size { get; init; }
    public int Number { get; init; }
    public KomgaSort Sort { get; init; } = KomgaSort.None;
    public int NumberOfElements { get; init; }
    public bool Empty { get; init; }
}

/// <summary>Spring's <c>Pageable</c> JSON</summary>
public sealed record KomgaPageable
{
    public KomgaSort Sort { get; init; } = KomgaSort.None;
    public long Offset { get; init; }
    public int PageNumber { get; init; }
    public int PageSize { get; init; }
    public bool Paged { get; init; } = true;
    public bool Unpaged { get; init; }
}

/// <summary>Spring's <c>Sort</c> JSON</summary>
public sealed record KomgaSort(bool Sorted, bool Unsorted, bool Empty)
{
    public static KomgaSort None { get; } = new(false, true, true);

    public static KomgaSort SortedSort { get; } = new(true, false, false);
}

/// <summary>Builds <see cref="KomgaPage{T}"/> with Spring's paging math</summary>
public static class KomgaPage
{
    /// <summary>
    /// A page as Spring's <c>PageImpl(content, PageRequest.of(pageNumber, pageSize, sort), total)</c>.
    /// For an unpaged request Komga uses <c>PageRequest.of(0, max(total, 20))</c>; pass that as <paramref name="pageSize"/>.
    /// </summary>
    public static KomgaPage<T> Create<T>(IReadOnlyList<T> content, int pageNumber, int pageSize, long totalElements, bool sorted)
    {
        var sort = sorted ? KomgaSort.SortedSort : KomgaSort.None;
        // PageImpl: when the content is not empty and the last page is short, the total is derived from the content
        if (content.Count > 0 && pageSize > 0 && (long)pageNumber * pageSize + pageSize > totalElements)
        {
            totalElements = (long)pageNumber * pageSize + content.Count;
        }
        var totalPages = pageSize == 0 ? 1 : (int)Math.Ceiling(totalElements / (double)pageSize);
        return new KomgaPage<T>
        {
            Content = content,
            Pageable = new KomgaPageable
            {
                Sort = sort,
                Offset = (long)pageNumber * pageSize,
                PageNumber = pageNumber,
                PageSize = pageSize,
                Paged = true,
                Unpaged = false,
            },
            Last = pageNumber + 1 >= totalPages,
            TotalElements = totalElements,
            TotalPages = totalPages,
            First = pageNumber == 0,
            Size = pageSize,
            Number = pageNumber,
            Sort = sort,
            NumberOfElements = content.Count,
            Empty = content.Count == 0,
        };
    }
}
