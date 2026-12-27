using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

/// <summary>The reader's own bookmarks in a book (docs/stripwolf-api.md, "Page bookmarks"), kept in page order while it is read</summary>
public static class OwnBookmarks
{
    /// <summary>The list with this bookmark set (instead of the one its page had)</summary>
    public static IReadOnlyList<PageBookmarkDto> With(IReadOnlyList<PageBookmarkDto> bookmarks, PageBookmarkDto bookmark) =>
        [.. bookmarks.Where(b => b.Page != bookmark.Page).Append(bookmark).OrderBy(b => b.Page)];

    /// <summary>The list without the bookmark of this page</summary>
    public static IReadOnlyList<PageBookmarkDto> Without(IReadOnlyList<PageBookmarkDto> bookmarks, int page) => [.. bookmarks.Where(b => b.Page != page)];

    /// <summary>The bookmarked page among those on screen (two in double page mode), null when none is</summary>
    public static int? OnScreen(IReadOnlyList<PageBookmarkDto> bookmarks, IReadOnlyList<int> pages) =>
        bookmarks.FirstOrDefault(b => pages.Contains(b.Page))?.Page;
}
