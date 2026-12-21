using StripWolf.Formats.Panels;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain.Panels;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The panels of book pages (<c>page_panel</c>, docs/panels.md): read from the comic's ACBF document by the analysis (and for books
/// analyzed before by the panel task), in reading order, normalized to the page. Nothing here changes a file.
/// </summary>
public sealed class PanelRepository(Database database) : IPanelRepository
{
    public Task<IReadOnlyList<PagePanels>> GetBookPanelsAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync<IReadOnlyList<PagePanels>>(session =>
        {
            var command = session.Command("SELECT number, source, reviewed, panels FROM page_panel WHERE book_id = $b ORDER BY number");
            command.P("$b", bookId);
            var list = new List<PagePanels>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                // a page a person reviewed as having no panels (a text page) is listed with none
                var panels = PanelCodec.Decode(reader.GetString(3));
                var reviewed = reader.Bool(2);
                if (panels.Count > 0 || reviewed)
                {
                    list.Add(new PagePanels(reader.GetInt32(0), reader.GetString(1), reviewed, panels));
                }
            }
            return list;
        }, cancellationToken);
    }

    public Task<int> CountBooksWithoutPanelsAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT COUNT(*) FROM book b JOIN media md ON md.book_id = b.id
                WHERE b.library_id = $l AND b.deleted_date IS NULL AND md.status = 'READY' AND md.panels_read = 0
                """);
            command.P("$l", libraryId);
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }, cancellationToken);
    }

    public Task<List<string>> ListBooksWithoutPanelsAsync(string libraryId, int limit, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT b.id FROM book b JOIN media md ON md.book_id = b.id
                WHERE b.library_id = $l AND b.deleted_date IS NULL AND md.status = 'READY' AND md.panels_read = 0
                ORDER BY b.id LIMIT $n
                """);
            command.P("$l", libraryId).P("$n", limit);
            var list = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(reader.GetString(0));
            }
            return list;
        }, cancellationToken);
    }

    public Task<PagePanels?> SaveEditedPanelsAsync(string bookId, int number, bool reviewed, IReadOnlyList<Panel> panels, string fileName = "",
        CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session => PagePanelWrites.SaveEdited(session, bookId, number, reviewed, panels, fileName, session.Now()), cancellationToken);
    }

    public Task SaveAcbfPanelsAsync(string bookId, IReadOnlyDictionary<int, IReadOnlyList<Panel>> panelsByPage, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session => PagePanelWrites.SaveAcbf(session, bookId, panelsByPage, session.Now()), cancellationToken);
    }

    public Task<PageMetadataResult> SavePageTypeAsync(string bookId, int number, string? pageType, bool doublePage, string fileName = "",
        CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var before = ScanRepository.CoverPage(session, bookId);
            if (!PageEditWrites.Save(session, bookId, number, pageType, doublePage, fileName, session.Now()))
            {
                return new PageMetadataResult(false, before, before);
            }
            return new PageMetadataResult(true, before, ScanRepository.CoverPage(session, bookId));
        }, cancellationToken);
    }

    public Task<IReadOnlyDictionary<int, (string? PageType, bool DoublePage)>> GetPageEditsAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync<IReadOnlyDictionary<int, (string? PageType, bool DoublePage)>>(session => PageEditWrites.List(session, bookId), cancellationToken);
    }
}
