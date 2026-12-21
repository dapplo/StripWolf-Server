using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Domain;
using StripWolf.Server.Files.Archives;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Persistence.Sql;
using StripWolf.Server.Persistence;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Data;

/// <summary>The small rows of <c>media_page</c> (docs/architecture.md, "Page rows")</summary>
public class PageRowTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<List<string>> RowsAsync(Database database) => database.ReadAsync(session =>
    {
        var command = session.Command("""
            SELECT b.name || '|' || p.number || '|' || COALESCE(p.file_name, '-') || '|' || p.media_type || '|' || COALESCE(p.crc32, '-') || '|' || p.file_hash
                || '|' || COALESCE(p.page_type, '-') || '|' || p.double_page || '|' || COALESCE(p.bookmark, '-')
            FROM media_page p JOIN book b ON b.book_key = p.book_key ORDER BY b.name, p.number
            """);
        using var reader = command.ExecuteReader();
        var list = new List<string>();
        while (reader.Read())
        {
            list.Add(reader.GetString(0));
        }
        return list;
    }, Ct);

    private static MediaPageInput Page(string name, uint? crc, string type = "image/jpeg") => new(name, type, 300, 450, 5000, Crc32: crc);

    [Fact]
    public async Task Only_the_names_the_checksums_cannot_replace_are_stored()
    {
        await using var db = await TestDatabase.CreateAsync();
        var ids = (await db.AddSeriesAsync(await db.AddLibraryAsync(), "Saga", 1, "A", "B")).BooksAdded.ToList();
        await db.Scan.SaveAnalysisAsync(ids[0], new MediaAnalysis("READY", "application/zip", "",
            [Page("1.jpg", 1), Page("2.webp", 2, "image/webp"), Page("blank a.jpg", 3), Page("blank b.jpg", 3), Page("5.tga", 5, "image/x-tga")]), Ct);
        await db.Scan.SaveAnalysisAsync(ids[1], new MediaAnalysis("READY", "application/x-tar", "", [Page("1.jpg", null), Page("", null)]), Ct);

        Assert.Equal(
        [
            "A|1|-|0|1||-|0|-", "A|2|-|1|2||-|0|-", "A|3|blank a.jpg|0|3||-|0|-", "A|4|blank b.jpg|0|3||-|0|-", "A|5|-|image/x-tga|5||-|0|-",
            "B|1|1.jpg|0|-||-|0|-", "B|2|-|0|-||-|0|-",
        ], await RowsAsync(db.Database));
        var pages = (await db.Books.GetPageInfosAsync(ids[0], LibraryAccess.All, Ct))!;
        Assert.Equal(["image/jpeg", "image/webp", "image/jpeg", "image/jpeg", "image/x-tga"], pages.Select(page => page.MediaType));
        Assert.Equal([1u, 2u, 3u, 3u, 5u], pages.Select(page => page.Crc32));

        // a deleted book takes its pages with it
        await db.Database.WriteAsync(session => session.Command($"DELETE FROM book WHERE id = '{ids[0]}'").ExecuteNonQuery(), Ct);
        Assert.Equal(2, (await RowsAsync(db.Database)).Count);
    }

    [Fact]
    public async Task A_database_with_the_old_page_table_is_rewritten_once()
    {
        var folder = Path.Combine(Path.GetTempPath(), "stripwolf-tests", Guid.NewGuid().ToString("N"));
        var options = new DatabaseOptions { DataPath = folder };
        string first;
        await using (var database = await Database.OpenAsync(options, Ct))
        {
            var library = await new LibraryRepository(database).CreateAsync(new LibraryCreation { Name = "Comics", Root = "/data" }, Ct);
            var time = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var added = (await new ScanRepository(database).ScanSeriesAsync(library.Id, new ScannedSeries("/data/Saga", "Saga", time),
                [new ScannedBook("/data/Saga/A.cbz", "A", 1000, time), new ScannedBook("/data/Saga/B.pdf", "B", 1000, time), new ScannedBook("/data/Saga/C.cbt", "C", 1000, time)], Ct))
                .BooksAdded.ToList();
            first = added[0];
            // the page table as pre-releases before had it
            await database.WriteAsync(session =>
            {
                session.Exec($"""
                    DROP TABLE media_page;
                    DROP INDEX ix_book_key;
                    ALTER TABLE book DROP COLUMN book_key;
                    CREATE TABLE media_page (
                        book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE, number INTEGER NOT NULL, file_name TEXT NOT NULL,
                        media_type TEXT NOT NULL, width INTEGER NULL, height INTEGER NULL, file_size INTEGER NULL, file_hash TEXT NOT NULL DEFAULT '',
                        crc32 INTEGER NULL, page_type TEXT NULL, double_page INTEGER NOT NULL DEFAULT 0, bookmark TEXT NULL,
                        PRIMARY KEY (book_id, number)) WITHOUT ROWID;
                    CREATE INDEX ix_media_page_typed ON media_page (book_id) WHERE page_type IS NOT NULL;
                    CREATE INDEX ix_media_page_crc ON media_page (crc32, file_size, book_id) WHERE crc32 IS NOT NULL;
                    CREATE INDEX ix_media_page_hash ON media_page (file_hash) WHERE file_hash <> '';
                    INSERT INTO media_page VALUES
                        ('{added[0]}', 1, 'x/1.jpg', 'image/jpeg', 300, 450, 5000, 'abc', 1, 'FrontCover', 0, 'Cover'),
                        ('{added[0]}', 2, 'x/2.png', 'image/png', 600, 450, 5000, '', 2, NULL, 1, NULL),
                        ('{added[0]}', 3, 'x/3.tga', 'image/x-tga', NULL, NULL, 5000, '', 9, NULL, 0, NULL),
                        ('{added[0]}', 4, 'x/4.jpg', 'image/jpeg', NULL, NULL, 5000, '', 9, NULL, 0, NULL),
                        ('{added[1]}', 1, '', 'image/jpeg', 300, 450, 0, '', NULL, NULL, 0, NULL),
                        ('{added[2]}', 1, '1.webp', 'image/webp', 300, 450, 7000, '', NULL, NULL, 0, NULL);
                    """);
                return true;
            }, Ct);
        }
        string[] expected =
        [
            "A|1|-|0|1|abc|FrontCover|0|Cover", "A|2|-|2|2||-|1|-", "A|3|x/3.tga|image/x-tga|9||-|0|-", "A|4|x/4.jpg|0|9||-|0|-",
            "B|1|-|0|-||-|0|-", "C|1|1.webp|1|-||-|0|-",
        ];
        for (var open = 0; open < 2; open++)
        {
            await using var database = await Database.OpenAsync(options, Ct);
            Assert.Equal(expected, await RowsAsync(database));
            Assert.Equal(0L, await database.ReadAsync(session => (long)session.Command(
                "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('media_page_old', 'ix_media_page_crc')").ExecuteScalar()!, Ct));
            // a book found afterwards gets the next key
            var library = (await new LibraryRepository(database).ListAsync(LibraryAccess.All, Ct)).Single();
            var time = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            await new ScanRepository(database).ScanSeriesAsync(library.Id, new ScannedSeries("/data/New " + open, "New " + open, time),
                [new ScannedBook($"/data/New {open}/N.cbz", "N" + open, 1000, time)], Ct);
            Assert.Equal(open + 4L, await database.ReadAsync(session => (long)session.Command("SELECT MAX(book_key) FROM book").ExecuteScalar()!, Ct));
            Assert.Equal(4, (await new BookRepository(database).GetPageInfosAsync(first, LibraryAccess.All, Ct))!.Count);
        }
        Directory.Delete(folder, true);
    }

    [Fact]
    public void A_page_is_found_by_its_checksum_whatever_the_order()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".cbz");
        try
        {
            byte[] one = [1, 2, 3], two = [4, 5, 6], three = [7, 8, 9];
            CoreTestFiles.WriteZip(path, [("b.jpg", one), ("copy.txt", two), ("a.jpg", two), ("c.jpg", three)]);
            using var archive = BookArchive.Open(path, ArchiveLimits.Default, BookFormat.Cbz);
            BookPageInfo Info(int number, byte[] bytes, string name = "") =>
                new(number, name, "image/jpeg", null, null, bytes.Length, Crc32: System.IO.Hashing.Crc32.HashToUInt32(bytes));

            Assert.Equal("b.jpg", PageEntryFinder.Find(archive, Info(1, one), 3)?.Name);
            Assert.Equal("a.jpg", PageEntryFinder.Find(archive, Info(3, two), 3)?.Name);
            Assert.Equal("c.jpg", PageEntryFinder.Find(archive, Info(1, one, "c.jpg"), 3)?.Name);
            // the file was changed after its analysis: the page at the same place, unless the number of pages changed too
            Assert.Equal("b.jpg", PageEntryFinder.Find(archive, Info(2, [0, 0, 0]), 3)?.Name);
            Assert.Null(PageEntryFinder.Find(archive, Info(2, [0, 0, 0]), 4));
            Assert.Null(PageEntryFinder.Find(archive, new BookPageInfo(1, "", "image/jpeg", null, null, 3), 3));
            Assert.Equal(["b.jpg", "a.jpg"], PageEntryFinder.Name(archive, [Info(1, one), Info(2, two)], 3).Select(page => page.FileName));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Every_media_type_code_reads_back()
    {
        Assert.Equal(PageSql.MediaTypes.Length, PageSql.MediaTypes.Distinct().Count());
        Assert.Equal(0, PageSql.MediaTypeValue("image/jpeg"));
        Assert.Equal("image/x-tga", PageSql.MediaTypeValue("image/x-tga"));
    }
}
