using StripWolf.Formats.Panels;
using StripWolf.Server.Domain.Panels;

namespace StripWolf.Server.Application.Panels;

/// <summary>The pages of a book as <see cref="IComicFiles.WritePanels"/> takes them: the checked pages' panels, null for the others</summary>
public static class PanelFilePages
{
    /// <param name="pages">The book's pages, in order</param>
    /// <param name="stored">Its stored panels (<see cref="IPanelRepository.GetBookPanelsAsync"/>)</param>
    /// <param name="edits">The page types a person set (<see cref="IPanelRepository.GetPageEditsAsync"/>)</param>
    /// <param name="entryName">The page's entry name in the CBZ that is written</param>
    public static List<PanelFilePage> Of(IReadOnlyList<BookPageInfo> pages, IReadOnlyList<PagePanels> stored,
        IReadOnlyDictionary<int, (string? PageType, bool DoublePage)> edits, Func<BookPageInfo, string> entryName)
    {
        var reviewed = stored.Where(page => page.Reviewed).ToDictionary(page => page.Number);
        return pages.Select(page => new PanelFilePage(entryName(page),
            reviewed.TryGetValue(page.Number, out var panels) ? panels.Panels : null, page.Width, page.Height,
            edits.TryGetValue(page.Number, out var edit) ? new StripWolf.Formats.Metadata.ComicInfoPageType(edit.PageType, edit.DoublePage) : null)).ToList();
    }
}
