namespace StripWolf.Server.Domain;

/// <summary>
/// One page of a query result: the items of page <see cref="PageNumber"/> (0-based) of <see cref="PageSize"/> items, out of
/// <see cref="TotalElements"/>. The API adapters turn it into their wire shape (Spring's <c>Page</c> JSON for both APIs).
/// </summary>
public sealed record ResultPage<T>(IReadOnlyList<T> Content, int PageNumber, int PageSize, long TotalElements, bool Sorted)
{
    /// <summary>The same page with other items (same paging numbers)</summary>
    public ResultPage<TOther> Select<TOther>(Func<T, TOther> map) =>
        new(Content.Select(map).ToList(), PageNumber, PageSize, TotalElements, Sorted);
}

/// <summary>Builds <see cref="ResultPage{T}"/></summary>
public static class ResultPage
{
    /// <summary>
    /// A page of <paramref name="content"/>. For an unpaged request the queries pass <c>max(total, 20)</c> as
    /// <paramref name="pageSize"/>, as Komga's <c>PageRequest.of(0, max(total, 20))</c>.
    /// </summary>
    public static ResultPage<T> Create<T>(IReadOnlyList<T> content, int pageNumber, int pageSize, long totalElements, bool sorted) =>
        new(content, pageNumber, pageSize, totalElements, sorted);
}
