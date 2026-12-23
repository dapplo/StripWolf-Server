namespace StripWolf.Formats.Metadata;

/// <summary>
/// ComicInfo's <c>ComicPageType</c> enumeration. A <c>Page</c>'s <c>Type</c> attribute may list several of them separated by
/// spaces (the schema's <c>xs:list</c>); <see cref="Normalize"/> turns such a value into the stored form.
/// </summary>
public static class ComicPageTypes
{
    public const string FrontCover = "FrontCover";
    public const string InnerCover = "InnerCover";
    public const string Roundup = "Roundup";
    public const string Story = "Story";
    public const string Advertisement = "Advertisement";
    public const string Editorial = "Editorial";
    public const string Letters = "Letters";
    public const string Preview = "Preview";
    public const string BackCover = "BackCover";
    public const string Other = "Other";
    public const string Deleted = "Deleted";

    /// <summary>All types in the schema's order.</summary>
    public static IReadOnlyList<string> All { get; } =
        [FrontCover, InnerCover, Roundup, Story, Advertisement, Editorial, Letters, Preview, BackCover, Other, Deleted];

    /// <summary>The canonical spelling of a type name (case-insensitive), or null when it is not a ComicInfo page type.</summary>
    public static string? Canonical(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        foreach (var type in All)
        {
            if (string.Equals(type, name, StringComparison.OrdinalIgnoreCase))
            {
                return type;
            }
        }

        return null;
    }

    /// <summary>
    /// Normalizes a <c>Type</c> attribute: entries separated by whitespace or commas, matched case-insensitively to the
    /// enumeration, unknown entries dropped, duplicates removed, in the order written; joined with single spaces.
    /// Null when nothing valid remains. The result is at most ~110 characters, whatever the input.
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var types = new List<string>(2);
        foreach (var part in value.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            if (Canonical(part) is { } type && !types.Contains(type))
            {
                types.Add(type);
            }
        }

        return types.Count == 0 ? null : string.Join(' ', types);
    }

    /// <summary>True when the normalized <paramref name="types"/> (space separated) contain <paramref name="type"/>.</summary>
    public static bool Contains(string? types, string type)
    {
        if (string.IsNullOrEmpty(types))
        {
            return false;
        }

        foreach (var part in types.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(part, type, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>What ComicInfo says about one page of a book (all optional).</summary>
/// <param name="Type">Normalized page types (see <see cref="ComicPageTypes.Normalize"/>), or null.</param>
/// <param name="DoublePage">The page is a double-page spread.</param>
/// <param name="Bookmark">Bookmark text, or null.</param>
/// <param name="Width">Declared width in pixels (1..<see cref="ComicInfoPages.MaxDimension"/>), or null.</param>
/// <param name="Height">Declared height in pixels (1..<see cref="ComicInfoPages.MaxDimension"/>), or null.</param>
public sealed record ComicInfoPageData(string? Type, bool DoublePage, string? Bookmark, int? Width, int? Height)
{
    /// <summary>Nothing known about the page.</summary>
    public static ComicInfoPageData Empty { get; } = new(null, false, null, null, null);

    /// <summary>True when nothing is known.</summary>
    public bool IsEmpty => Type is null && !DoublePage && Bookmark is null && Width is null && Height is null;
}

/// <summary>
/// Maps ComicInfo's <c>Pages</c> list onto the pages of a book. <c>Image</c> is the 0-based index into the archive's naturally
/// sorted image list, which is exactly the analyzer's page order: page number = Image + 1. The list is untrusted: Pages without
/// an Image, with an index outside the book or repeating an index already seen are ignored (the first one wins).
/// </summary>
public static class ComicInfoPages
{
    /// <summary>Declared dimensions above this are ignored (no real page is that large; the decoder refuses huge images anyway).</summary>
    public const int MaxDimension = 100_000;

    /// <summary>One entry per page (index = page number - 1); <see cref="ComicInfoPageData.Empty"/> where ComicInfo says nothing.</summary>
    public static ComicInfoPageData[] Map(int pageCount, ComicInfo? info)
    {
        var result = new ComicInfoPageData[Math.Max(0, pageCount)];
        Array.Fill(result, ComicInfoPageData.Empty);
        if (info is null || pageCount <= 0)
        {
            return result;
        }

        var seen = new bool[pageCount];
        foreach (var page in info.Pages)
        {
            if (page.Image is not { } index || index < 0 || index >= pageCount || seen[index])
            {
                continue;
            }

            seen[index] = true;
            result[index] = new ComicInfoPageData(
                ComicPageTypes.Normalize(page.Type),
                page.DoublePage,
                string.IsNullOrWhiteSpace(page.Bookmark) ? null : page.Bookmark.Trim(),
                Dimension(page.ImageWidth),
                Dimension(page.ImageHeight));
        }

        return result;
    }

    /// <summary>
    /// The 1-based number of the page a book's cover is made from: the first page typed FrontCover, else the first page that is not
    /// typed Deleted or Advertisement, else 1 (the first image).
    /// </summary>
    public static int CoverPage(IReadOnlyList<string?> pageTypes) => CoverPage(pageTypes, null);

    /// <summary>
    /// As <see cref="CoverPage(IReadOnlyList{string?})"/>, for a book with pages a reader skips: without a page typed FrontCover the
    /// cover is the first page a reader shows, so a scanner's credit page in front of the cover does not become the cover. A page
    /// typed FrontCover is the cover even when it is skipped: somebody said so.
    /// </summary>
    /// <param name="pageTypes">The ComicInfo types of each page in order (null where none is stated)</param>
    /// <param name="hiddenPages">1-based numbers of further pages a reader skips, such as those a server marks as skipped</param>
    public static int CoverPage(IReadOnlyList<string?> pageTypes, IReadOnlySet<int>? hiddenPages)
    {
        for (var i = 0; i < pageTypes.Count; i++)
        {
            if (ComicPageTypes.Contains(pageTypes[i], ComicPageTypes.FrontCover))
            {
                return i + 1;
            }
        }

        for (var i = 0; i < pageTypes.Count; i++)
        {
            if (hiddenPages?.Contains(i + 1) != true && !ComicPageTypes.Contains(pageTypes[i], ComicPageTypes.Deleted)
                && !ComicPageTypes.Contains(pageTypes[i], ComicPageTypes.Advertisement))
            {
                return i + 1;
            }
        }

        return 1;
    }

    private static int? Dimension(int? value) => value is > 0 and <= MaxDimension ? value : null;
}
