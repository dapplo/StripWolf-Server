using StripWolf.Server.Application.Persistence;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Libraries (Komga's <c>/api/v1/libraries</c>); keeps <paramref name="priorities"/> current with every library it reads or writes
/// </summary>
public sealed class LibraryRepository(Database database, Application.Scanning.LibraryPriorities? priorities = null) : ILibraryRepository
{
    private const string Columns = """
        id, name, root, import_comicinfo_book, import_comicinfo_series, import_comicinfo_collection, import_comicinfo_readlist,
        import_comicinfo_series_append_volume, import_epub_book, import_epub_series, import_mylar_series, import_local_artwork,
        import_barcode_isbn, scan_force_modified_time, scan_interval, scan_on_startup, scan_cbx, scan_pdf, scan_epub,
        scan_directory_exclusions, repair_extensions, convert_to_cbz, empty_trash_after_scan, series_cover, hash_files, hash_pages,
        hash_koreader, analyze_dimensions, oneshots_directory, unavailable_date, writable, write_path, convert_text_books,
        include_text_books, convert_solid_archives, watch_for_changes, watch_settle_seconds, naming_languages, lookup_isbn_metadata,
        import_ocr_isbn, scan_disk_reads, scan_workers, scan_read_kilobytes, background_priority, write_details_to_files
        """;

    /// <summary>The libraries the caller can see, sorted by name. Remember Komga hides <c>root</c> from non-admins.</summary>
    public Task<List<Library>> ListAsync(LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {Columns} FROM library ORDER BY name COLLATE NOCASE, id");
            var list = new List<Library>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var library = Map(reader);
                priorities?.Set(library);
                if (access.CanSeeLibrary(library.Id))
                {
                    list.Add(library);
                }
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>One library, null when unknown or not visible</summary>
    public Task<Library?> GetAsync(string libraryId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => access.CanSeeLibrary(libraryId) ? Get(session, libraryId) : null, cancellationToken);
    }

    /// <summary>Creates a library (the host validates name/root and checks for overlapping roots)</summary>
    public Task<Library> CreateAsync(LibraryCreation creation, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var id = Tsid.New();
            var now = session.Now();
            var command = session.Command("""
                INSERT INTO library (id, name, root, import_comicinfo_book, import_comicinfo_series, import_comicinfo_collection, import_comicinfo_readlist,
                    import_comicinfo_series_append_volume, import_epub_book, import_epub_series, import_mylar_series, import_local_artwork,
                    import_barcode_isbn, scan_force_modified_time, scan_interval, scan_on_startup, scan_cbx, scan_pdf, scan_epub,
                    scan_directory_exclusions, repair_extensions, convert_to_cbz, empty_trash_after_scan, series_cover, hash_files, hash_pages,
                    hash_koreader, analyze_dimensions, oneshots_directory, writable, write_path, convert_text_books, include_text_books, convert_solid_archives, watch_for_changes, watch_settle_seconds, naming_languages, lookup_isbn_metadata, import_ocr_isbn, scan_disk_reads, scan_workers, scan_read_kilobytes, background_priority, write_details_to_files, created_date, last_modified_date)
                VALUES ($id, $name, $root, $a1, $a2, $a3, $a4, $a5, $a6, $a7, $a8, $a9, $a10, $a11, $interval, $a12, $a13, $a14, $a15,
                    $exclusions, $a16, $a17, $a18, $cover, $a19, $a20, $a21, $a22, $oneshots, $writable, $target, $text, $includeText, $solid, $watch, $settle, $languages, $lookup, $ocr, $diskReads, $workers, $readKb, $priority, $writeDetails, $now, $now)
                """);
            var c = creation;
            command.P("$id", id).P("$name", c.Name).P("$root", c.Root)
                .P("$a1", c.ImportComicInfoBook).P("$a2", c.ImportComicInfoSeries).P("$a3", c.ImportComicInfoCollection).P("$a4", c.ImportComicInfoReadList)
                .P("$a5", c.ImportComicInfoSeriesAppendVolume).P("$a6", c.ImportEpubBook).P("$a7", c.ImportEpubSeries).P("$a8", c.ImportMylarSeries)
                .P("$a9", c.ImportLocalArtwork).P("$a10", c.ImportBarcodeIsbn).P("$a11", c.ScanForceModifiedTime).P("$interval", EnumNames.Of(c.ScanInterval))
                .P("$a12", c.ScanOnStartup).P("$a13", c.ScanCbx).P("$a14", c.ScanPdf).P("$a15", c.ScanEpub)
                .P("$exclusions", JsonSerializer.Serialize(c.ScanDirectoryExclusions, DataJsonContext.Default.IReadOnlyListString))
                .P("$a16", c.RepairExtensions).P("$a17", c.ConvertToCbz ?? false).P("$a18", c.EmptyTrashAfterScan).P("$cover", EnumNames.Of(c.SeriesCover))
                .P("$a19", c.HashFiles).P("$a20", c.HashPages).P("$a21", c.HashKoreader).P("$a22", c.AnalyzeDimensions).P("$oneshots", c.OneshotsDirectory)
                .P("$writable", c.Writable).P("$target", c.WritePath).P("$text", c.ConvertTextBooks).P("$includeText", c.IncludeTextBooks)
                .P("$solid", c.ConvertSolidArchives).P("$watch", c.WatchForChanges).P("$settle", c.WatchSettleSeconds)
                .P("$lookup", c.LookupIsbnMetadata).P("$ocr", c.ImportOcrIsbn).P("$diskReads", c.ScanDiskReads).P("$workers", c.ScanWorkers).P("$readKb", c.ScanReadKilobytes).P("$priority", c.BackgroundPriority).P("$writeDetails", c.WriteDetailsToFiles)
                .P("$languages", JsonSerializer.Serialize(c.NamingLanguages, DataJsonContext.Default.IReadOnlyListString)).P("$now", now);
            command.ExecuteNonQuery();
            var created = Get(session, id)!;
            priorities?.Set(created);
            return created;
        }, cancellationToken);
    }

    /// <summary>Applies a PATCH (null/absent fields kept); null when the library does not exist</summary>
    public Task<Library?> UpdateAsync(string libraryId, LibraryUpdate update, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            if (Get(session, libraryId) is not { } l)
            {
                return null;
            }
            var u = update;
            var merged = l with
            {
                Name = u.Name ?? l.Name,
                Root = u.Root ?? l.Root,
                ImportComicInfoBook = u.ImportComicInfoBook ?? l.ImportComicInfoBook,
                ImportComicInfoSeries = u.ImportComicInfoSeries ?? l.ImportComicInfoSeries,
                ImportComicInfoCollection = u.ImportComicInfoCollection ?? l.ImportComicInfoCollection,
                ImportComicInfoReadList = u.ImportComicInfoReadList ?? l.ImportComicInfoReadList,
                ImportComicInfoSeriesAppendVolume = u.ImportComicInfoSeriesAppendVolume ?? l.ImportComicInfoSeriesAppendVolume,
                ImportEpubBook = u.ImportEpubBook ?? l.ImportEpubBook,
                ImportEpubSeries = u.ImportEpubSeries ?? l.ImportEpubSeries,
                ImportMylarSeries = u.ImportMylarSeries ?? l.ImportMylarSeries,
                ImportLocalArtwork = u.ImportLocalArtwork ?? l.ImportLocalArtwork,
                ImportBarcodeIsbn = u.ImportBarcodeIsbn ?? l.ImportBarcodeIsbn,
                ScanForceModifiedTime = u.ScanForceModifiedTime ?? l.ScanForceModifiedTime,
                ScanInterval = u.ScanInterval ?? l.ScanInterval,
                ScanOnStartup = u.ScanOnStartup ?? l.ScanOnStartup,
                ScanCbx = u.ScanCbx ?? l.ScanCbx,
                ScanPdf = u.ScanPdf ?? l.ScanPdf,
                ScanEpub = u.ScanEpub ?? l.ScanEpub,
                ScanDirectoryExclusions = u.ScanDirectoryExclusions.IsSet ? u.ScanDirectoryExclusions.Value ?? [] : l.ScanDirectoryExclusions,
                RepairExtensions = u.RepairExtensions ?? l.RepairExtensions,
                ConvertToCbz = u.ConvertToCbz ?? l.ConvertToCbz,
                EmptyTrashAfterScan = u.EmptyTrashAfterScan ?? l.EmptyTrashAfterScan,
                SeriesCover = u.SeriesCover ?? l.SeriesCover,
                HashFiles = u.HashFiles ?? l.HashFiles,
                HashPages = u.HashPages ?? l.HashPages,
                HashKoreader = u.HashKoreader ?? l.HashKoreader,
                AnalyzeDimensions = u.AnalyzeDimensions ?? l.AnalyzeDimensions,
                OneshotsDirectory = u.OneshotsDirectory.IsSet ? u.OneshotsDirectory.Value : l.OneshotsDirectory,
                Writable = u.Writable ?? l.Writable,
                WritePath = u.WritePath.IsSet ? u.WritePath.Value : l.WritePath,
                ConvertTextBooks = u.ConvertTextBooks ?? l.ConvertTextBooks,
                IncludeTextBooks = u.IncludeTextBooks ?? l.IncludeTextBooks,
                ConvertSolidArchives = u.ConvertSolidArchives ?? l.ConvertSolidArchives,
                WatchForChanges = u.WatchForChanges ?? l.WatchForChanges,
                WatchSettleSeconds = u.WatchSettleSeconds ?? l.WatchSettleSeconds,
                NamingLanguages = u.NamingLanguages ?? l.NamingLanguages,
                LookupIsbnMetadata = u.LookupIsbnMetadata ?? l.LookupIsbnMetadata,
                ImportOcrIsbn = u.ImportOcrIsbn ?? l.ImportOcrIsbn,
                ScanDiskReads = u.ScanDiskReads ?? l.ScanDiskReads,
                ScanWorkers = u.ScanWorkers ?? l.ScanWorkers,
                ScanReadKilobytes = u.ScanReadKilobytes ?? l.ScanReadKilobytes,
                BackgroundPriority = u.BackgroundPriority ?? l.BackgroundPriority,
                WriteDetailsToFiles = u.WriteDetailsToFiles ?? l.WriteDetailsToFiles,
            };
            var command = session.Command("""
                UPDATE library SET name = $name, root = $root, import_comicinfo_book = $a1, import_comicinfo_series = $a2, import_comicinfo_collection = $a3,
                    import_comicinfo_readlist = $a4, import_comicinfo_series_append_volume = $a5, import_epub_book = $a6, import_epub_series = $a7,
                    import_mylar_series = $a8, import_local_artwork = $a9, import_barcode_isbn = $a10, scan_force_modified_time = $a11,
                    scan_interval = $interval, scan_on_startup = $a12, scan_cbx = $a13, scan_pdf = $a14, scan_epub = $a15,
                    scan_directory_exclusions = $exclusions, repair_extensions = $a16, convert_to_cbz = $a17, empty_trash_after_scan = $a18,
                    series_cover = $cover, hash_files = $a19, hash_pages = $a20, hash_koreader = $a21, analyze_dimensions = $a22,
                    oneshots_directory = $oneshots, writable = $writable, write_path = $target, convert_text_books = $text,
                    include_text_books = $includeText, convert_solid_archives = $solid, watch_for_changes = $watch,
                    watch_settle_seconds = $settle, naming_languages = $languages, lookup_isbn_metadata = $lookup, import_ocr_isbn = $ocr, scan_disk_reads = $diskReads,
                    scan_workers = $workers, scan_read_kilobytes = $readKb, background_priority = $priority, write_details_to_files = $writeDetails,
                    last_modified_date = $now
                WHERE id = $id
                """);
            var c = merged;
            command.P("$id", libraryId).P("$name", c.Name).P("$root", c.Root)
                .P("$a1", c.ImportComicInfoBook).P("$a2", c.ImportComicInfoSeries).P("$a3", c.ImportComicInfoCollection).P("$a4", c.ImportComicInfoReadList)
                .P("$a5", c.ImportComicInfoSeriesAppendVolume).P("$a6", c.ImportEpubBook).P("$a7", c.ImportEpubSeries).P("$a8", c.ImportMylarSeries)
                .P("$a9", c.ImportLocalArtwork).P("$a10", c.ImportBarcodeIsbn).P("$a11", c.ScanForceModifiedTime).P("$interval", EnumNames.Of(c.ScanInterval))
                .P("$a12", c.ScanOnStartup).P("$a13", c.ScanCbx).P("$a14", c.ScanPdf).P("$a15", c.ScanEpub)
                .P("$exclusions", JsonSerializer.Serialize(c.ScanDirectoryExclusions, DataJsonContext.Default.IReadOnlyListString))
                .P("$a16", c.RepairExtensions).P("$a17", c.ConvertToCbz).P("$a18", c.EmptyTrashAfterScan).P("$cover", EnumNames.Of(c.SeriesCover))
                .P("$a19", c.HashFiles).P("$a20", c.HashPages).P("$a21", c.HashKoreader).P("$a22", c.AnalyzeDimensions).P("$oneshots", c.OneshotsDirectory)
                .P("$writable", c.Writable).P("$target", c.WritePath).P("$text", c.ConvertTextBooks).P("$includeText", c.IncludeTextBooks)
                .P("$solid", c.ConvertSolidArchives).P("$watch", c.WatchForChanges).P("$settle", c.WatchSettleSeconds)
                .P("$lookup", c.LookupIsbnMetadata).P("$ocr", c.ImportOcrIsbn).P("$diskReads", c.ScanDiskReads).P("$workers", c.ScanWorkers).P("$readKb", c.ScanReadKilobytes).P("$priority", c.BackgroundPriority).P("$writeDetails", c.WriteDetailsToFiles)
                .P("$languages", JsonSerializer.Serialize(c.NamingLanguages, DataJsonContext.Default.IReadOnlyListString)).P("$now", session.Now());
            command.ExecuteNonQuery();
            if (merged.IncludeTextBooks != l.IncludeTextBooks)
            {
                // text books join or leave the catalogue
                IgnoreSql.Refresh(session, "b.library_id = $l", command => command.P("$l", libraryId));
            }
            var updated = Get(session, libraryId);
            if (updated is not null)
            {
                priorities?.Set(updated);
            }
            return updated;
        }, cancellationToken);
    }

    /// <summary>
    /// Deletes a library with all its series, books, progress and thumbnails rows. Returns the thumbnail file names that were
    /// referenced (relative to the thumbnails folder) so the host can delete the files, or null when the library did not exist.
    /// </summary>
    public Task<List<string>?> DeleteAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var exists = session.Command("SELECT 1 FROM library WHERE id = $id");
            exists.P("$id", libraryId);
            if (exists.ExecuteScalar() is null)
            {
                return null;
            }
            var files = ThumbnailFiles(session, """
                SELECT file_name FROM thumbnail WHERE (owner_kind = 'series' AND owner_id IN (SELECT id FROM series WHERE library_id = $id))
                   OR (owner_kind = 'book' AND owner_id IN (SELECT id FROM book WHERE library_id = $id))
                """, libraryId);
            GoneSeriesSql.Remember(session, "SELECT id FROM series WHERE library_id = $p", libraryId);
            var delete = session.Command("DELETE FROM library WHERE id = $id");
            delete.P("$id", libraryId);
            delete.ExecuteNonQuery();
            priorities?.Remove(libraryId);
            return files;
        }, cancellationToken);
    }

    /// <summary>Marks a library unavailable (root missing) or available again; false when it does not exist</summary>
    public Task<bool> SetUnavailableAsync(string libraryId, bool unavailable, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("""
                UPDATE library SET unavailable_date = CASE WHEN $u THEN COALESCE(unavailable_date, $now) ELSE NULL END, last_modified_date = $now
                WHERE id = $id
                """);
            command.P("$u", unavailable).P("$now", session.Now()).P("$id", libraryId);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);
    }

    internal static List<string> ThumbnailFiles(DbSession session, string sql, string id)
    {
        var command = session.Command(sql);
        command.P("$id", id);
        var files = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            files.Add(reader.GetString(0));
        }
        return files;
    }

    /// <summary>
    /// <c>GET /api/stripwolf/v1/libraries/stats</c>: totals of every library <paramref name="access"/> can see, sorted by name, counted
    /// over what the caller sees (the books and series of the Komga lists) with the read state of <paramref name="userId"/>. Two grouped
    /// queries (books with their media and the caller's progress, series); no file is touched. <paramref name="withDiskSize"/> (admins)
    /// adds the size of every known file of the library, hidden ones included.
    /// </summary>
    public Task<List<LibraryStats>> StatsAsync(string userId, LibraryAccess access, bool withDiskSize, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            using var command = StatsCommand(session, userId, access);
            var books = new Dictionary<string, (int Books, long Pages, long Size, int Read, int InProgress, int NotAnalyzed, int Errors, int Trash, long Disk)>(StringComparer.Ordinal);
            var isbns = new Dictionary<string, (int ComicInfo, int Barcode, int User, int Without, int Ocr, int Upc)>(StringComparer.Ordinal);
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var b = books.GetValueOrDefault(reader.GetString(0));
                    bool listed = reader.Bool(1), live = reader.Bool(2);
                    var count = reader.Int(3);
                    if (live)
                    {
                        b.Disk += reader.Long(5);
                    }
                    if (listed && live)
                    {
                        b = (b.Books + count, b.Pages + reader.Long(4), b.Size + reader.Long(5), b.Read + reader.Int(6), b.InProgress + reader.Int(7),
                            b.NotAnalyzed + reader.Int(8), b.Errors + reader.Int(9), b.Trash, b.Disk);
                        var i = isbns.GetValueOrDefault(reader.GetString(0));
                        isbns[reader.GetString(0)] = (i.ComicInfo + reader.Int(10), i.Barcode + reader.Int(11), i.User + reader.Int(12), i.Without + reader.Int(13),
                            i.Ocr + reader.Int(14), i.Upc + reader.Int(15));
                    }
                    else if (listed)
                    {
                        b.Trash += count;
                    }
                    books[reader.GetString(0)] = b;
                }
            }
            var p = new SqlParams();
            using var seriesCommand = session.NewCommand($"""
                SELECT s.library_id, COUNT(*) FROM series s JOIN series_metadata sm ON sm.series_id = s.id
                WHERE s.deleted_date IS NULL AND {AccessSql.Series(access, p)}
                GROUP BY s.library_id
                """);
            p.ApplyTo(seriesCommand);
            var series = new Dictionary<string, int>(StringComparer.Ordinal);
            using (var reader = seriesCommand.ExecuteReader())
            {
                while (reader.Read())
                {
                    series[reader.GetString(0)] = reader.Int(1);
                }
            }
            var list = new List<LibraryStats>();
            var libraries = session.Command("SELECT id, last_scan_date FROM library ORDER BY name COLLATE NOCASE, id");
            using (var reader = libraries.ExecuteReader())
            {
                while (reader.Read())
                {
                    var id = reader.GetString(0);
                    if (!access.CanSeeLibrary(id))
                    {
                        continue;
                    }
                    var b = books.GetValueOrDefault(id);
                    var i = isbns.GetValueOrDefault(id);
                    list.Add(new LibraryStats(id, series.GetValueOrDefault(id), b.Books, b.Pages, b.Size, b.Read, b.InProgress,
                        b.Books - b.Read - b.InProgress, b.NotAnalyzed, b.Errors, b.Trash, withDiskSize ? b.Disk : null, reader.TimeOrNull(1),
                        i.ComicInfo, i.Barcode, i.User, i.Without) { BooksIsbnOcrCount = i.Ocr, BooksUpcCount = i.Upc });
                }
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>
    /// The book totals of <see cref="StatsAsync"/>, up to four rows per library with books (internal for the query plan test: one
    /// pass over <c>book</c>, the rest by key). A book counts when the caller sees it (<c>listed</c>) and it is not in the trash
    /// (<c>live</c>); the size on disk counts every live book.
    /// </summary>
    internal static SqliteCommand StatsCommand(DbSession session, string userId, LibraryAccess access)
    {
        var p = new SqlParams();
        var user = p.Add(userId);
        var listed = $"{AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}";
        // "+b.library_id": no index for the library filter. The sums read every book of the visible libraries anyway, and one pass over
        // the books is faster than ix_book_library_size per library; without it the planner's choice flipped with unrelated schema
        // changes (an extra table was enough)
        var libraries = access.LibraryIds is { } ids ? AccessSql.Predicate(LibraryAccess.Only(ids), p, "+b.library_id", "b.series_id", "sm") : "1";
        // the visibility test runs once per book in the materialized rows (inlined, SQLite would repeat it in every sum)
        var command = session.NewCommand($"""
            WITH x AS MATERIALIZED (
                SELECT b.library_id, ({listed}) AS listed, b.deleted_date IS NULL AS live, md.page_count, b.file_size, r.completed, md.status,
                    CASE WHEN bm.isbn = '' THEN '' ELSE bm.isbn_source END AS isbn_source,
                    -- an issue UPC (North American EAN-13 + 5-digit add-on, docs/isbn-lookup.md "UPC lookup") of a book without an ISBN
                    bm.isbn = '' AND EXISTS (SELECT 1 FROM book_gtin g WHERE g.book_id = b.id AND {UpcSql.IsUpc}) AS upc
                FROM book b
                JOIN media md ON md.book_id = b.id
                JOIN book_metadata bm ON bm.book_id = b.id
                JOIN series_metadata sm ON sm.series_id = b.series_id
                LEFT JOIN read_progress r ON r.book_id = b.id AND r.user_id = {user}
                WHERE {libraries})
            SELECT library_id, listed, live, COUNT(*), SUM(page_count), SUM(file_size), SUM(completed = 1), SUM(completed = 0),
                SUM(status IN ('UNKNOWN', 'OUTDATED')), SUM(status IN ('ERROR', 'UNSUPPORTED')),
                SUM(isbn_source = 'COMICINFO'), SUM(isbn_source = 'BARCODE'), SUM(isbn_source NOT IN ('', 'COMICINFO', 'BARCODE', 'OCR')), SUM(isbn_source = ''),
                SUM(isbn_source = 'OCR'), SUM(upc)
            FROM x
            GROUP BY library_id, listed, live
            """);
        p.ApplyTo(command);
        return command;
    }

    /// <summary>Records the end of a completed scan (the "last seen" of the library's ignored files)</summary>
    public Task SetLastScanAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("UPDATE library SET last_scan_date = $now WHERE id = $id");
            command.P("$now", session.Now()).P("$id", libraryId);
            return command.ExecuteNonQuery();
        }, cancellationToken);
    }

    internal static Library? Get(DbSession session, string libraryId)
    {
        var command = session.Command($"SELECT {Columns} FROM library WHERE id = $id");
        command.P("$id", libraryId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    private static Library Map(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Name = r.GetString(1),
        Root = r.GetString(2),
        ImportComicInfoBook = r.Bool(3),
        ImportComicInfoSeries = r.Bool(4),
        ImportComicInfoCollection = r.Bool(5),
        ImportComicInfoReadList = r.Bool(6),
        ImportComicInfoSeriesAppendVolume = r.Bool(7),
        ImportEpubBook = r.Bool(8),
        ImportEpubSeries = r.Bool(9),
        ImportMylarSeries = r.Bool(10),
        ImportLocalArtwork = r.Bool(11),
        ImportBarcodeIsbn = r.Bool(12),
        ScanForceModifiedTime = r.Bool(13),
        ScanInterval = EnumNames.ParseScanInterval(r.GetString(14)),
        ScanOnStartup = r.Bool(15),
        ScanCbx = r.Bool(16),
        ScanPdf = r.Bool(17),
        ScanEpub = r.Bool(18),
        ScanDirectoryExclusions = JsonSerializer.Deserialize(r.GetString(19), DataJsonContext.Default.IReadOnlyListString) ?? [],
        RepairExtensions = r.Bool(20),
        ConvertToCbz = r.Bool(21),
        EmptyTrashAfterScan = r.Bool(22),
        SeriesCover = EnumNames.ParseSeriesCover(r.GetString(23)),
        HashFiles = r.Bool(24),
        HashPages = r.Bool(25),
        HashKoreader = r.Bool(26),
        AnalyzeDimensions = r.Bool(27),
        OneshotsDirectory = r.StrOrNull(28),
        Unavailable = !r.IsDBNull(29),
        Writable = r.Bool(30),
        WritePath = r.StrOrNull(31),
        ConvertTextBooks = r.Bool(32),
        IncludeTextBooks = r.Bool(33),
        ConvertSolidArchives = r.Bool(34),
        WatchForChanges = r.Bool(35),
        WatchSettleSeconds = r.GetInt32(36),
        NamingLanguages = JsonSerializer.Deserialize(r.GetString(37), DataJsonContext.Default.IReadOnlyListString) ?? [],
        LookupIsbnMetadata = r.Bool(38),
        ImportOcrIsbn = r.Bool(39),
        ScanDiskReads = r.GetInt32(40),
        ScanWorkers = r.GetInt32(41),
        ScanReadKilobytes = r.GetInt32(42),
        BackgroundPriority = r.GetInt32(43),
        WriteDetailsToFiles = r.Bool(44),
    };
}
