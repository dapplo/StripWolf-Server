using StripWolf.Formats.Panels;
using StripWolf.Server.Domain.Panels;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>PanelRepository</c> (the panels of book pages, docs/panels.md)</summary>
public interface IPanelRepository
{
    /// <summary>
    /// The pages of a book that have panels or that a person reviewed as having none, by page number (no access check: the caller
    /// checked the book)
    /// </summary>
    Task<IReadOnlyList<PagePanels>> GetBookPanelsAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Books of the library (READY, not in the trash) analyzed before panels were kept, at most <paramref name="limit"/>; the caller
    /// reads their ACBF panels or marks them as read
    /// </summary>
    Task<List<string>> ListBooksWithoutPanelsAsync(string libraryId, int limit, CancellationToken cancellationToken = default);

    /// <summary>How many books <see cref="ListBooksWithoutPanelsAsync"/> would list without a limit (for the progress)</summary>
    Task<int> CountBooksWithoutPanelsAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// A person's panels for one page (source EDITED, replacing what the page had); no panels and not reviewed removes the page's
    /// panels. <paramref name="fileName"/>: the page's archive entry when known, by which a new analysis finds a page whose image
    /// changed. Null when the book has no such page.
    /// </summary>
    Task<PagePanels?> SaveEditedPanelsAsync(string bookId, int number, bool reviewed, IReadOnlyList<Panel> panels, string fileName = "",
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the ACBF panels read from a book's file by page number (pages with a person's panels keep theirs) and marks its panels as
    /// read; an empty map only marks it
    /// </summary>
    Task SaveAcbfPanelsAsync(string bookId, IReadOnlyDictionary<int, IReadOnlyList<Panel>> panelsByPage, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets a page's type (canonical ComicInfo page types separated by spaces, null for none) and double-page flag as a person chose
    /// them in the panel editor; they win over ComicInfo's, also after a new analysis. The cover page (first FrontCover, else 1) before
    /// and after; not found when the book has no such page. <paramref name="fileName"/> as for <see cref="SaveEditedPanelsAsync"/>.
    /// </summary>
    Task<PageMetadataResult> SavePageTypeAsync(string bookId, int number, string? pageType, bool doublePage, string fileName = "",
        CancellationToken cancellationToken = default);

    /// <summary>The page types a person set for a book, by page number</summary>
    Task<IReadOnlyDictionary<int, (string? PageType, bool DoublePage)>> GetPageEditsAsync(string bookId, CancellationToken cancellationToken = default);
}
