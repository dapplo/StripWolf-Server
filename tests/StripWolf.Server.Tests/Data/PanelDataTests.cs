using StripWolf.Formats.Panels;
using System.Text;
using StripWolf.Server.Domain;
using StripWolf.Server.Domain.Panels;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Tests.Data;

/// <summary>The panels of book pages in the database (docs/panels.md): stored by the analysis, kept across re-analysis, searchable</summary>
public sealed class PanelDataTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    private static readonly IReadOnlyList<Panel> Two = [new Panel(0, 0, 1, 0.5), new Panel(0, 0.5, 1, 0.5)];

    private static readonly IReadOnlyList<Panel> One = [new Panel(0.1, 0.1, 0.8, 0.8)];

    private static MediaAnalysis Analysis(params MediaPageInput[] pages) => new("READY", "application/zip", "", pages);

    private static MediaPageInput Page(string name, uint crc, IReadOnlyList<Panel>? panels = null) =>
        new(name, "image/jpeg", 300, 450, 5000 + crc, Crc32: crc, AcbfPanels: panels);

    private static async Task<List<string>> NamesAsync(TestDatabase db, string condition)
    {
        var request = SearchRequestParser.Parse(Encoding.UTF8.GetBytes("{\"condition\":" + condition + "}"), SearchTarget.Book);
        var page = await db.Books.SearchAsync(request, "u", LibraryAccess.All, PageRequest.Of(0, 100), Ct);
        return page.Content.Select(b => b.Name).Order(StringComparer.Ordinal).ToList();
    }

    private static Task InsertAsync(TestDatabase db, string bookId, int number, string source, bool reviewed, uint crc, string fileName) =>
        db.Database.WriteAsync(session =>
        {
            var command = session.Command("""
                INSERT INTO page_panel (book_id, number, source, reviewed, panels, panel_count, file_name, crc32, file_size, last_modified_date)
                VALUES ($b, $n, $s, $r, '0.2,0.2,0.3,0.3', 1, $f, $c, $size, '2026-12-15T00:00:00Z')
                """);
            command.Parameters.AddWithValue("$b", bookId);
            command.Parameters.AddWithValue("$n", number);
            command.Parameters.AddWithValue("$s", source);
            command.Parameters.AddWithValue("$r", reviewed);
            command.Parameters.AddWithValue("$f", fileName);
            command.Parameters.AddWithValue("$c", (long)crc);
            command.Parameters.AddWithValue("$size", 5000L + crc);
            command.ExecuteNonQuery();
        }, Ct);

    [Fact]
    public async Task The_analysis_stores_acbf_panels_and_the_search_finds_books_by_their_panels()
    {
        await using var db = await TestDatabase.CreateAsync();
        var panels = new PanelRepository(db.Database);
        var library = await db.AddLibraryAsync();
        var ids = (await db.AddSeriesAsync(library, "Mixed", 2, "Complete", "Half", "Detected", "Nothing")).BooksAdded.ToList();

        await db.Scan.SaveAnalysisAsync(ids[0], Analysis(Page("a.jpg", 1, Two), Page("b.jpg", 2, One)), Ct);
        await db.Scan.SaveAnalysisAsync(ids[1], Analysis(Page("a.jpg", 3, One), Page("b.jpg", 4)), Ct);
        await InsertAsync(db, ids[2], 1, PanelSources.Detected, false, 5001, "page001.jpg");

        var stored = await panels.GetBookPanelsAsync(ids[0], Ct);
        Assert.Equal([1, 2], stored.Select(page => page.Number));
        Assert.All(stored, page => Assert.Equal(PanelSources.Acbf, page.Source));
        Assert.All(stored, page => Assert.True(page.Reviewed));
        Assert.Equal(Two, stored[0].Panels);
        Assert.Equal([1], (await panels.GetBookPanelsAsync(ids[1], Ct)).Select(page => page.Number));
        Assert.Empty(await panels.GetBookPanelsAsync(ids[3], Ct));

        Assert.Equal(["Complete", "Half"], await NamesAsync(db, """{"panels":{"operator":"is","value":"ACBF"}}"""));
        Assert.Equal(["Complete", "Half"], await NamesAsync(db, """{"panels":{"operator":"is","value":"reviewed"}}"""));
        Assert.Equal(["Complete"], await NamesAsync(db, """{"panels":{"operator":"is","value":"COMPLETE"}}"""));
        Assert.Equal(["Detected"], await NamesAsync(db, """{"panels":{"operator":"is","value":"DETECTED"}}"""));
        Assert.Equal(["Nothing"], await NamesAsync(db, """{"panels":{"operator":"is","value":"NONE"}}"""));
        Assert.Equal(["Detected", "Half", "Nothing"], await NamesAsync(db, """{"panels":{"operator":"isNot","value":"COMPLETE"}}"""));
    }

    [Fact]
    public async Task A_persons_panels_follow_their_page_through_a_new_analysis_and_beat_the_file()
    {
        await using var db = await TestDatabase.CreateAsync();
        var panels = new PanelRepository(db.Database);
        var library = await db.AddLibraryAsync();
        var bookId = (await db.AddSeriesAsync(library, "Series", 2, "Book")).BooksAdded.Single();
        await db.Scan.SaveAnalysisAsync(bookId, Analysis(Page("a.jpg", 1, Two), Page("b.jpg", 2), Page("c.jpg", 3)), Ct);
        // a person corrected page 1 and drew page 2
        await db.Database.WriteAsync(session => session.Exec("DELETE FROM page_panel"), Ct);
        await InsertAsync(db, bookId, 1, PanelSources.Edited, true, 1, "a.jpg");
        await InsertAsync(db, bookId, 2, PanelSources.Edited, true, 2, "b.jpg");

        // re-packed: page a.jpg is now the second, renamed; b.jpg changed (other checksum, same name); c.jpg got ACBF frames
        await db.Scan.SaveAnalysisAsync(bookId, Analysis(Page("0.jpg", 9), Page("x.jpg", 1, One), Page("b.jpg", 7), Page("c.jpg", 3, Two)), Ct);

        var stored = await panels.GetBookPanelsAsync(bookId, Ct);
        Assert.Equal([(2, PanelSources.Edited), (3, PanelSources.Edited), (4, PanelSources.Acbf)], stored.Select(page => (page.Number, page.Source)));
        Assert.Equal([new Panel(0.2, 0.2, 0.3, 0.3)], stored[0].Panels);

        // the panel task's write keeps the person's panels too
        await panels.SaveAcbfPanelsAsync(bookId, new Dictionary<int, IReadOnlyList<Panel>> { [1] = One, [2] = Two, [9] = Two }, Ct);
        stored = await panels.GetBookPanelsAsync(bookId, Ct);
        Assert.Equal([(1, PanelSources.Acbf), (2, PanelSources.Edited), (3, PanelSources.Edited), (4, PanelSources.Acbf)], stored.Select(page => (page.Number, page.Source)));
        Assert.Equal(One, stored[0].Panels);
    }

    [Fact]
    public async Task Books_analyzed_before_panels_were_kept_are_listed_until_read()
    {
        await using var db = await TestDatabase.CreateAsync();
        var panels = new PanelRepository(db.Database);
        var library = await db.AddLibraryAsync();
        var ids = (await db.AddSeriesAsync(library, "Series", 2, "One", "Two")).BooksAdded.ToList();
        Assert.Empty(await panels.ListBooksWithoutPanelsAsync(library.Id, 10, Ct));

        await db.Database.WriteAsync(session => session.Exec("UPDATE media SET panels_read = 0"), Ct);
        Assert.Equal(ids.Order(StringComparer.Ordinal), await panels.ListBooksWithoutPanelsAsync(library.Id, 10, Ct));
        Assert.Single(await panels.ListBooksWithoutPanelsAsync(library.Id, 1, Ct));

        await panels.SaveAcbfPanelsAsync(ids[0], new Dictionary<int, IReadOnlyList<Panel>>(), Ct);
        Assert.Equal([ids[1]], await panels.ListBooksWithoutPanelsAsync(library.Id, 10, Ct));
        Assert.Empty(await panels.GetBookPanelsAsync(ids[0], Ct));
    }
}
