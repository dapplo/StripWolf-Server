using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Duplicates (<c>GET /api/stripwolf/v1/duplicates</c>): groups of books the caller can see that are identical files (the same file
/// hash) or the same comic in different files (the same ISBN, or the same other barcode number from <c>book_gtin</c>). The candidate
/// keys come from the indexes (<c>ix_book_file_hash</c>, <c>ix_book_metadata_isbn</c>, <c>ix_book_gtin_gtin</c>: a hash, ISBN or GTIN
/// that occurs more than once among the books not in the trash); only the books of those keys are then checked against the caller's
/// access (libraries, content restrictions, ignored files, originals hidden by a replacement), so the cost grows with the number of
/// duplicates, not with the library. An ISBN or GTIN group whose books are all one identical file is left out (the file group shows them). Admins record which copy of a group they keep
/// (<c>duplicate_choice</c>); the other copies are listed for cleanup. Nothing is hidden or deleted here.
/// </summary>
public sealed class DuplicateRepository(Database database) : IDuplicateRepository
{
    /// <summary>
    /// Every ISBN of every book (<c>book_id</c>, <c>isbn</c>): its own (<c>book_metadata.isbn</c>) and its other ISBNs
    /// (<c>book_isbn</c>, docs/isbn-lookup.md "Several ISBNs"), each once
    /// </summary>
    private const string AllIsbns = "(SELECT book_id, isbn FROM book_metadata WHERE isbn <> '' UNION SELECT book_id, isbn FROM book_isbn)";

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
            SELECT '{DuplicateReasons.Isbn}', bi.isbn, b.id, b.library_id, CASE WHEN b.file_hash = '' THEN b.id ELSE b.file_hash END
            FROM {AllIsbns} bi JOIN book b ON b.id = bi.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE bi.isbn IN (SELECT i.isbn FROM {AllIsbns} i JOIN book x ON x.id = i.book_id
                              WHERE x.deleted_date IS NULL GROUP BY i.isbn HAVING COUNT(DISTINCT i.book_id) > 1)
              AND {visible}
            UNION ALL
            SELECT DISTINCT '{DuplicateReasons.Gtin}', bg.gtin, b.id, b.library_id, CASE WHEN b.file_hash = '' THEN b.id ELSE b.file_hash END
            FROM book_gtin bg JOIN book b ON b.id = bg.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE bg.gtin IN (SELECT g.gtin FROM book_gtin g JOIN book x ON x.id = g.book_id
                              WHERE x.deleted_date IS NULL GROUP BY g.gtin HAVING COUNT(DISTINCT g.book_id) > 1)
              AND {visible}
            """;
    }

    /// <summary>The groups among <c>m</c> (the CTE of <see cref="Members"/>): at least two different files, or two identical ones</summary>
    private const string GroupsCte = $"""
        g AS (SELECT reason, key FROM m GROUP BY reason, key
              HAVING COUNT(DISTINCT hash) > 1 OR (reason = '{DuplicateReasons.File}' AND COUNT(*) > 1))
        """;

    /// <summary>The kept book of group <c>g</c>: the admin's choice while that book is still one of the group's books, else NULL</summary>
    private const string KeptOfGroup = """
        (SELECT dc.kept_book_id FROM duplicate_choice dc WHERE dc.reason = g.reason AND dc.key = g.key
            AND EXISTS (SELECT 1 FROM m WHERE m.reason = g.reason AND m.key = g.key AND m.id = dc.kept_book_id))
        """;

    /// <summary>
    /// One page of groups, ordered by reason (identical files, then ISBNs, then other barcode numbers) and the series title of their first book. <paramref name="libraryId"/>
    /// keeps the groups with a book in that library (the group still lists its books in other visible libraries);
    /// <paramref name="reason"/> one of <see cref="DuplicateReasons"/>; <paramref name="decided"/> true keeps the groups with a kept
    /// copy, false the undecided ones. Read state is <paramref name="userId"/>'s.
    /// </summary>
    public Task<ResultPage<DuplicateGroup>> ListAsync(LibraryAccess access, string userId, PageRequest page, string? libraryId = null, string? reason = null,
        bool? decided = null, CancellationToken cancellationToken = default)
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
            var outer = decided switch
            {
                true => "WHERE x.kept IS NOT NULL",
                false => "WHERE x.kept IS NULL",
                null => "",
            };
            var groupsSql = $"""
                WITH m AS MATERIALIZED ({members}), {GroupsCte}
                SELECT x.reason, x.key, x.sort, x.kept FROM (
                    SELECT g.reason, g.key,
                        (SELECT MIN(sm.title_sort_key) FROM m JOIN book b ON b.id = m.id JOIN series_metadata sm ON sm.series_id = b.series_id
                         WHERE m.reason = g.reason AND m.key = g.key) AS sort,
                        {KeptOfGroup} AS kept
                    FROM g {where}) x {outer}
                """;
            long total;
            using (var count = session.NewCommand($"SELECT COUNT(*) FROM ({groupsSql})"))
            {
                p.ApplyTo(count);
                total = count.ScalarLong();
            }
            var limit = page.Unpaged ? "" : $" LIMIT {page.Size} OFFSET {(long)page.Page * page.Size}";
            var keys = new List<(string Reason, string Key, string? Kept)>();
            using (var command = session.NewCommand($"{groupsSql} ORDER BY CASE x.reason WHEN '{DuplicateReasons.File}' THEN 0 WHEN '{DuplicateReasons.Isbn}' THEN 1 ELSE 2 END, x.sort, x.key{limit}"))
            {
                p.ApplyTo(command);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    keys.Add((reader.GetString(0), reader.GetString(1), reader.StrOrNull(3)));
                }
            }
            var books = Books(session, access, userId, keys.Select(k => (k.Reason, k.Key)).ToList());
            var content = keys.Select(k => new DuplicateGroup(k.Reason, k.Key, books.GetValueOrDefault((k.Reason, k.Key)) ?? [], k.Kept)).ToList();
            return page.Unpaged
                ? ResultPage.Create<DuplicateGroup>(content, 0, (int)Math.Max(total, 20), total, true)
                : ResultPage.Create<DuplicateGroup>(content, page.Page, page.Size, total, true);
        }, cancellationToken);
    }

    /// <summary>
    /// Keeps <paramref name="bookId"/> of the group (<paramref name="reason"/>, <paramref name="key"/>), replacing an earlier choice.
    /// False when there is no such group the caller sees or the book is not one of its books.
    /// </summary>
    public Task<bool> ChooseAsync(LibraryAccess access, string reason, string key, string bookId, string userId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var p = new SqlParams();
            var members = Members(access, p);
            using (var check = session.NewCommand($"""
                WITH m AS MATERIALIZED ({members}), {GroupsCte}
                SELECT COUNT(*) FROM g WHERE g.reason = {p.Add(reason)} AND g.key = {p.Add(key)}
                    AND EXISTS (SELECT 1 FROM m WHERE m.reason = g.reason AND m.key = g.key AND m.id = {p.Add(bookId)})
                """))
            {
                p.ApplyTo(check);
                if (check.ScalarLong() == 0)
                {
                    return false;
                }
            }
            using var upsert = session.NewCommand("""
                INSERT INTO duplicate_choice (reason, key, kept_book_id, chosen_by, chosen_date) VALUES ($r, $k, $b, $u, $d)
                ON CONFLICT (reason, key) DO UPDATE SET kept_book_id = excluded.kept_book_id, chosen_by = excluded.chosen_by, chosen_date = excluded.chosen_date
                """);
            upsert.P("$r", reason).P("$k", key).P("$b", bookId).P("$u", userId).P("$d", Db.Ts(session.Now()));
            upsert.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    /// <summary>Forgets the kept copy of a group (it is undecided again); false when there was no choice</summary>
    public Task<bool> ClearAsync(string reason, string key, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            using var command = session.NewCommand("DELETE FROM duplicate_choice WHERE reason = $r AND key = $k");
            command.P("$r", reason).P("$k", key);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);
    }

    /// <summary>
    /// The copies to clean up: every book of a decided group (as the caller sees it) that is not the kept copy, and not the kept copy
    /// of another decided group either (a book kept in its FILE group is never listed because its ISBN group kept another file).
    /// Each book once, ordered by library and path. <paramref name="libraryId"/> keeps the copies in that library.
    /// </summary>
    public Task<List<DuplicateCleanupRow>> CleanupAsync(LibraryAccess access, string? libraryId = null, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var members = Members(access, p);
            var library = string.IsNullOrEmpty(libraryId) ? "" : $"AND b.library_id = {p.Add(libraryId)}";
            using var command = session.NewCommand($"""
                WITH m AS MATERIALIZED ({members}), {GroupsCte},
                     d AS MATERIALIZED (SELECT g.reason, g.key, {KeptOfGroup} AS kept FROM g)
                SELECT m.reason, m.key, b.id, l.name, b.url, {IgnoreSql.RelativePath("b", "l")}, b.file_size, md.media_type, kb.url,
                    (l.writable OR (l.write_path IS NOT NULL AND substr(b.url, 1, length(l.write_path) + 1) = l.write_path || '/'))
                FROM m JOIN d ON d.reason = m.reason AND d.key = m.key AND d.kept IS NOT NULL
                    JOIN book b ON b.id = m.id JOIN library l ON l.id = b.library_id JOIN media md ON md.book_id = b.id
                    JOIN book kb ON kb.id = d.kept
                WHERE m.id NOT IN (SELECT kept FROM d WHERE kept IS NOT NULL) {library}
                ORDER BY l.name COLLATE NOCASE, l.id, b.url, m.reason
                """);
            p.ApplyTo(command);
            var rows = new List<DuplicateCleanupRow>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (seen.Add(reader.GetString(2)))
                {
                    rows.Add(new DuplicateCleanupRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                        reader.GetString(5), reader.Long(6), IgnoredFileRepository.Format(reader.GetString(7), reader.GetString(4)), reader.GetString(8), reader.Bool(9)));
                }
            }
            return rows;
        }, cancellationToken);
    }

    /// <summary>The last column of an ISBN group's book that has the group's ISBN only as one of its other ISBNs</summary>
    private const string OtherIsbnMark = "OTHER_ISBN";

    /// <summary>The visible books of the given groups, with library, path, format and the caller's read state</summary>
    private static Dictionary<(string, string), List<DuplicateBook>> Books(DbSession session, LibraryAccess access, string userId, List<(string Reason, string Key)> keys)
    {
        var result = new Dictionary<(string, string), List<DuplicateBook>>();
        if (keys.Count == 0)
        {
            return result;
        }
        var p = new SqlParams();
        var hashes = p.Add(Db.JsonArray(keys.Where(k => k.Reason == DuplicateReasons.File).Select(k => k.Key).ToList()));
        var isbns = p.Add(Db.JsonArray(keys.Where(k => k.Reason == DuplicateReasons.Isbn).Select(k => k.Key).ToList()));
        var gtins = p.Add(Db.JsonArray(keys.Where(k => k.Reason == DuplicateReasons.Gtin).Select(k => k.Key).ToList()));
        var user = p.Add(userId);
        var visible = $"b.deleted_date IS NULL AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}";
        const string Columns = """
            b.id, b.series_id, b.library_id, l.name, sm.title, bm.title, bm.number, b.file_size, md.media_type, b.url, md.page_count, bm.isbn,
            bm.isbn_source, r.page, r.completed, l.name COLLATE NOCASE, sm.title_sort_key, bm.number_sort,
            (l.writable OR (l.write_path IS NOT NULL AND substr(b.url, 1, length(l.write_path) + 1) = l.write_path || '/')),
            b.converted_file IS NOT NULL
            """;
        var rel = IgnoreSql.RelativePath("b", "l");
        var from = $"""
            FROM book b JOIN book_metadata bm ON bm.book_id = b.id JOIN media md ON md.book_id = b.id JOIN library l ON l.id = b.library_id
            JOIN series_metadata sm ON sm.series_id = b.series_id LEFT JOIN read_progress r ON r.book_id = b.id AND r.user_id = {user}
            """;
        using var command = session.NewCommand($"""
            SELECT '{DuplicateReasons.File}', b.file_hash, {rel}, {Columns}, NULL {from}
            WHERE b.file_hash IN (SELECT value FROM json_each({hashes})) AND {visible}
            UNION ALL
            SELECT '{DuplicateReasons.Isbn}', bi.isbn, {rel}, {Columns}, CASE WHEN bi.isbn = bm.isbn THEN NULL ELSE '{OtherIsbnMark}' END {from}
            JOIN {AllIsbns} bi ON bi.book_id = b.id
            WHERE bi.isbn IN (SELECT value FROM json_each({isbns})) AND {visible}
            UNION ALL
            SELECT '{DuplicateReasons.Gtin}', bg.gtin, {rel}, {Columns}, bg.source {from}
            JOIN (SELECT gtin, book_id, MAX(source) AS source FROM book_gtin WHERE gtin IN (SELECT value FROM json_each({gtins})) GROUP BY gtin, book_id) bg
                ON bg.book_id = b.id
            WHERE {visible}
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
            list.Add(new DuplicateBook(
                reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetString(8),
                reader.GetString(9), reader.GetString(2), reader.Long(10), IgnoredFileRepository.Format(reader.GetString(11), reader.GetString(12)),
                reader.Int(13), isbn, isbn.Length == 0 ? null : reader.StrOrNull(15) is { Length: > 0 } source ? source : null,
                reader.IntOrNull(16), reader.Bool(17), reader.Bool(21), reader.Bool(22),
                reader.GetString(0) == DuplicateReasons.Gtin ? reader.StrOrNull(23) : null, reader.StrOrNull(23) == OtherIsbnMark));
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
                WITH m AS MATERIALIZED ({members}), {GroupsCte}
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

    public Task<LibraryTally> CountUndecidedAsync(LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var members = Members(access, p);
            using var command = session.NewCommand($"""
                WITH m AS MATERIALIZED ({members}), {GroupsCte},
                u AS MATERIALIZED (SELECT g.reason, g.key FROM g WHERE {KeptOfGroup} IS NULL)
                SELECT NULL, COUNT(*) FROM u
                UNION ALL
                SELECT x.library_id, COUNT(*) FROM (SELECT DISTINCT m.library_id, m.reason, m.key FROM m JOIN u ON u.reason = m.reason AND u.key = m.key) x GROUP BY x.library_id
                """);
            p.ApplyTo(command);
            return Db.Tally(command);
        }, cancellationToken);
    }

    public Task<List<DuplicateMatch>> MatchesAsync(LibraryAccess access, string? fileHash, string? isbn, string? gtin, int limit,
        CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var visible = $"b.deleted_date IS NULL AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}";
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(fileHash))
            {
                var h = p.Add(fileHash);
                parts.Add($"""
                    SELECT '{DuplicateReasons.File}' AS reason, b.id AS id FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id
                    WHERE b.file_hash = {h} AND {visible}
                    UNION ALL
                    SELECT '{DuplicateReasons.File}', b.id FROM book_received_hash rh JOIN book b ON b.id = rh.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
                    WHERE rh.file_hash = {h} AND b.file_hash <> {h} AND {visible}
                    UNION ALL
                    SELECT '{DuplicateReasons.File}', b.id FROM book_file_write fw JOIN book b ON b.id = fw.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
                    WHERE fw.written_hash = {h} AND b.file_hash <> {h} AND {visible}
                    """);
            }
            if (!string.IsNullOrEmpty(isbn))
            {
                parts.Add($"""
                    SELECT DISTINCT '{DuplicateReasons.Isbn}' AS reason, b.id AS id FROM {AllIsbns} bi JOIN book b ON b.id = bi.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
                    WHERE bi.isbn = {p.Add(isbn)} AND {visible}
                    """);
            }
            if (!string.IsNullOrEmpty(gtin))
            {
                parts.Add($"""
                    SELECT DISTINCT '{DuplicateReasons.Gtin}' AS reason, b.id AS id FROM book_gtin bg JOIN book b ON b.id = bg.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
                    WHERE bg.gtin = {p.Add(gtin)} AND {visible}
                    """);
            }
            var matches = new List<DuplicateMatch>();
            if (parts.Count == 0)
            {
                return matches;
            }
            using var command = session.NewCommand($"SELECT reason, id FROM ({string.Join(" UNION ALL ", parts)}) LIMIT {p.Add(Math.Max(1, limit))}");
            p.ApplyTo(command);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                matches.Add(new DuplicateMatch(reader.GetString(0), reader.GetString(1)));
            }
            return matches;
        }, cancellationToken);
    }
}
