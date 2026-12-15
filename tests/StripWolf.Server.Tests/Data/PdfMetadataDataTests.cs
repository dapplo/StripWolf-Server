using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Tests.Data;

/// <summary>PDF document information fills only empty book fields, and a catalogue or an edit replaces it (docs/architecture.md, "PDF metadata")</summary>
public sealed class PdfMetadataDataTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    private static readonly BookMetadataInput FromPdf = new()
    {
        Title = "The PDF Title",
        Summary = "What the PDF says",
        Authors = [new Author("Pat Painter", "writer")],
        Tags = ["western"],
    };

    [Fact]
    public async Task Empty_fields_are_filled_and_a_changed_pdf_updates_them()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var bookId = (await db.BookIdsAsync((await db.AddSeriesAsync(library, "S", 5, "scan")).SeriesId))[0];

        Assert.Equal(["title", "summary", "authors", "tags"], await db.Scan.ApplyPdfMetadataAsync(bookId, FromPdf, null, Ct));
        var book = (await db.Books.GetAsync(bookId, "u", LibraryAccess.All, Ct))!.Metadata;
        Assert.Equal(("The PDF Title", "What the PDF says"), (book.Title, book.Summary));
        Assert.Equal([new BookAuthor("Pat Painter", "writer")], book.Authors.Select(a => new BookAuthor(a.Name, a.Role)));
        Assert.Equal(["western"], book.Tags);

        // the same PDF again changes nothing; a changed PDF replaces its own earlier values
        Assert.Empty((await db.Scan.ApplyPdfMetadataAsync(bookId, FromPdf, null, Ct))!);
        Assert.Equal(["title", "authors"], await db.Scan.ApplyPdfMetadataAsync(bookId, FromPdf with { Title = "Better", Authors = [new Author("Sam", "writer")] }, null, Ct));
        Assert.Equal("Better", (await db.Books.GetAsync(bookId, "u", LibraryAccess.All, Ct))!.Metadata.Title);
    }

    [Fact]
    public async Task Values_from_elsewhere_and_locks_stay()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var ids = await db.BookIdsAsync((await db.AddSeriesAsync(library, "S", 5, "a", "b")).SeriesId);
        await db.Scan.ApplyBookMetadataAsync(ids[0], new BookMetadataInput { Title = "From ComicInfo", Summary = "Kept", Authors = [new Author("Writer", "writer")], Tags = ["tag"] }, Ct);
        await db.Metadata.PatchBookAsync(ids[1], new BookMetadataUpdate { TitleLock = true, SummaryLock = true, AuthorsLock = true, TagsLock = true }, LibraryAccess.All, Ct);

        Assert.Empty((await db.Scan.ApplyPdfMetadataAsync(ids[0], FromPdf, null, Ct))!);
        Assert.Empty((await db.Scan.ApplyPdfMetadataAsync(ids[1], FromPdf, null, Ct))!);
        Assert.Equal("From ComicInfo", (await db.Books.GetAsync(ids[0], "u", LibraryAccess.All, Ct))!.Metadata.Title);
        Assert.Equal("b", (await db.Books.GetAsync(ids[1], "u", LibraryAccess.All, Ct))!.Metadata.Title);
        Assert.Null(await db.Scan.ApplyPdfMetadataAsync("missing", FromPdf, null, Ct));
    }

    [Fact]
    public async Task An_edit_makes_the_value_the_users()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var bookId = (await db.BookIdsAsync((await db.AddSeriesAsync(library, "S", 5, "scan")).SeriesId))[0];
        await db.Scan.ApplyPdfMetadataAsync(bookId, FromPdf, null, Ct);
        // the user confirms the PDF's title by saving it unchanged
        await db.Metadata.PatchBookAsync(bookId, new BookMetadataUpdate { Title = "The PDF Title" }, LibraryAccess.All, Ct);

        Assert.Equal(["authors"], await db.Scan.ApplyPdfMetadataAsync(bookId, FromPdf with { Title = "Other", Authors = [new Author("Sam", "writer")] }, null, Ct));
        Assert.Equal("The PDF Title", (await db.Books.GetAsync(bookId, "u", LibraryAccess.All, Ct))!.Metadata.Title);
    }

    [Fact]
    public async Task A_catalogue_replaces_what_the_pdf_filled()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var bookId = (await db.BookIdsAsync((await db.AddSeriesAsync(library, "S", 5, "scan")).SeriesId))[0];
        await db.Scan.ApplyBookMetadataAsync(bookId, new BookMetadataInput { Isbn = "9783551734012" }, Ct);
        await db.Scan.ApplyPdfMetadataAsync(bookId, FromPdf, null, Ct);

        var lookups = new IsbnLookupRepository(db.Database);
        var filled = await lookups.ApplyAsync(bookId, "9783551734012", new IsbnMetadataInput
        {
            Title = "Catalogue title",
            Summary = "Catalogue summary",
            Authors = [new Author("Catalogue Writer", "writer")],
        }, cancellationToken: Ct);
        Assert.Equal([IsbnLookupFields.Title, IsbnLookupFields.Summary, IsbnLookupFields.Authors], filled);
        var book = (await db.Books.GetAsync(bookId, "u", LibraryAccess.All, Ct))!.Metadata;
        Assert.Equal(("Catalogue title", "Catalogue summary", "Catalogue Writer"), (book.Title, book.Summary, book.Authors.Single().Name));

        // and the PDF does not take them back on the next analysis
        Assert.Empty((await db.Scan.ApplyPdfMetadataAsync(bookId, FromPdf, null, Ct))!);
        Assert.Equal("Catalogue title", (await db.Books.GetAsync(bookId, "u", LibraryAccess.All, Ct))!.Metadata.Title);
    }

    private sealed record BookAuthor(string Name, string Role);
}
