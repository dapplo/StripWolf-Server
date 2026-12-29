namespace StripWolf.Server.Domain;

/// <summary>
/// One page of a query result: the items of page <see cref="PageNumber"/> (0-based) of <see cref="PageSize"/> items, out of
/// <see cref="Total"/>, which is null when the request did not ask for it (<see cref="PageRequest.WithTotal"/>). The API adapters turn it
/// into their wire shape (Spring's <c>Page</c> JSON for both APIs, compact rows for StripWolf's lists).
/// </summary>
public sealed record ResultPage<T>(IReadOnlyList<T> Content, int PageNumber, int PageSize, long? Total, bool Sorted)
{
    /// <summary>Whether another page follows; known without the total too</summary>
    public bool HasMore { get; init; }

    /// <summary>How many items the whole result has, for a request that asked for the total</summary>
    public long TotalElements => Total ?? throw new InvalidOperationException("The page was requested without the total");

    /// <summary>The same page with other items (same paging numbers)</summary>
    public ResultPage<TOther> Select<TOther>(Func<T, TOther> map) =>
        new(Content.Select(map).ToList(), PageNumber, PageSize, Total, Sorted) { HasMore = HasMore };
}

/// <summary>Builds <see cref="ResultPage{T}"/></summary>
public static class ResultPage
{
    /// <summary>
    /// A page of <paramref name="content"/>. For an unpaged request the queries pass <c>max(total, 20)</c> as
    /// <paramref name="pageSize"/>, as Komga's <c>PageRequest.of(0, max(total, 20))</c>.
    /// </summary>
    public static ResultPage<T> Create<T>(IReadOnlyList<T> content, int pageNumber, int pageSize, long totalElements, bool sorted) =>
        new(content, pageNumber, pageSize, totalElements, sorted) { HasMore = (pageNumber + 1L) * pageSize < totalElements };

    /// <summary>The whole result as the one page of an unpaged request</summary>
    public static ResultPage<T> Everything<T>(IReadOnlyList<T> content, bool sorted) =>
        Create(content, 0, Math.Max(content.Count, 20), content.Count, sorted);
}
