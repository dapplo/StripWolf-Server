using StripWolf.Server.Domain.Panels;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>PanelRepository</c> (the panels of book pages, docs/panels.md)</summary>
public interface IPanelRepository
{
    /// <summary>The pages of a book that have panels, by page number (no access check: the caller checked the book)</summary>
    Task<IReadOnlyList<PagePanels>> GetBookPanelsAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Books of the library (READY, not in the trash) analyzed before panels were kept, at most <paramref name="limit"/>; the caller
    /// reads their ACBF panels or marks them as read
    /// </summary>
    Task<List<string>> ListBooksWithoutPanelsAsync(string libraryId, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the ACBF panels read from a book's file by page number (pages with a person's panels keep theirs) and marks its panels as
    /// read; an empty map only marks it
    /// </summary>
    Task SaveAcbfPanelsAsync(string bookId, IReadOnlyDictionary<int, IReadOnlyList<Panel>> panelsByPage, CancellationToken cancellationToken = default);
}
