using System.Text.Json;
using Microsoft.Data.Sqlite;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Import folders (docs/imports.md): the folder of each library (<c>import_folder</c>), the files found there and what became of
/// them (<c>import_item</c>), and the journal of their file operations (<c>import_operation</c>).
/// </summary>
public sealed class ImportRepository(Database database) : IImportRepository
{
    private const string FolderColumns = "library_id, path, mode, created_date, last_modified_date, clean_up";

    private const string ItemColumns = """
        id, library_id, path, file_size, file_last_modified, file_hash, format, pages, state, reason, detail, clues, target,
        duplicate_book_id, held, book_id, placed_path, original_path, placed_date, created_date, last_modified_date, converted, placed_hash,
        quality, replaces_book_id
        """;

    private static ImportFolder ReadFolder(SqliteDataReader r) => new()
    {
        LibraryId = r.GetString(0),
        Path = r.GetString(1),
        Mode = r.GetString(2),
        CreatedDate = r.Time(3),
        LastModifiedDate = r.Time(4),
        CleanUp = r.StrOrNull(5) is { } cleanUp ? cleanUp.Split(' ', StringSplitOptions.RemoveEmptyEntries) : ImportCleanUp.Default,
    };

    private static ImportItem ReadItem(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        LibraryId = r.GetString(1),
        Path = r.GetString(2),
        FileSize = r.GetInt64(3),
        FileLastModified = r.Time(4),
        FileHash = r.GetString(5),
        Format = r.StrOrNull(6),
        Pages = r.Int(7),
        State = r.GetString(8),
        Reason = r.StrOrNull(9),
        Detail = r.StrOrNull(10),
        Clues = JsonSerializer.Deserialize(r.GetString(11), DataJsonContext.Default.ListImportClue) ?? [],
        Target = r.StrOrNull(12) is { } target ? JsonSerializer.Deserialize(target, DataJsonContext.Default.ImportTarget) : null,
        DuplicateBookId = r.StrOrNull(13),
        Held = r.Bool(14),
        BookId = r.StrOrNull(15),
        PlacedPath = r.StrOrNull(16),
        OriginalPath = r.StrOrNull(17),
        PlacedDate = r.TimeOrNull(18),
        CreatedDate = r.Time(19),
        LastModifiedDate = r.Time(20),
        Converted = r.Bool(21),
        PlacedHash = r.StrOrNull(22),
        Quality = r.StrOrNull(23) is { } quality ? JsonSerializer.Deserialize(quality, DataJsonContext.Default.ImportQualityComparison) : null,
        ReplacesBookId = r.StrOrNull(24),
    };

    public Task<List<ImportFolder>> ListFoldersAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {FolderColumns} FROM import_folder ORDER BY library_id");
            var list = new List<ImportFolder>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadFolder(reader));
            }
            return list;
        }, cancellationToken);

    public Task<ImportFolder?> GetFolderAsync(string libraryId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session => GetFolder(session, libraryId), cancellationToken);

    private static ImportFolder? GetFolder(DbSession session, string libraryId)
    {
        var command = session.Command($"SELECT {FolderColumns} FROM import_folder WHERE library_id = $id");
        command.P("$id", libraryId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadFolder(reader) : null;
    }

    public Task<ImportFolder> SaveFolderAsync(string libraryId, string path, string mode, IReadOnlyList<string> cleanUp, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var now = session.Now();
            var command = session.Command("""
                INSERT INTO import_folder (library_id, path, mode, clean_up, created_date, last_modified_date) VALUES ($id, $path, $mode, $cleanUp, $now, $now)
                ON CONFLICT (library_id) DO UPDATE SET path = excluded.path, mode = excluded.mode, clean_up = excluded.clean_up,
                    last_modified_date = excluded.last_modified_date
                """);
            command.P("$id", libraryId).P("$path", path).P("$mode", mode).P("$cleanUp", string.Join(' ', cleanUp)).P("$now", now);
            command.ExecuteNonQuery();
            return GetFolder(session, libraryId)!;
        }, cancellationToken);

    public Task<bool> DeleteFolderAsync(string libraryId, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM import_folder WHERE library_id = $id");
            command.P("$id", libraryId);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);

    public Task<Dictionary<string, ImportCounts>> CountsAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var states = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            var command = session.Command("SELECT library_id, state, count(*) FROM import_item GROUP BY library_id, state");
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var library = reader.GetString(0);
                    if (!states.TryGetValue(library, out var counts))
                    {
                        states[library] = counts = new Dictionary<string, int>(StringComparer.Ordinal);
                    }
                    counts[reader.GetString(1)] = reader.GetInt32(2);
                }
            }
            var originals = new Dictionary<string, (int Count, long Bytes)>(StringComparer.Ordinal);
            var kept = session.Command("SELECT library_id, count(*), coalesce(sum(original_size), 0) FROM import_item WHERE state IN ('PLACED', 'REMOVED') AND original_path IS NOT NULL GROUP BY library_id");
            using (var reader = kept.ExecuteReader())
            {
                while (reader.Read())
                {
                    originals[reader.GetString(0)] = (reader.GetInt32(1), reader.GetInt64(2));
                }
            }
            var result = new Dictionary<string, ImportCounts>(StringComparer.Ordinal);
            foreach (var library in states.Keys.Union(originals.Keys))
            {
                var original = originals.GetValueOrDefault(library);
                result[library] = new ImportCounts(states.GetValueOrDefault(library) ?? [], original.Count, original.Bytes);
            }
            return result;
        }, cancellationToken);

    public Task<List<ImportItem>> ListItemsAsync(string? libraryId, IReadOnlyCollection<string> states, int limit, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            // states are fixed names (checked by the caller), passed as parameters all the same
            var stateParameters = states.Select((_, index) => "$s" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
            using var command = session.NewCommand($"""
                SELECT {ItemColumns} FROM import_item
                WHERE ($library IS NULL OR library_id = $library){(states.Count == 0 ? "" : $" AND state IN ({string.Join(", ", stateParameters)})")}
                ORDER BY last_modified_date DESC, id DESC LIMIT $limit
                """);
            command.P("$library", libraryId).P("$limit", limit);
            var i = 0;
            foreach (var state in states)
            {
                command.P(stateParameters[i++], state);
            }
            var list = new List<ImportItem>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadItem(reader));
            }
            return list;
        }, cancellationToken);

    public Task<ImportItem?> GetItemAsync(long id, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session => GetItem(session, id), cancellationToken);

    private static ImportItem? GetItem(DbSession session, long id)
    {
        var command = session.Command($"SELECT {ItemColumns} FROM import_item WHERE id = $id");
        command.P("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadItem(reader) : null;
    }

    public Task<Dictionary<string, ImportItem>> OpenItemsAsync(string libraryId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT {ItemColumns} FROM import_item
                WHERE library_id = $library AND state IN ('WAITING', 'NEEDS_DECISION', 'READY', 'DUPLICATE', 'FAILED')
                """);
            command.P("$library", libraryId);
            var items = new Dictionary<string, ImportItem>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var item = ReadItem(reader);
                items[item.Path] = item;
            }
            return items;
        }, cancellationToken);

    public Task<ImportItem> AddItemAsync(ImportItem item, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var now = session.Now();
            var command = session.Command("""
                INSERT INTO import_item (library_id, path, file_size, file_last_modified, state, created_date, last_modified_date)
                VALUES ($library, $path, $size, $modified, $state, $now, $now) RETURNING id
                """);
            command.P("$library", item.LibraryId).P("$path", item.Path).P("$size", item.FileSize).P("$modified", item.FileLastModified)
                .P("$state", item.State).P("$now", now);
            var id = command.ScalarLong();
            return item with { Id = id, CreatedDate = now, LastModifiedDate = now };
        }, cancellationToken);

    public Task<ImportItem> UpdateItemAsync(ImportItem item, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var now = session.Now();
            var command = session.Command("""
                UPDATE import_item SET path = $path, file_size = $size, file_last_modified = $modified, file_hash = $hash, format = $format,
                    pages = $pages, state = $state, reason = $reason, detail = $detail, clues = $clues, target = $target,
                    duplicate_book_id = $duplicate, held = $held, book_id = $book, placed_path = $placed, original_path = $original,
                    original_size = CASE WHEN $original IS NULL THEN 0 ELSE $size END, placed_date = $placedDate, last_modified_date = $now,
                    converted = $converted, placed_hash = $placedHash, quality = $quality, replaces_book_id = $replaces
                WHERE id = $id
                """);
            command.P("$id", item.Id).P("$path", item.Path).P("$size", item.FileSize).P("$modified", item.FileLastModified).P("$hash", item.FileHash)
                .P("$format", item.Format).P("$pages", item.Pages).P("$state", item.State).P("$reason", item.Reason).P("$detail", item.Detail)
                .P("$clues", JsonSerializer.Serialize(item.Clues.ToList(), DataJsonContext.Default.ListImportClue))
                .P("$target", item.Target is null ? null : JsonSerializer.Serialize(item.Target, DataJsonContext.Default.ImportTarget))
                .P("$duplicate", item.DuplicateBookId).P("$held", item.Held).P("$book", item.BookId).P("$placed", item.PlacedPath)
                .P("$original", item.OriginalPath).P("$placedDate", item.PlacedDate).P("$now", now)
                .P("$converted", item.Converted).P("$placedHash", item.PlacedHash)
                .P("$quality", item.Quality is null ? null : JsonSerializer.Serialize(item.Quality, DataJsonContext.Default.ImportQualityComparison))
                .P("$replaces", item.ReplacesBookId);
            command.ExecuteNonQuery();
            return item with { LastModifiedDate = now };
        }, cancellationToken);

    public Task DeleteItemsAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM import_item WHERE id = $id");
            foreach (var id in ids)
            {
                command.Parameters.Clear();
                command.P("$id", id);
                command.ExecuteNonQuery();
            }
        }, cancellationToken);

    public Task<List<ImportItem>> KeptOriginalsAsync(string? libraryId, DateTime? before, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT {ItemColumns} FROM import_item
                WHERE state IN ('PLACED', 'REMOVED') AND original_path IS NOT NULL AND ($library IS NULL OR library_id = $library) AND ($before IS NULL OR coalesce(placed_date, last_modified_date) < $before)
                ORDER BY id
                """);
            command.P("$library", libraryId).P("$before", before);
            var list = new List<ImportItem>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadItem(reader));
            }
            return list;
        }, cancellationToken);

    public Task AddOperationAsync(long itemId, string kind, string source, string? destination, string? hash, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("""
                INSERT INTO import_operation (item_id, kind, source, destination, hash, date) VALUES ($item, $kind, $source, $destination, $hash, $now)
                """);
            command.P("$item", itemId).P("$kind", kind).P("$source", source).P("$destination", destination).P("$hash", hash).P("$now", session.Now());
            command.ExecuteNonQuery();
        }, cancellationToken);

    public Task<List<ImportOperation>> OperationsAsync(long itemId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT id, item_id, kind, source, destination, hash, date, undone_date FROM import_operation WHERE item_id = $item ORDER BY id
                """);
            command.P("$item", itemId);
            var list = new List<ImportOperation>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new ImportOperation(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.StrOrNull(4),
                    reader.StrOrNull(5), reader.Time(6), reader.TimeOrNull(7)));
            }
            return list;
        }, cancellationToken);

    public Task UndoOperationsAsync(long itemId, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("UPDATE import_operation SET undone_date = $now WHERE item_id = $item AND undone_date IS NULL");
            command.P("$item", itemId).P("$now", session.Now());
            command.ExecuteNonQuery();
        }, cancellationToken);

    public Task<List<(ImportSeriesCandidate Candidate, string Url)>> SeriesAsync(string libraryId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT s.id, s.name, m.title, s.url FROM series s JOIN series_metadata m ON m.series_id = s.id
                WHERE s.library_id = $library AND s.deleted_date IS NULL AND s.oneshot = 0
                ORDER BY s.id
                """);
            command.P("$library", libraryId);
            var list = new List<(ImportSeriesCandidate, string)>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add((new ImportSeriesCandidate(reader.GetString(0), reader.GetString(1), reader.GetString(2), null), reader.GetString(3)));
            }
            return list;
        }, cancellationToken);

    public async Task<ImportOneshot?> OneshotAsync(string libraryId, string seriesId, CancellationToken cancellationToken = default) =>
        (await OneshotsAsync(libraryId, seriesId, cancellationToken)).FirstOrDefault();

    public Task<List<ImportOneshot>> OneshotsAsync(string libraryId, CancellationToken cancellationToken = default) =>
        OneshotsAsync(libraryId, null, cancellationToken);

    private Task<List<ImportOneshot>> OneshotsAsync(string libraryId, string? seriesId, CancellationToken cancellationToken) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT s.id, m.title, b.id, b.url FROM series s
                JOIN series_metadata m ON m.series_id = s.id
                JOIN book b ON b.series_id = s.id
                WHERE s.library_id = $library AND ($series IS NULL OR s.id = $series) AND s.oneshot = 1 AND s.deleted_date IS NULL
                    AND b.deleted_date IS NULL AND {SupersedeSql.Counted("b")}
                ORDER BY s.id, b.id
                """);
            command.P("$library", libraryId);
            command.P("$series", seriesId);
            var list = new List<ImportOneshot>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new ImportOneshot(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
            }
            return list;
        }, cancellationToken);

    public Task<List<string>> NumbersAsync(string seriesId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            // the metadata number is the position in the series unless it came from the file (ComicInfo) or an edit
            var command = session.Command("""
                SELECT CASE WHEN m.number_source = 1 OR m.number_lock = 1 THEN m.number ELSE b.file_number END
                FROM book b JOIN book_metadata m ON m.book_id = b.id
                WHERE b.series_id = $series AND b.deleted_date IS NULL
                """);
            command.P("$series", seriesId);
            var list = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.StrOrNull(0) is { Length: > 0 } number)
                {
                    list.Add(number);
                }
            }
            return list;
        }, cancellationToken);

    public Task<List<(string BookId, string Number)>> NumberedBooksAsync(string seriesId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT b.id, CASE WHEN m.number_source = 1 OR m.number_lock = 1 THEN m.number ELSE b.file_number END
                FROM book b JOIN book_metadata m ON m.book_id = b.id
                WHERE b.series_id = $series AND b.deleted_date IS NULL
                ORDER BY b.id
                """);
            command.P("$series", seriesId);
            var list = new List<(string, string)>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.StrOrNull(1) is { Length: > 0 } number)
                {
                    list.Add((reader.GetString(0), number));
                }
            }
            return list;
        }, cancellationToken);

    public Task<(string BookId, string Reason)?> FindDuplicateAsync(string libraryId, string hash, string? isbn, CancellationToken cancellationToken = default) =>
        database.ReadAsync<(string, string)?>(session =>
        {
            if (hash.Length > 0)
            {
                var byHash = session.Command($"SELECT id FROM book WHERE id IN ({KnownHashSql.BookIds("$hash")}) AND library_id = $library AND deleted_date IS NULL LIMIT 1");
                byHash.P("$library", libraryId).P("$hash", hash);
                if (byHash.ScalarString() is { } id)
                {
                    return (id, ImportReasons.SameFile);
                }
            }
            if (!string.IsNullOrEmpty(isbn))
            {
                var byIsbn = session.Command("""
                    SELECT b.id FROM book b JOIN book_metadata m ON m.book_id = b.id
                    WHERE b.library_id = $library AND m.isbn = $isbn AND b.deleted_date IS NULL LIMIT 1
                    """);
                byIsbn.P("$library", libraryId).P("$isbn", isbn);
                if (byIsbn.ScalarString() is { } id)
                {
                    return (id, ImportReasons.SameIsbn);
                }
            }
            return null;
        }, cancellationToken);

    public Task<ImportLibraryBook?> LibraryBookAsync(string bookId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT b.id, b.library_id, b.url, b.file_size, s.id, sm.title, s.url, s.oneshot, bm.title,
                    CASE WHEN bm.number_source = 1 OR bm.number_lock = 1 THEN bm.number ELSE coalesce(b.file_number, bm.number) END,
                    coalesce(m.media_type, ''), coalesce(m.status, '')
                FROM book b
                JOIN series s ON s.id = b.series_id
                JOIN series_metadata sm ON sm.series_id = s.id
                JOIN book_metadata bm ON bm.book_id = b.id
                LEFT JOIN media m ON m.book_id = b.id
                WHERE b.id = $book AND b.deleted_date IS NULL
                """);
            command.P("$book", bookId);
            ImportLibraryBook? book;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return null;
                }
                book = new ImportLibraryBook(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetString(4),
                    reader.GetString(5), reader.GetString(6), reader.Bool(7), reader.StrOrNull(8), reader.StrOrNull(9), reader.GetString(10), null)
                    { MediaStatus = reader.GetString(11) };
            }
            if (book.MediaStatus != "READY")
            {
                return book;
            }
            var pages = session.Command($"SELECT width, height, coalesce(file_size, 0), media_type FROM media_page WHERE book_key = {PageSql.BookKey("$book")} ORDER BY number");
            pages.P("$book", bookId);
            var list = new List<(int?, int?, long, string?)>();
            using (var reader = pages.ExecuteReader())
            {
                while (reader.Read())
                {
                    list.Add((reader.IsDBNull(0) ? null : reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.GetInt64(2), reader.PageMediaType(3)));
                }
            }
            return list.Count == 0 ? book : book with { Quality = ImportQuality.Measure(list, book.FileSize) };
        }, cancellationToken);

    public Task<int> PruneAsync(DateTime before, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("""
                DELETE FROM import_item WHERE state = 'PLACED' AND original_path IS NULL AND last_modified_date < $before
                """);
            command.P("$before", before);
            return command.ExecuteNonQuery();
        }, cancellationToken);
}
