using System.Text.Json;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// What this server offers to other servers' syncs (the sync source API, docs/remote-sync.md): the books of the libraries an admin
/// shares (<c>sync_share</c>) that the calling user can see, with the same rules as every list (content restrictions, ignored files,
/// originals hidden by a replacement, the trash left out). Paged by id (keyset), never by offset.
/// </summary>
public sealed class SyncSourceRepository(Database database) : ISyncSourceRepository
{
    /// <summary>The shared libraries the caller sees, narrowed to <paramref name="libraryIds"/> when not empty</summary>
    private static string Shared(LibraryAccess access, IReadOnlyCollection<string> libraryIds, SqlParams p, string column)
    {
        var sql = $"{column} IN (SELECT library_id FROM sync_share)";
        if (access.LibraryIds is { } visible)
        {
            sql += visible.Count == 0 ? " AND 0" : $" AND {column} IN (SELECT value FROM json_each({p.Add(Db.JsonArray(visible))}))";
        }
        if (libraryIds.Count > 0)
        {
            sql += $" AND {column} IN (SELECT value FROM json_each({p.Add(Db.JsonArray(libraryIds))}))";
        }
        return sql;
    }

    private static string BookFilter(LibraryAccess access, IReadOnlyCollection<string> libraryIds, SqlParams p) =>
        $"b.deleted_date IS NULL AND {Shared(access, libraryIds, p, "b.library_id")} AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}";

    public Task<List<SyncSourceLibrary>> LibrariesAsync(LibraryAccess access, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var command = session.Command($"""
                SELECT l.id, l.name,
                    (SELECT COUNT(*) FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id WHERE b.library_id = l.id AND {BookFilter(access, [], p)}),
                    (SELECT COALESCE(SUM(b.file_size), 0) FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id WHERE b.library_id = l.id AND {BookFilter(access, [], p)})
                FROM library l
                WHERE {Shared(access, [], p, "l.id")}
                ORDER BY l.name COLLATE NOCASE, l.id
                """);
            p.ApplyTo(command);
            var list = new List<SyncSourceLibrary>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SyncSourceLibrary(reader.GetString(0), reader.GetString(1), reader.Int(2), reader.Long(3)));
            }
            return list;
        }, cancellationToken);

    public Task<List<SyncSourceSeries>> SeriesAsync(LibraryAccess access, IReadOnlyCollection<string> libraryIds, string? search, string? after, int size,
        CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var searchSql = string.IsNullOrWhiteSpace(search) ? "1" : $"instr(lower(sm.title), {p.Add(search.Trim().ToLowerInvariant())}) > 0";
            var command = session.Command($"""
                SELECT s.id, s.library_id, sm.title,
                    (SELECT COUNT(*) FROM book b WHERE b.series_id = s.id AND {BookFilter(access, libraryIds, p)}),
                    (SELECT json_group_array(x.label) FROM series_sharing_label x WHERE x.series_id = s.id)
                FROM series s JOIN series_metadata sm ON sm.series_id = s.id
                WHERE s.id > {p.Add(after ?? "")} AND s.deleted_date IS NULL AND {Shared(access, libraryIds, p, "s.library_id")} AND {AccessSql.Series(access, p)}
                  AND {searchSql}
                ORDER BY s.id LIMIT {p.Add(size)}
                """);
            p.ApplyTo(command);
            var list = new List<SyncSourceSeries>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SyncSourceSeries(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Int(3),
                    JsonSerializer.Deserialize(reader.GetString(4), DataJsonContext.Default.IReadOnlyListString) ?? []));
            }
            return list;
        }, cancellationToken);

    public Task<List<SyncSourceBook>> BooksAsync(LibraryAccess access, IReadOnlyCollection<string> libraryIds, string? seriesId, string? after, int size,
        CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var seriesSql = seriesId is null ? "" : $" AND b.series_id = {p.Add(seriesId)}";
            var command = session.Command($"""
                SELECT b.id, b.series_id, b.library_id, sm.title, s.url, b.url, b.file_size, {KnownHashSql.OfFile}, COALESCE(bm.isbn, ''), b.oneshot,
                    b.file_hash, (SELECT json_group_array(k.file_hash) FROM book_known_hash k WHERE k.book_id = b.id)
                FROM book b JOIN series s ON s.id = b.series_id JOIN series_metadata sm ON sm.series_id = b.series_id
                    LEFT JOIN book_metadata bm ON bm.book_id = b.id LEFT JOIN book_file_write w ON w.book_id = b.id
                WHERE b.id > {p.Add(after ?? "")} AND {BookFilter(access, libraryIds, p)}{seriesSql}
                ORDER BY b.id LIMIT {p.Add(size)}
                """);
            p.ApplyTo(command);
            var list = new List<SyncSourceBook>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var oneshot = reader.Bool(9);
                var hash = reader.Str(7);
                var known = Db.ParseStrings(reader.GetString(11)).Append(reader.Str(10)).Where(other => other.Length > 0 && other != hash).ToList();
                list.Add(new SyncSourceBook(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    oneshot ? "" : Path.GetFileName(reader.GetString(4).TrimEnd('/', '\\')), Path.GetFileName(reader.GetString(5)), reader.Long(6),
                    hash, reader.GetString(8), oneshot, known));
            }
            return list;
        }, cancellationToken);

    public Task<(string Path, long Size, string FileName)?> FileAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default) =>
        database.ReadAsync<(string, long, string)?>(session =>
        {
            var p = new SqlParams();
            var command = session.Command($"""
                SELECT b.url, b.file_size FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id
                WHERE b.id = {p.Add(bookId)} AND {BookFilter(access, [], p)}
                """);
            p.ApplyTo(command);
            using var reader = command.ExecuteReader();
            return reader.Read() ? (reader.GetString(0), reader.Long(1), Path.GetFileName(reader.GetString(0))) : null;
        }, cancellationToken);

    public Task<bool> IsSharedSeriesAsync(string seriesId, LibraryAccess access, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var command = session.Command($"""
                SELECT COUNT(*) FROM series s JOIN series_metadata sm ON sm.series_id = s.id
                WHERE s.id = {p.Add(seriesId)} AND s.deleted_date IS NULL AND {Shared(access, [], p, "s.library_id")} AND {AccessSql.Series(access, p)}
                """);
            p.ApplyTo(command);
            return command.ScalarLong() > 0;
        }, cancellationToken);
}
