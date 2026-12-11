using System.Text.Json;
using Microsoft.Data.Sqlite;
using StripWolf.Server.Contracts.Json;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>Libraries (Komga's <c>/api/v1/libraries</c>)</summary>
public sealed class LibraryRepository(Database database)
{
    private const string Columns = """
        id, name, root, import_comicinfo_book, import_comicinfo_series, import_comicinfo_collection, import_comicinfo_readlist,
        import_comicinfo_series_append_volume, import_epub_book, import_epub_series, import_mylar_series, import_local_artwork,
        import_barcode_isbn, scan_force_modified_time, scan_interval, scan_on_startup, scan_cbx, scan_pdf, scan_epub,
        scan_directory_exclusions, repair_extensions, convert_to_cbz, empty_trash_after_scan, series_cover, hash_files, hash_pages,
        hash_koreader, analyze_dimensions, oneshots_directory, unavailable_date, writable, convert_target_library_id, convert_text_books,
        include_text_books, convert_solid_archives, watch_for_changes, watch_settle_seconds
        """;

    /// <summary>The libraries the caller can see, sorted by name. Remember Komga hides <c>root</c> from non-admins.</summary>
    public Task<List<LibraryDto>> ListAsync(LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {Columns} FROM library ORDER BY name COLLATE NOCASE, id");
            var list = new List<LibraryDto>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var library = Map(reader);
                if (access.CanSeeLibrary(library.Id))
                {
                    list.Add(library);
                }
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>One library, null when unknown or not visible</summary>
    public Task<LibraryDto?> GetAsync(string libraryId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => access.CanSeeLibrary(libraryId) ? Get(session, libraryId) : null, cancellationToken);
    }

    /// <summary>Creates a library (the host validates name/root and checks for overlapping roots)</summary>
    public Task<LibraryDto> CreateAsync(LibraryCreationDto creation, CancellationToken cancellationToken = default)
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
                    hash_koreader, analyze_dimensions, oneshots_directory, writable, convert_target_library_id, convert_text_books, include_text_books, convert_solid_archives, watch_for_changes, watch_settle_seconds, created_date, last_modified_date)
                VALUES ($id, $name, $root, $a1, $a2, $a3, $a4, $a5, $a6, $a7, $a8, $a9, $a10, $a11, $interval, $a12, $a13, $a14, $a15,
                    $exclusions, $a16, $a17, $a18, $cover, $a19, $a20, $a21, $a22, $oneshots, $writable, $target, $text, $includeText, $solid, $watch, $settle, $now, $now)
                """);
            var c = creation;
            command.P("$id", id).P("$name", c.Name).P("$root", c.Root)
                .P("$a1", c.ImportComicInfoBook).P("$a2", c.ImportComicInfoSeries).P("$a3", c.ImportComicInfoCollection).P("$a4", c.ImportComicInfoReadList)
                .P("$a5", c.ImportComicInfoSeriesAppendVolume).P("$a6", c.ImportEpubBook).P("$a7", c.ImportEpubSeries).P("$a8", c.ImportMylarSeries)
                .P("$a9", c.ImportLocalArtwork).P("$a10", c.ImportBarcodeIsbn).P("$a11", c.ScanForceModifiedTime).P("$interval", KomgaEnumNames.Of(c.ScanInterval))
                .P("$a12", c.ScanOnStartup).P("$a13", c.ScanCbx).P("$a14", c.ScanPdf).P("$a15", c.ScanEpub)
                .P("$exclusions", JsonSerializer.Serialize(c.ScanDirectoryExclusions, KomgaJsonContext.Default.IReadOnlyListString))
                .P("$a16", c.RepairExtensions).P("$a17", c.ConvertToCbz ?? false).P("$a18", c.EmptyTrashAfterScan).P("$cover", KomgaEnumNames.Of(c.SeriesCover))
                .P("$a19", c.HashFiles).P("$a20", c.HashPages).P("$a21", c.HashKoreader).P("$a22", c.AnalyzeDimensions).P("$oneshots", c.OneshotsDirectory)
                .P("$writable", c.Writable).P("$target", c.ConvertTargetLibraryId).P("$text", c.ConvertTextBooks).P("$includeText", c.IncludeTextBooks)
                .P("$solid", c.ConvertSolidArchives).P("$watch", c.WatchForChanges).P("$settle", c.WatchSettleSeconds).P("$now", now);
            command.ExecuteNonQuery();
            return Get(session, id)!;
        }, cancellationToken);
    }

    /// <summary>Applies a PATCH (null/absent fields kept); null when the library does not exist</summary>
    public Task<LibraryDto?> UpdateAsync(string libraryId, LibraryUpdateDto update, CancellationToken cancellationToken = default)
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
                ConvertTargetLibraryId = u.ConvertTargetLibraryId.IsSet ? u.ConvertTargetLibraryId.Value : l.ConvertTargetLibraryId,
                ConvertTextBooks = u.ConvertTextBooks ?? l.ConvertTextBooks,
                IncludeTextBooks = u.IncludeTextBooks ?? l.IncludeTextBooks,
                ConvertSolidArchives = u.ConvertSolidArchives ?? l.ConvertSolidArchives,
                WatchForChanges = u.WatchForChanges ?? l.WatchForChanges,
                WatchSettleSeconds = u.WatchSettleSeconds ?? l.WatchSettleSeconds,
            };
            var command = session.Command("""
                UPDATE library SET name = $name, root = $root, import_comicinfo_book = $a1, import_comicinfo_series = $a2, import_comicinfo_collection = $a3,
                    import_comicinfo_readlist = $a4, import_comicinfo_series_append_volume = $a5, import_epub_book = $a6, import_epub_series = $a7,
                    import_mylar_series = $a8, import_local_artwork = $a9, import_barcode_isbn = $a10, scan_force_modified_time = $a11,
                    scan_interval = $interval, scan_on_startup = $a12, scan_cbx = $a13, scan_pdf = $a14, scan_epub = $a15,
                    scan_directory_exclusions = $exclusions, repair_extensions = $a16, convert_to_cbz = $a17, empty_trash_after_scan = $a18,
                    series_cover = $cover, hash_files = $a19, hash_pages = $a20, hash_koreader = $a21, analyze_dimensions = $a22,
                    oneshots_directory = $oneshots, writable = $writable, convert_target_library_id = $target, convert_text_books = $text,
                    include_text_books = $includeText, convert_solid_archives = $solid, watch_for_changes = $watch,
                    watch_settle_seconds = $settle, last_modified_date = $now
                WHERE id = $id
                """);
            var c = merged;
            command.P("$id", libraryId).P("$name", c.Name).P("$root", c.Root)
                .P("$a1", c.ImportComicInfoBook).P("$a2", c.ImportComicInfoSeries).P("$a3", c.ImportComicInfoCollection).P("$a4", c.ImportComicInfoReadList)
                .P("$a5", c.ImportComicInfoSeriesAppendVolume).P("$a6", c.ImportEpubBook).P("$a7", c.ImportEpubSeries).P("$a8", c.ImportMylarSeries)
                .P("$a9", c.ImportLocalArtwork).P("$a10", c.ImportBarcodeIsbn).P("$a11", c.ScanForceModifiedTime).P("$interval", KomgaEnumNames.Of(c.ScanInterval))
                .P("$a12", c.ScanOnStartup).P("$a13", c.ScanCbx).P("$a14", c.ScanPdf).P("$a15", c.ScanEpub)
                .P("$exclusions", JsonSerializer.Serialize(c.ScanDirectoryExclusions, KomgaJsonContext.Default.IReadOnlyListString))
                .P("$a16", c.RepairExtensions).P("$a17", c.ConvertToCbz).P("$a18", c.EmptyTrashAfterScan).P("$cover", KomgaEnumNames.Of(c.SeriesCover))
                .P("$a19", c.HashFiles).P("$a20", c.HashPages).P("$a21", c.HashKoreader).P("$a22", c.AnalyzeDimensions).P("$oneshots", c.OneshotsDirectory)
                .P("$writable", c.Writable).P("$target", c.ConvertTargetLibraryId).P("$text", c.ConvertTextBooks).P("$includeText", c.IncludeTextBooks)
                .P("$solid", c.ConvertSolidArchives).P("$watch", c.WatchForChanges).P("$settle", c.WatchSettleSeconds).P("$now", session.Now());
            command.ExecuteNonQuery();
            if (merged.IncludeTextBooks != l.IncludeTextBooks)
            {
                // text books join or leave the catalogue
                IgnoreSql.Refresh(session, "b.library_id = $l", command => command.P("$l", libraryId));
            }
            return Get(session, libraryId);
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
            var delete = session.Command("DELETE FROM library WHERE id = $id");
            delete.P("$id", libraryId);
            delete.ExecuteNonQuery();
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

    internal static LibraryDto? Get(DbSession session, string libraryId)
    {
        var command = session.Command($"SELECT {Columns} FROM library WHERE id = $id");
        command.P("$id", libraryId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    private static LibraryDto Map(SqliteDataReader r) => new()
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
        ScanInterval = KomgaEnumNames.ParseScanInterval(r.GetString(14)),
        ScanOnStartup = r.Bool(15),
        ScanCbx = r.Bool(16),
        ScanPdf = r.Bool(17),
        ScanEpub = r.Bool(18),
        ScanDirectoryExclusions = JsonSerializer.Deserialize(r.GetString(19), KomgaJsonContext.Default.IReadOnlyListString) ?? [],
        RepairExtensions = r.Bool(20),
        ConvertToCbz = r.Bool(21),
        EmptyTrashAfterScan = r.Bool(22),
        SeriesCover = KomgaEnumNames.ParseSeriesCover(r.GetString(23)),
        HashFiles = r.Bool(24),
        HashPages = r.Bool(25),
        HashKoreader = r.Bool(26),
        AnalyzeDimensions = r.Bool(27),
        OneshotsDirectory = r.StrOrNull(28),
        Unavailable = !r.IsDBNull(29),
        Writable = r.Bool(30),
        ConvertTargetLibraryId = r.StrOrNull(31),
        ConvertTextBooks = r.Bool(32),
        IncludeTextBooks = r.Bool(33),
        ConvertSolidArchives = r.Bool(34),
        WatchForChanges = r.Bool(35),
        WatchSettleSeconds = r.GetInt32(36),
    };
}
