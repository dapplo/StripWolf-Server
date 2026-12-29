using System.Globalization;

namespace StripWolf.Server.Domain;

/// <summary>One sort criterion: a Komga sort property (e.g. <c>metadata.titleSort</c>) and its direction</summary>
public readonly record struct SortOrder(string Property, bool Descending = false)
{
    public static SortOrder Asc(string property) => new(property);

    public static SortOrder Desc(string property) => new(property, true);
}

/// <summary>
/// A page request with Spring Data semantics: 0-based <see cref="Page"/>, <see cref="Size"/>, sort orders, or unpaged.
/// Parse query parameters with <see cref="FromQuery"/>.
/// </summary>
public sealed record PageRequest(int Page, int Size, IReadOnlyList<SortOrder> Sort, bool Unpaged = false)
{
    /// <summary>
    /// Whether the result needs the number of all items (<see cref="ResultPage{T}.Total"/>). Counting reads every item the query finds,
    /// so a list that only loads more asks without it. The short lists of one user (on deck, keep reading, want to read) always count.
    /// </summary>
    public bool WithTotal { get; init; } = true;

    /// <summary>Spring's default page size</summary>
    public const int DefaultSize = 20;

    /// <summary>Spring's default maximum page size (larger values are capped)</summary>
    public const int MaxSize = 2000;

    public static PageRequest Of(int page, int size, params SortOrder[] sort) => new(Math.Max(page, 0), size < 1 ? DefaultSize : Math.Min(size, MaxSize), sort);

    public static PageRequest UnpagedSorted(params SortOrder[] sort) => new(0, MaxSize, sort, true);

    /// <summary>
    /// From query parameters as Spring's <c>PageableHandlerMethodArgumentResolver</c>: invalid or negative <c>page</c> is 0,
    /// invalid or &lt; 1 <c>size</c> is 20, larger than 2000 is 2000; <c>sort</c> values are <c>prop[,prop...][,asc|desc]</c>.
    /// </summary>
    public static PageRequest FromQuery(string? page, string? size, IEnumerable<string?>? sort, bool unpaged = false)
    {
        var p = int.TryParse(page, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pv) && pv > 0 ? pv : 0;
        var s = int.TryParse(size, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sv) && sv >= 1 ? Math.Min(sv, MaxSize) : DefaultSize;
        return new PageRequest(p, s, ParseSort(sort), unpaged);
    }

    /// <summary>Parses Spring sort parameters: <c>name</c>, <c>name,desc</c>, <c>a,b,asc</c>, with an optional trailing <c>ignorecase</c></summary>
    public static IReadOnlyList<SortOrder> ParseSort(IEnumerable<string?>? values)
    {
        var orders = new List<SortOrder>();
        if (values is null)
        {
            return orders;
        }
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }
            var parts = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var count = parts.Length;
            if (count > 0 && parts[count - 1].Equals("ignorecase", StringComparison.OrdinalIgnoreCase))
            {
                count--;
            }
            var descending = false;
            if (count > 1)
            {
                if (parts[count - 1].Equals("desc", StringComparison.OrdinalIgnoreCase))
                {
                    descending = true;
                    count--;
                }
                else if (parts[count - 1].Equals("asc", StringComparison.OrdinalIgnoreCase))
                {
                    count--;
                }
            }
            for (var i = 0; i < count && orders.Count < 16; i++)
            {
                if (parts[i].Length <= 64)
                {
                    orders.Add(new SortOrder(parts[i], descending));
                }
            }
        }
        return orders;
    }

    /// <summary>The same request with a different sort</summary>
    public PageRequest WithSort(params SortOrder[] sort) => this with { Sort = sort };

    /// <summary>The same request, sorted by <paramref name="sort"/> only when it has no sort of its own</summary>
    public PageRequest WithDefaultSort(params SortOrder[] sort) => Sort.Count == 0 ? this with { Sort = sort } : this;
}
