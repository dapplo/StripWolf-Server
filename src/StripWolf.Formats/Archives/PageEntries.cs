using StripWolf.Formats.Images;
using StripWolf.Formats.Sorting;

namespace StripWolf.Formats.Archives;

/// <summary>
/// Which entries of a comic archive are its pages, and their order: the rule the server and the app share, so both count the same pages
/// and page numbers (read progress, bookmarks, thumbnails) mean the same page everywhere.
/// <list type="number">
/// <item>Junk is never a page: anything in a <c>__MACOSX</c> folder, dot-files and anything in a dot-folder (the <c>._page01.jpg</c>
/// AppleDouble files macOS puts next to every page, <c>.thumbnails/</c>).</item>
/// <item>A page candidate has a page image extension (<see cref="PageMediaTypes.IsImageFileName"/>, case-insensitive) or no
/// extension at all (<see cref="IsCandidate"/>).</item>
/// <item>A candidate is a page when its first bytes are an image (<see cref="PageMediaTypes.Sniff"/>; the server also asks ImageSharp
/// about rare formats such as TGA): an entry named <c>.jpg</c> that holds no image is no page, an image without an extension is one.
/// A reader that cannot look at the bytes uses <see cref="IsPageByName"/>, which differs only for such broken or nameless entries.</item>
/// <item>Pages are ordered by <see cref="NaturalPathComparer"/> (<see cref="Order(List{string})"/>).</item>
/// </list>
/// An ACBF document's page order, when the comic has one, comes on top of this (<c>AcbfPages.Order</c>).
/// </summary>
public static class PageEntries
{
    /// <summary>True when an entry is junk that is never a page (nor ComicInfo.xml or ACBF): in a <c>__MACOSX</c> folder, a dot-file or in a dot-folder</summary>
    public static bool IsJunk(string name)
    {
        foreach (var segment in name.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment.StartsWith('.') || segment.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when an entry may be a page and its first bytes decide: no junk, and a page image extension or no extension</summary>
    public static bool IsCandidate(string name) =>
        !IsJunk(name) && (PageMediaTypes.IsImageFileName(name) || !Path.HasExtension(name.AsSpan(name.AsSpan().LastIndexOfAny('/', '\\') + 1)));

    /// <summary>True when an entry is a page judging by its name alone: no junk and a page image extension</summary>
    public static bool IsPageByName(string name) => !IsJunk(name) && PageMediaTypes.IsImageFileName(name);

    /// <summary>True when a <see cref="IsCandidate">candidate</see> is a page: its first bytes (<see cref="PageMediaTypes.SniffHeaderSize"/> are enough) are an image</summary>
    public static bool IsPage(string name, ReadOnlySpan<byte> header) => IsCandidate(name) && PageMediaTypes.Sniff(header) is not null;

    /// <summary>Sorts page names into page order (in place) and returns the list</summary>
    public static List<string> Order(List<string> pages)
    {
        pages.Sort(NaturalPathComparer.Instance);
        return pages;
    }

    /// <summary>The pages among <paramref name="names"/> by name (<see cref="IsPageByName"/>), in page order</summary>
    public static List<string> PagesByName(IEnumerable<string> names) => Order(names.Where(IsPageByName).ToList());
}
