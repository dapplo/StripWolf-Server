using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Formats.Catalogues;

namespace StripWolf.Server.Tests.Data;

/// <summary>Rules of filling a book from a catalogue record (docs/isbn-lookup.md)</summary>
public class IsbnLookupDataTests
{
    [Theory]
    [InlineData("Die Legende der Drachenritter", "Drachenritter", true)]
    [InlineData("Die Legende der Drachenritter", "Die Legende der Drachenritter", true)]
    [InlineData("Spirou & Fantasio", "spirou & fantasio", true)]
    [InlineData("Die große Asterix-Comic-Kollektion", "Asterix", false)]
    [InlineData("Asterix", "Asterix der Gallier", false)]
    [InlineData("Thorgal", "Die Welten von Thorgal", false)]
    [InlineData("Hachette Comic-Kollektion", "Thorgal", false)]
    [InlineData(null, "Thorgal", false)]
    [InlineData("XO", "XO", true)]
    [InlineData("XO", "XOR", false)]
    public void Catalogue_series_must_match_the_book_series(string? catalogue, string series, bool same) =>
        Assert.Equal(same, BookRecordMerge.SameSeries(catalogue, series));

    [Fact]
    public async Task A_lookup_fills_the_books_publisher_also_when_the_series_has_another()
    {
        await using var db = await TestDatabase.CreateAsync();
        var series = await db.AddSeriesAsync(await db.AddLibraryAsync(), "Storm", 10, "Storm 01", "Storm 02");
        var ids = await db.BookIdsAsync(series.SeriesId);
        await db.Scan.ApplySeriesMetadataAsync(series.SeriesId, new() { Publisher = "Oberon" }, TestDatabase.Ct);
        var lookups = new IsbnLookupRepository(db.Database);
        await db.Scan.ApplyBookMetadataAsync(ids[1], new() { Isbn = "9782203001015" }, TestDatabase.Ct);
        var input = new IsbnMetadataInput { Publisher = "Don Lawrence Collection", FieldSources = new Dictionary<string, string> { ["publisher"] = "KB" } };

        Assert.Equal(["publisher"], await lookups.ApplyAsync(ids[1], "9782203001015", input, cancellationToken: TestDatabase.Ct));
        Assert.Equal("Don Lawrence Collection", (await db.Books.GetAsync(ids[1], "u", LibraryAccess.All, TestDatabase.Ct))!.Metadata.Publisher);
        Assert.Equal("Oberon", (await db.Series.GetAsync(series.SeriesId, "u", LibraryAccess.All, TestDatabase.Ct))!.Metadata.Publisher);
        // filled once: the next lookup has nothing to add
        Assert.Empty((await lookups.ApplyAsync(ids[1], "9782203001015", input with { Publisher = "Other" }, cancellationToken: TestDatabase.Ct))!);
    }

    /// <summary>A database from before books had their own publisher gets it from the kept catalogue answers, and clean names</summary>
    [Fact]
    public async Task An_older_database_gets_publishers_and_clean_names()
    {
        await using var db = await TestDatabase.CreateAsync();
        var series = await db.AddSeriesAsync(await db.AddLibraryAsync(), "Gaston", 10, "Gaston 01", "Gaston 02");
        var ids = await db.BookIdsAsync(series.SeriesId);
        foreach (var id in ids)
        {
            await db.Scan.ApplyBookMetadataAsync(id, new() { Authors = [new("... Franquin", "writer"), new("Franquin", "writer"), new("Bruno (strips) Marchand", "penciller")] }, TestDatabase.Ct);
        }
        await db.Metadata.PatchBookAsync(ids[1], new BookMetadataUpdate { AuthorsLock = true }, LibraryAccess.All, TestDatabase.Ct);
        await db.Database.WriteAsync(session =>
        {
            session.Exec($$"""
                ALTER TABLE book_metadata DROP COLUMN publisher;
                ALTER TABLE book_metadata DROP COLUMN publisher_lock;
                INSERT INTO book_isbn_lookup (book_id, isbn, result, fields, looked_up_date) VALUES ('{{ids[0]}}', '9782203001015', 'APPLIED', '', '2026-12-24');
                INSERT INTO isbn_lookup (isbn, source, result, record, looked_up_date) VALUES
                    ('9782203001015', 'GOOGLEBOOKS', 'FOUND', '{"publisher":"Google says"}', '2026-12-24'),
                    ('9782203001015', 'KB', 'FOUND', '{"publisher":"Dupuis"}', '2026-12-24');
                """);
            StripWolf.Server.Persistence.Migrations.M0001Initial.PatchPreRelease(session);
        }, TestDatabase.Ct);

        var first = (await db.Books.GetAsync(ids[0], "u", LibraryAccess.All, TestDatabase.Ct))!.Metadata;
        Assert.Equal("Dupuis", first.Publisher);
        Assert.Equal([new Author("Franquin", "writer"), new Author("Bruno Marchand", "penciller")], first.Authors);
        var second = (await db.Books.GetAsync(ids[1], "u", LibraryAccess.All, TestDatabase.Ct))!.Metadata;
        Assert.Equal("", second.Publisher);
        Assert.Equal("... Franquin", second.Authors[0].Name);
    }

    [Theory]
    [InlineData("title:KB,authors:KB,links:KB", "", "title:KB,authors:KB,links:KB")]
    [InlineData("title:KB,links:KB", "summary:OPENLIBRARY,links:KB+OPENLIBRARY", "title:KB,summary:OPENLIBRARY,links:KB+OPENLIBRARY")]
    [InlineData("", "title:DNB", "title:DNB")]
    public void A_new_lookup_keeps_where_earlier_values_came_from(string earlier, string now, string expected) =>
        Assert.Equal(expected, IsbnLookupRepository.MergeFields(earlier, now));
}
