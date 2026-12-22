using StripWolf.Server.Domain;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Migrations;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Tests.Data;

public sealed class DatabaseTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    [Fact]
    public async Task Migrations_are_idempotent_and_recorded()
    {
        var folder = Path.Combine(Path.GetTempPath(), "stripwolf-tests", Guid.NewGuid().ToString("N"));
        try
        {
            string libraryId;
            await using (var first = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct))
            {
                Assert.Equal(MigrationRunner.All[^1].Version, first.SchemaVersion);
                libraryId = (await new StripWolf.Server.Persistence.Repositories.LibraryRepository(first)
                    .CreateAsync(new() { Name = "Comics", Root = "/c" }, Ct)).Id;
            }
            // reopening applies nothing again and keeps the data
            await using var second = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            Assert.Equal(MigrationRunner.All[^1].Version, second.SchemaVersion);
            var rows = await second.ReadAsync(s => s.Command("SELECT COUNT(*) FROM schema_version").ScalarLong(), Ct);
            Assert.Equal(MigrationRunner.All.Count, rows);
            var library = await new StripWolf.Server.Persistence.Repositories.LibraryRepository(second).GetAsync(libraryId, LibraryAccess.All, Ct);
            Assert.NotNull(library);

            // a pre-release database made before the conversion history existed gets the table when it is opened
            await second.WriteAsync(session => session.Exec("DROP TABLE conversion_history"), Ct);
            await second.DisposeAsync();
            await using var third = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            var history = new StripWolf.Server.Persistence.Repositories.ConversionHistoryRepository(third);
            await history.AddAsync(new(0, default, "b1", "Saga 1", libraryId, "PDF", "SCAN", "CACHE", null, 3, 10, 1.25, null), Ct);
            var page = await history.ListAsync([libraryId], null, 10, Ct);
            Assert.Equal("Saga 1", Assert.Single(page.Content).BookName);
            Assert.Empty((await history.ListAsync(["other"], null, 10, Ct)).Content);

            // a pre-release database from before the write folder: the new columns are added, the old conversion column is let be
            await third.WriteAsync(session => session.Exec("""
                ALTER TABLE library DROP COLUMN write_path;
                DROP INDEX ix_book_converted_file; ALTER TABLE book DROP COLUMN converted_file;
                ALTER TABLE book ADD COLUMN converted_from_book_id TEXT NULL;
                """), Ct);
            await third.DisposeAsync();
            await using var fourth = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            var libraries = new StripWolf.Server.Persistence.Repositories.LibraryRepository(fourth);
            await libraries.UpdateAsync(libraryId, new() { WritePath = new("/extra") }, Ct);
            Assert.Equal("/extra", (await libraries.GetAsync(libraryId, LibraryAccess.All, Ct))!.WritePath);

            // ... and so does one made before the OCR search existed: its table and the library option (off)
            await fourth.WriteAsync(session => session.Exec("DROP TABLE book_ocr; ALTER TABLE library DROP COLUMN import_ocr_isbn;"), Ct);
            await fourth.DisposeAsync();
            await using var fifth = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            libraries = new StripWolf.Server.Persistence.Repositories.LibraryRepository(fifth);
            Assert.False((await libraries.GetAsync(libraryId, LibraryAccess.All, Ct))!.ImportOcrIsbn);
            await libraries.UpdateAsync(libraryId, new() { ImportOcrIsbn = true }, Ct);
            Assert.True((await libraries.GetAsync(libraryId, LibraryAccess.All, Ct))!.ImportOcrIsbn);
            Assert.Empty(await new StripWolf.Server.Persistence.Repositories.OcrRepository(fifth).ListPendingAsync(libraryId, 1, 1, Ct));

            // ... and an import folder set before it had a list of files to clean up gets the default list
            var imports = new StripWolf.Server.Persistence.Repositories.ImportRepository(fifth);
            await imports.SaveFolderAsync(libraryId, "/import", "ASK", [".nfo"], Ct);
            Assert.Equal([".nfo"], (await imports.GetFolderAsync(libraryId, Ct))!.CleanUp);
            await fifth.WriteAsync(session =>
            {
                session.Exec("ALTER TABLE import_folder DROP COLUMN clean_up;");
                StripWolf.Server.Persistence.Migrations.M0001Initial.PatchPreRelease(session);
            }, Ct);
            Assert.Equal(StripWolf.Server.Domain.ImportCleanUp.Default, (await imports.GetFolderAsync(libraryId, Ct))!.CleanUp);

            // ... and one from before the barcode-number duplicates: book_gtin is made, duplicate_choice allows the GTIN reason
            await fifth.WriteAsync(session => session.Exec("""
                DROP TABLE book_gtin;
                DROP TABLE duplicate_choice;
                CREATE TABLE duplicate_choice (
                    reason TEXT NOT NULL CHECK (reason IN ('FILE', 'ISBN')),
                    key TEXT NOT NULL,
                    kept_book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
                    chosen_by TEXT NULL REFERENCES "user" (id) ON DELETE SET NULL,
                    chosen_date TEXT NOT NULL,
                    PRIMARY KEY (reason, key)
                ) WITHOUT ROWID;
                CREATE INDEX ix_duplicate_choice_kept ON duplicate_choice (kept_book_id);
                """), Ct);
            await fifth.DisposeAsync();
            await using var sixth = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            Assert.Contains("'GTIN'", await sixth.ReadAsync(s => s.Command("SELECT sql FROM sqlite_master WHERE name = 'duplicate_choice'").ScalarString(), Ct));
            Assert.Equal(1L, await sixth.ReadAsync(s => s.Command("SELECT COUNT(*) FROM sqlite_master WHERE name = 'ix_duplicate_choice_kept'").ScalarLong(), Ct));
            Assert.Equal(0L, await sixth.ReadAsync(s => s.Command("SELECT COUNT(*) FROM book_gtin").ScalarLong(), Ct));

            // ... and one from the first remote sync: one target library (deleting it deleted the remote) and excluded remote
            // libraries; the table is rebuilt, its rows and the rows that point to it stay
            await sixth.WriteAsync(session => session.Exec($"""
                DROP TABLE sync_remote_library;
                DROP TABLE sync_remote;
                CREATE TABLE sync_remote (
                    id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, kind TEXT NOT NULL, url TEXT NOT NULL, api_key_sealed BLOB NOT NULL,
                    key_hint TEXT NOT NULL, library_id TEXT NOT NULL REFERENCES library (id) ON DELETE CASCADE,
                    schedule_hours INTEGER NOT NULL DEFAULT 0, excluded_library_ids TEXT NOT NULL DEFAULT '[]',
                    created_date TEXT NOT NULL, last_modified_date TEXT NOT NULL);
                INSERT INTO sync_remote VALUES ('r1', 'Friend', 'KOMGA', 'http://x', x'00', 'abcd', '{libraryId}', 24, '["remote-lib"]', '2026-12-15T00:00:00.000Z', '2026-12-15T00:00:00.000Z');
                INSERT INTO sync_exclusion VALUES ('r1', 'remote-series', 'Saga', 'remote-lib', '2026-12-15T00:00:00.000Z');
                """), Ct);
            await sixth.DisposeAsync();
            await using var seventh = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            var syncs = new StripWolf.Server.Persistence.Repositories.RemoteSyncRepository(seventh);
            var migrated = await syncs.GetRemoteAsync("r1", Ct);
            Assert.NotNull(migrated);
            Assert.Equal(libraryId, migrated.LibraryId);
            Assert.Equal(new SyncLibraryMap("remote-lib", "remote-lib", null, true), Assert.Single(migrated.Libraries));
            Assert.Single(await syncs.ListExclusionsAsync("r1", Ct));
            Assert.Equal(1L, await seventh.ReadAsync(s => s.Command("PRAGMA foreign_keys").ScalarLong(), Ct));
            Assert.Equal(0L, await seventh.ReadAsync(s => s.Command("SELECT COUNT(*) FROM pragma_foreign_key_check").ScalarLong(), Ct));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>
    /// SQLite removes the write-ahead log when the last connection closes, and the start takes a log left beside the file for a crash.
    /// A command that is forgotten instead of disposed keeps its connection open until the finalizer ran, when the garbage collector
    /// comes between opening and closing: here it does, and the finalizer is held up.
    /// </summary>
    [Fact]
    public async Task Closing_leaves_no_write_ahead_log()
    {
        var folder = Directory.CreateTempSubdirectory("stripwolf-close").FullName;
        using var release = new ManualResetEventSlim();
        try
        {
            HoldFinalizer.Start(release);
            GC.Collect();
            var database = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            GC.Collect();
            await database.DisposeAsync();
            Assert.False(File.Exists(Path.Combine(folder, "stripwolf.db-wal")));
        }
        finally
        {
            release.Set();
            GC.WaitForPendingFinalizers();
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Its finalizer ends when it is told to (or after a while), and so do those behind it</summary>
    private sealed class HoldFinalizer(ManualResetEventSlim release)
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void Start(ManualResetEventSlim release) => _ = new HoldFinalizer(release);

        ~HoldFinalizer() => release.Wait(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Pragmas_are_set_on_writer_and_readers()
    {
        await using var db = await TestDatabase.CreateAsync();
        Assert.Equal("wal", await db.Database.ReadAsync(s => s.Command("PRAGMA journal_mode").ScalarString(), Ct));
        Assert.Equal(1L, await db.Database.ReadAsync(s => s.Command("PRAGMA foreign_keys").ScalarLong(), Ct));
        Assert.Equal(1L, await db.Database.WriteAsync(s => s.Command("PRAGMA synchronous").ScalarLong(), Ct));
        Assert.Equal(1L, await db.Database.ReadAsync(s => s.Command("PRAGMA query_only").ScalarLong(), Ct));
        Assert.Equal(0L, await db.Database.WriteAsync(s => s.Command("PRAGMA query_only").ScalarLong(), Ct));
    }

    [Fact]
    public async Task Readers_cannot_write()
    {
        await using var db = await TestDatabase.CreateAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ReadAsync(s => s.Exec("INSERT INTO meta (key, value) VALUES ('x', 'y')"), Ct));
    }

    [Fact]
    public async Task Failed_write_rolls_back()
    {
        await using var db = await TestDatabase.CreateAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Database.WriteAsync(s =>
        {
            s.Exec("INSERT INTO meta (key, value) VALUES ('rollback', 'y')");
            throw new InvalidOperationException("boom");
        }, Ct));
        Assert.Equal(0L, await db.Database.ReadAsync(s => s.Command("SELECT COUNT(*) FROM meta WHERE key = 'rollback'").ScalarLong(), Ct));
    }

    [Fact]
    public async Task Concurrent_reads_and_writes_work()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var tasks = new List<Task>();
        for (var i = 0; i < 20; i++)
        {
            var n = i;
            tasks.Add(db.AddSeriesAsync(library, $"Series {n}", 3, "1", "2"));
            tasks.Add(db.Series.SearchAsync(StripWolf.Server.Domain.Search.SearchRequest.Empty, "u", LibraryAccess.All, PageRequest.Of(0, 50), Ct));
        }
        await Task.WhenAll(tasks);
        var all = await db.Series.SearchAsync(StripWolf.Server.Domain.Search.SearchRequest.Empty, "u", LibraryAccess.All, PageRequest.Of(0, 50), Ct);
        Assert.Equal(20, all.TotalElements);
    }

    [Fact]
    public async Task In_memory_database_works()
    {
        await using var database = await Database.OpenAsync(new DatabaseOptions { InMemoryName = "mem-" + Guid.NewGuid().ToString("N") }, Ct);
        Assert.True(database.IsInMemory);
        var libraries = new StripWolf.Server.Persistence.Repositories.LibraryRepository(database);
        var created = await libraries.CreateAsync(new() { Name = "M", Root = "/m" }, Ct);
        Assert.Single(await libraries.ListAsync(LibraryAccess.All, Ct));
        Assert.Equal("M", (await libraries.GetAsync(created.Id, LibraryAccess.All, Ct))!.Name);
    }

    [Fact]
    public void Tsids_are_unique_sortable_and_valid()
    {
        var ids = Enumerable.Range(0, 10_000).Select(_ => Tsid.New()).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(ids, ids.Order(StringComparer.Ordinal));
        Assert.All(ids, id =>
        {
            Assert.Equal(13, id.Length);
            Assert.True(Tsid.IsValid(id));
        });
        Assert.False(Tsid.IsValid("not-an-id"));
        Assert.False(Tsid.IsValid("0000000000000'"));
    }

    [Theory]
    [InlineData("Éléonore", "eleonore")]
    [InlineData("Straße", "strasse")]
    [InlineData("ÆON Flux", "aeon flux")]
    [InlineData("Ångström", "angstrom")]
    [InlineData("plain", "plain")]
    public void Text_keys_fold_case_and_accents(string input, string expected)
    {
        Assert.Equal(expected, TextKey.Fold(input));
    }

    [Fact]
    public void Natural_order_sorts_numbers_by_value()
    {
        string[] names = ["Vol 10", "Vol 2", "vol 1", "Vol 1.5", "Annual"];
        var sorted = names.Order(StripWolf.Server.Persistence.NaturalComparer.Instance).ToArray();
        Assert.Equal(["Annual", "vol 1", "Vol 1.5", "Vol 2", "Vol 10"], sorted);
    }

    [Theory]
    [InlineData(null, null, 0, 20)]
    [InlineData("-1", "0", 0, 20)]
    [InlineData("abc", "x", 0, 20)]
    [InlineData("3", "50", 3, 50)]
    [InlineData("1", "99999", 1, 2000)]
    public void Page_requests_follow_spring(string? page, string? size, int expectedPage, int expectedSize)
    {
        var request = PageRequest.FromQuery(page, size, null);
        Assert.Equal(expectedPage, request.Page);
        Assert.Equal(expectedSize, request.Size);
    }

    [Fact]
    public void Sort_parameters_follow_spring()
    {
        var sort = PageRequest.ParseSort(["metadata.titleSort,desc", "createdDate", "a,b,asc", "name,desc,ignorecase", "", null]);
        Assert.Equal([
            SortOrder.Desc("metadata.titleSort"),
            SortOrder.Asc("createdDate"),
            SortOrder.Asc("a"),
            SortOrder.Asc("b"),
            SortOrder.Desc("name"),
        ], sort);
    }
}
