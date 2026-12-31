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
        import_ocr_isbn, scan_disk_reads, scan_workers, scan_read_kilobytes, background_priority, write_details_to_files,
        match_isbn_by_title, convert_archives, folder_rules, folder_target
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
                    hash_koreader, analyze_dimensions, oneshots_directory, writable, write_path, convert_text_books, include_text_books, convert_solid_archives, watch_for_changes, watch_settle_seconds, naming_languages, lookup_isbn_metadata, import_ocr_isbn, scan_disk_reads, scan_workers, scan_read_kilobytes, background_priority, write_details_to_files, match_isbn_by_title, convert_archives, created_date, last_modified_date)
                VALUES ($id, $name, $root, $a1, $a2, $a3, $a4, $a5, $a6, $a7, $a8, $a9, $a10, $a11, $interval, $a12, $a13, $a14, $a15,
                    $exclusions, $a16, $a17, $a18, $cover, $a19, $a20, $a21, $a22, $oneshots, $writable, $target, $text, $includeText, $solid, $watch, $settle, $languages, $lookup, $ocr, $diskReads, $workers, $readKb, $priority, $writeDetails, $matchTitle, $archives, $now, $now)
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
                .P("$lookup", c.LookupIsbnMetadata).P("$ocr", c.ImportOcrIsbn).P("$diskReads", c.ScanDiskReads).P("$workers", c.ScanWorkers).P("$readKb", c.ScanReadKilobytes).P("$priority", c.BackgroundPriority).P("$writeDetails", c.WriteDetailsToFiles).P("$matchTitle", c.MatchIsbnByTitle).P("$archives", c.ConvertArchives)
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
                MatchIsbnByTitle = u.MatchIsbnByTitle ?? l.MatchIsbnByTitle,
                ConvertArchives = u.ConvertArchives ?? l.ConvertArchives,
                FolderRules = u.FolderRules ?? l.FolderRules,
                FolderTarget = u.FolderTarget ?? l.FolderTarget,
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
                    match_isbn_by_title = $matchTitle, convert_archives = $archives, folder_rules = $folderRules, folder_target = $folderTarget,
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
                .P("$lookup", c.LookupIsbnMetadata).P("$ocr", c.ImportOcrIsbn).P("$diskReads", c.ScanDiskReads).P("$workers", c.ScanWorkers).P("$readKb", c.ScanReadKilobytes).P("$priority", c.BackgroundPriority).P("$writeDetails", c.WriteDetailsToFiles).P("$matchTitle", c.MatchIsbnByTitle).P("$archives", c.ConvertArchives)
                .P("$languages", JsonSerializer.Serialize(c.NamingLanguages, DataJsonContext.Default.IReadOnlyListString)).P("$folderRules", FolderRulesJson.Write(c.FolderRules)).P("$folderTarget", EnumNames.Of(c.FolderTarget)).P("$now", session.Now());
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

    /// <inheritdoc />
    public Task<LibraryDetailStats?> DetailStatsAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            if (Get(session, libraryId) is null)
            {
                return null;
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var sizes = new List<long>();
            var pages = new List<long>();
            var extensions = new Dictionary<string, (List<long> Sizes, List<long> Pages, Dictionary<string, long> Contents)>(StringComparer.Ordinal);
            var contents = new Dictionary<string, long>(StringComparer.Ordinal);
            var statuses = new Dictionary<string, long>(StringComparer.Ordinal);
            var perSeries = new Dictionary<string, long>(StringComparer.Ordinal);
            var largest = new List<BookFigure>();
            var most = new List<BookFigure>();
            var fewest = new List<BookFigure>();
            int comicInfo = 0, solid = 0, converted = 0, ignored = 0, trash = 0;
            long convertedSize = 0;
            using (var command = DetailBooksCommand(session, libraryId))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (reader.Bool(12))
                    {
                        trash++;
                        continue;
                    }
                    var url = reader.GetString(3);
                    var size = reader.Long(4);
                    var status = reader.GetString(5);
                    var mediaType = reader.GetString(6);
                    var pageCount = reader.Int(7);
                    var extension = Path.GetExtension(url).TrimStart('.').ToLowerInvariant();
                    var content = IgnoredFileRepository.Format(mediaType, url);
                    var book = (Id: reader.GetString(0), Series: reader.GetString(1), Name: reader.GetString(2), Title: reader.Str(13));
                    if (!extensions.TryGetValue(extension, out var group))
                    {
                        extensions[extension] = group = ([], [], new Dictionary<string, long>(StringComparer.Ordinal));
                    }
                    sizes.Add(size);
                    group.Sizes.Add(size);
                    group.Contents[content] = group.Contents.GetValueOrDefault(content) + 1;
                    contents[content] = contents.GetValueOrDefault(content) + 1;
                    statuses[status] = statuses.GetValueOrDefault(status) + 1;
                    perSeries[book.Series] = perSeries.GetValueOrDefault(book.Series) + 1;
                    Keep(largest, new BookFigure(book.Id, book.Series, book.Name, book.Title, size), descending: true);
                    if (status == "READY" && pageCount > 0)
                    {
                        pages.Add(pageCount);
                        group.Pages.Add(pageCount);
                        Keep(most, new BookFigure(book.Id, book.Series, book.Name, book.Title, pageCount), descending: true);
                        Keep(fewest, new BookFigure(book.Id, book.Series, book.Name, book.Title, pageCount), descending: false);
                    }
                    comicInfo += reader.Bool(8) ? 1 : 0;
                    solid += reader.Bool(9) ? 1 : 0;
                    if (reader.Bool(10))
                    {
                        converted++;
                        convertedSize += reader.Long(11);
                    }
                    ignored += reader.Bool(14) ? 1 : 0;
                }
            }
            var images = new List<PageImageStats>();
            using (var command = DetailPagesCommand(session, libraryId))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    images.Add(new PageImageStats(reader.PageMediaType(0), reader.Long(1),
                        new NumberSummary(reader.Long(2), reader.Long(3), reader.Long(4), reader.Long(5), null),
                        new NumberSummary(reader.Long(6), reader.Long(7), reader.Long(8), reader.Long(9), null),
                        new NumberSummary(reader.Long(6), reader.Long(10), reader.Long(11), reader.Long(12), null),
                        reader.Long(13)));
                }
            }
            var identification = Identification(session, libraryId);
            var fileSizes = NumberSummary.Of(sizes);
            var pageCounts = NumberSummary.Of(pages);
            return new LibraryDetailStats(libraryId, perSeries.Count, fileSizes, pageCounts, NumberSummary.Of(perSeries.Values.ToList()),
                extensions.Select(e => new FormatStats(e.Key, NumberSummary.Of(e.Value.Sizes), NumberSummary.Of(e.Value.Pages), Counts(e.Value.Contents)))
                    .OrderByDescending(e => e.FileSizes.Count).ThenBy(e => e.Extension, StringComparer.Ordinal).ToList(),
                Counts(contents), Counts(statuses),
                LibraryDetails.Ranges(sizes, LibraryDetails.FileSizeBounds), LibraryDetails.Ranges(pages, LibraryDetails.PageCountBounds),
                images.OrderByDescending(i => i.Pages).ThenBy(i => i.MediaType, StringComparer.Ordinal).ToList(),
                largest, most, fewest, comicInfo, solid, converted, convertedSize, ignored, trash, Math.Round(watch.Elapsed.TotalSeconds, 3))
            {
                Identification = identification,
            };
        }, cancellationToken);

        static IReadOnlyList<NamedCount> Counts(Dictionary<string, long> counts) =>
            counts.Select(c => new NamedCount(c.Key, c.Value)).OrderByDescending(c => c.Count).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();

        // keeps the LibraryDetails.Standouts books with the largest (smallest) values, in that order; the first one found wins a tie
        static void Keep(List<BookFigure> list, BookFigure book, bool descending)
        {
            var index = list.FindIndex(other => descending ? book.Value > other.Value : book.Value < other.Value);
            if (index < 0)
            {
                if (list.Count < LibraryDetails.Standouts)
                {
                    list.Add(book);
                }
                return;
            }
            list.Insert(index, book);
            if (list.Count > LibraryDetails.Standouts)
            {
                list.RemoveAt(list.Count - 1);
            }
        }
    }

    // how the library's books are identified (LibraryIdentification): one row per book of the catalogue, counted here
    private static LibraryIdentification Identification(DbSession session, string libraryId)
    {
        var ways = new Dictionary<(string Kind, string Source), long>();
        var lookups = new Dictionary<string, long>(StringComparer.Ordinal);
        int books = 0, identified = 0, otherCodes = 0, otherIsbns = 0;
        using (var command = DetailIdentificationCommand(session, libraryId))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                books++;
                var isbn = reader.GetString(0);
                var upc = reader.Str(2);
                otherIsbns += reader.Bool(4) ? 1 : 0;
                (string Kind, string Source, string Code)? way = null;
                if (isbn.Length > 0)
                {
                    var source = reader.Str(1);
                    var known = IdentificationWays.All.Contains((IdentificationWays.Isbn, source));
                    way = (IdentificationWays.Isbn, known ? source : IsbnSources.User, isbn);
                }
                else if (upc.IndexOf(' ', StringComparison.Ordinal) is var space and > 0)
                {
                    way = (IdentificationWays.Upc, upc[..space], upc[(space + 1)..]);
                }
                if (way is not { } found)
                {
                    otherCodes += reader.Bool(3) ? 1 : 0;
                    continue;
                }
                identified++;
                ways[(found.Kind, found.Source)] = ways.GetValueOrDefault((found.Kind, found.Source)) + 1;
                var lookup = reader.Str(5) != found.Code ? IdentificationLookups.NotYet : reader.Str(6) switch
                {
                    IsbnLookupResults.Applied => IdentificationLookups.Found,
                    IsbnLookupResults.Partial when reader.Str(7).Length > 0 => IdentificationLookups.Found,
                    IsbnLookupResults.None => IdentificationLookups.NotFound,
                    _ => IdentificationLookups.Failed,
                };
                lookups[lookup] = lookups.GetValueOrDefault(lookup) + 1;
            }
        }
        using var enabled = session.NewCommand("SELECT lookup_isbn_metadata FROM library WHERE id = $library");
        enabled.P("$library", libraryId);
        return new LibraryIdentification(books, identified,
            IdentificationWays.All.Select(w => new IdentificationWay(w.Kind, w.Source, ways.GetValueOrDefault(w))).ToList(),
            otherCodes, books - identified, otherIsbns,
            IdentificationLookups.All.Select(name => new NamedCount(name, lookups.GetValueOrDefault(name))).ToList(),
            enabled.ExecuteScalar() is long on && on == 1);
    }

    /// <summary>
    /// The library's books of the catalogue (not in the trash, not ignored, not hidden by a replacement: the books the library card
    /// counts for an admin), one row each (internal for the query plan test): the ISBN and its source; without an ISBN the issue UPC as
    /// "source code" (the ComicInfo one first, as the lookup prefers it, then the barcode, then the OCR); whether the book has any
    /// barcode number; whether it has another ISBN; and its last lookup (code, result, fields). Driven from the library's books
    /// (<c>ux_book_library_url</c>), the rest by key.
    /// </summary>
    internal static SqliteCommand DetailIdentificationCommand(DbSession session, string libraryId)
    {
        var command = session.NewCommand($"""
            SELECT bm.isbn, bm.isbn_source,
                CASE WHEN bm.isbn = '' THEN (SELECT g.source || ' ' || g.gtin FROM book_gtin g WHERE g.book_id = b.id AND {UpcSql.IsUpc}
                    ORDER BY CASE g.source WHEN '{IsbnSources.ComicInfo}' THEN 0 WHEN '{IsbnSources.Barcode}' THEN 1 ELSE 2 END LIMIT 1) END,
                EXISTS (SELECT 1 FROM book_gtin g WHERE g.book_id = b.id),
                EXISTS (SELECT 1 FROM book_isbn bi WHERE bi.book_id = b.id AND bi.isbn <> bm.isbn),
                bl.isbn, bl.result, bl.fields
            FROM book b
            CROSS JOIN book_metadata bm ON bm.book_id = b.id
            LEFT JOIN book_isbn_lookup bl ON bl.book_id = b.id
            WHERE b.library_id = $library AND b.deleted_date IS NULL AND {SupersedeSql.Counted("b")}
            """);
        command.P("$library", libraryId);
        return command;
    }

    /// <summary>
    /// Every book of the library with its file and media, one row each (internal for the query plan test). Driven from the library's
    /// books (<c>ux_book_library_url</c>), the rest by key: CROSS JOIN keeps that order also without planner statistics.
    /// </summary>
    internal static SqliteCommand DetailBooksCommand(DbSession session, string libraryId)
    {
        var command = session.NewCommand("""
            SELECT b.id, b.series_id, b.name, b.url, b.file_size, md.status, md.media_type, md.page_count,
                EXISTS (SELECT 1 FROM book_comicinfo c WHERE c.book_id = b.id), md.solid, b.converted_file IS NOT NULL, b.converted_file_size,
                b.deleted_date IS NOT NULL, sm.title, b.ignored_reason IS NOT NULL
            FROM book b
            CROSS JOIN media md ON md.book_id = b.id
            LEFT JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE b.library_id = $library
            """);
        command.P("$library", libraryId);
        return command;
    }

    /// <summary>
    /// The pages of the library's books not in the trash per image type (internal for the query plan test): each book's pages by its
    /// primary key, never a pass over every page of the server
    /// </summary>
    internal static SqliteCommand DetailPagesCommand(DbSession session, string libraryId)
    {
        var command = session.NewCommand("""
            SELECT p.media_type, COUNT(*),
                COUNT(p.file_size), SUM(p.file_size), MIN(p.file_size), MAX(p.file_size),
                COUNT(CASE WHEN p.width > 0 AND p.height > 0 THEN 1 END),
                SUM(CASE WHEN p.width > 0 AND p.height > 0 THEN p.width END),
                MIN(CASE WHEN p.width > 0 AND p.height > 0 THEN p.width END),
                MAX(CASE WHEN p.width > 0 AND p.height > 0 THEN p.width END),
                SUM(CASE WHEN p.width > 0 AND p.height > 0 THEN p.height END),
                MIN(CASE WHEN p.width > 0 AND p.height > 0 THEN p.height END),
                MAX(CASE WHEN p.width > 0 AND p.height > 0 THEN p.height END),
                COUNT(CASE WHEN p.width > p.height AND p.height > 0 THEN 1 END)
            FROM book b
            CROSS JOIN media_page p ON p.book_key = b.book_key
            WHERE b.library_id = $library AND b.deleted_date IS NULL
            GROUP BY p.media_type
            """);
        command.P("$library", libraryId);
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
        MatchIsbnByTitle = r.Bool(45),
        ConvertArchives = r.Bool(46),
        FolderRules = FolderRulesJson.Read(r.GetString(47)),
        FolderTarget = EnumNames.ParseFolderTarget(r.GetString(48)),
    };
}
