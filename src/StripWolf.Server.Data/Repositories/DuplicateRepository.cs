using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>
/// Duplicates (<c>GET /api/stripwolf/v1/duplicates</c>): groups of books the caller can see that are identical files (the same file
/// hash) or the same comic in different files (the same ISBN). Read-only. The candidate keys come from the indexes
/// (<c>ix_book_file_hash</c>, <c>ix_book_metadata_isbn</c>: a hash or ISBN that occurs more than once among the books not in the
/// trash); only the books of those keys are then checked against the caller's access (libraries, content restrictions, ignored files,
/// originals hidden by a replacement), so the cost grows with the number of duplicates, not with the library. An ISBN group whose
/// books are all one identical file is left out (the file group shows them).
/// </summary>
public sealed class DuplicateRepository(Database database)
{
    /// <summary>The members of every group the caller sees: rows (reason, key, book id, library id, file hash)</summary>
    private static string Members(LibraryAccess access, SqlParams p)
    {
        var visible = $"b.deleted_date IS NULL AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}";
        return $"""
            SELECT '{DuplicateReasons.File}' AS reason, b.file_hash AS key, b.id, b.library_id, b.file_hash AS hash
            FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE b.file_hash IN (SELECT file_hash FROM book WHERE file_hash <> '' AND deleted_date IS NULL GROUP BY file_hash HAVING COUNT(*) > 1)
              AND {visible}
            UNION ALL
            SELECT '{DuplicateReasons.Isbn}', bm.isbn, b.id, b.library_id, CASE WHEN b.file_hash = '' THEN b.id ELSE b.file_hash END
            FROM book_metadata bm JOIN book b ON b.id = bm.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE bm.isbn IN (SELECT m.isbn FROM book_metadata m JOIN book x ON x.id = m.book_id
                              WHERE m.isbn <> '' AND x.deleted_date IS NULL GROUP BY m.isbn HAVING COUNT(*) > 1)
              AND {visible}
            """;
    }

    /// <summary>
    /// One page of groups, ordered by reason (identical files first) and the series title of their first book. <paramref name="libraryId"/>
    /// keeps the groups with a book in that library (the group still lists its books in other visible libraries);
    /// <paramref name="reason"/> one of <see cref="DuplicateReasons"/>. Read state is <paramref name="userId"/>'s.
    /// </summary>
    public Task<KomgaPage<DuplicateGroupDto>> ListAsync(LibraryAccess access, string userId, PageRequest page, string? libraryId = null, string? reason = null,
        CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var members = Members(access, p);
            var filters = new List<string>();
            if (!string.IsNullOrEmpty(reason))
            {
                filters.Add($"g.reason = {p.Add(reason)}");
            }
            if (!string.IsNullOrEmpty(libraryId))
            {
                filters.Add($"EXISTS (SELECT 1 FROM m WHERE m.reason = g.reason AND m.key = g.key AND m.library_id = {p.Add(libraryId)})");
            }
            var where = filters.Count > 0 ? "WHERE " + string.Join(" AND ", filters) : "";
            var groupsSql = $"""
                WITH m AS MATERIALIZED ({members}),
                     g AS (SELECT reason, key FROM m GROUP BY reason, key
                           HAVING COUNT(DISTINCT hash) > 1 OR (reason = '{DuplicateReasons.File}' AND COUNT(*) > 1))
                SELECT g.reason, g.key,
                    (SELECT MIN(sm.title_sort_key) FROM m JOIN book b ON b.id = m.id JOIN series_metadata sm ON sm.series_id = b.series_id
                     WHERE m.reason = g.reason AND m.key = g.key) AS sort
                FROM g {where}
                """;
            long total;
            using (var count = session.NewCommand($"SELECT COUNT(*) FROM ({groupsSql})"))
            {
                p.ApplyTo(count);
                total = count.ScalarLong();
            }
            var limit = page.Unpaged ? "" : $" LIMIT {page.Size} OFFSET {(long)page.Page * page.Size}";
            var keys = new List<(string Reason, string Key)>();
            using (var command = session.NewCommand($"{groupsSql} ORDER BY g.reason, sort, g.key{limit}"))
            {
                p.ApplyTo(command);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    keys.Add((reader.GetString(0), reader.GetString(1)));
                }
            }
            var books = Books(session, access, userId, keys);
            var content = keys.Select(k => new DuplicateGroupDto(k.Reason, k.Key, books.GetValueOrDefault(k) ?? [])).ToList();
            return page.Unpaged
                ? KomgaPage.Create<DuplicateGroupDto>(content, 0, (int)Math.Max(total, 20), total, true)
                : KomgaPage.Create<DuplicateGroupDto>(content, page.Page, page.Size, total, true);
        }, cancellationToken);
    }

    /// <summary>The visible books of the given groups, with library, path, format and the caller's read state</summary>
    private static Dictionary<(string, string), List<DuplicateBookDto>> Books(DbSession session, LibraryAccess access, string userId, List<(string Reason, string Key)> keys)
    {
        var result = new Dictionary<(string, string), List<DuplicateBookDto>>();
        if (keys.Count == 0)
        {
            return result;
        }
        var p = new SqlParams();
        var hashes = p.Add(Db.JsonArray(keys.Where(k => k.Reason == DuplicateReasons.File).Select(k => k.Key).ToList()));
        var isbns = p.Add(Db.JsonArray(keys.Where(k => k.Reason == DuplicateReasons.Isbn).Select(k => k.Key).ToList()));
        var user = p.Add(userId);
        var visible = $"b.deleted_date IS NULL AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}";
        const string Columns = """
            b.id, b.series_id, b.library_id, l.name, sm.title, bm.title, bm.number, b.file_size, md.media_type, b.url, md.page_count, bm.isbn,
            bm.isbn_source, r.page, r.completed, l.name COLLATE NOCASE, sm.title_sort_key, bm.number_sort
            """;
        var rel = IgnoreSql.RelativePath("b", "l");
        var from = $"""
            FROM book b JOIN book_metadata bm ON bm.book_id = b.id JOIN media md ON md.book_id = b.id JOIN library l ON l.id = b.library_id
            JOIN series_metadata sm ON sm.series_id = b.series_id LEFT JOIN read_progress r ON r.book_id = b.id AND r.user_id = {user}
            """;
        using var command = session.NewCommand($"""
            SELECT '{DuplicateReasons.File}', b.file_hash, {rel}, {Columns} {from}
            WHERE b.file_hash IN (SELECT value FROM json_each({hashes})) AND {visible}
            UNION ALL
            SELECT '{DuplicateReasons.Isbn}', bm.isbn, {rel}, {Columns} {from}
            WHERE bm.isbn IN (SELECT value FROM json_each({isbns})) AND {visible}
            ORDER BY 1, 2, 19, 20, 21, 4
            """);
        p.ApplyTo(command);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var key = (reader.GetString(0), reader.GetString(1));
            if (!result.TryGetValue(key, out var list))
            {
                result[key] = list = [];
            }
            var isbn = reader.GetString(14);
            list.Add(new DuplicateBookDto(
                reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetString(8),
                reader.GetString(9), reader.GetString(2), reader.Long(10), IgnoredFileRepository.Format(reader.GetString(11), reader.GetString(12)),
                reader.Int(13), isbn, isbn.Length == 0 ? null : reader.StrOrNull(15) is { Length: > 0 } source ? source : null,
                reader.IntOrNull(16), reader.Bool(17)));
        }
        return result;
    }

    /// <summary>Groups per library the caller sees (a group with books in two libraries counts for both); libraries without groups are left out</summary>
    public Task<Dictionary<string, int>> CountByLibraryAsync(LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var members = Members(access, p);
            using var command = session.NewCommand($"""
                WITH m AS MATERIALIZED ({members}),
                     g AS (SELECT reason, key FROM m GROUP BY reason, key
                           HAVING COUNT(DISTINCT hash) > 1 OR (reason = '{DuplicateReasons.File}' AND COUNT(*) > 1))
                SELECT m.library_id, COUNT(DISTINCT m.reason || ':' || m.key) FROM m JOIN g ON g.reason = m.reason AND g.key = m.key GROUP BY m.library_id
                """);
            p.ApplyTo(command);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                counts[reader.GetString(0)] = reader.GetInt32(1);
            }
            return counts;
        }, cancellationToken);
    }
}
