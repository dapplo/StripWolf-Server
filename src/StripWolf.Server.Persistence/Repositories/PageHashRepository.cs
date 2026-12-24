using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Repeated pages (docs/architecture.md, "Repeated pages"): the CRC-32 and size that archives declare per page find the candidates
/// without reading a page; only those pages are hashed (XXH3-128 in <c>media_page.file_hash</c>, as
/// Komga's page hashes), and an admin's decision per hash (<c>page_hash</c>) makes readers skip the page in every book of a library
/// with <c>hash_pages</c>. Nothing here changes a file.
/// </summary>
public sealed class PageHashRepository(Database database) : IPageHashRepository
{
    public Task<int> CountBooksWithoutCrcsAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT COUNT(*) FROM book b JOIN media md ON md.book_id = b.id
                WHERE b.library_id = $l AND b.deleted_date IS NULL AND md.status = 'READY' AND md.page_crcs = 0
                """);
            command.P("$l", libraryId);
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }, cancellationToken);
    }

    public Task<List<string>> ListBooksWithoutCrcsAsync(string libraryId, int limit, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT b.id FROM book b JOIN media md ON md.book_id = b.id
                WHERE b.library_id = $l AND b.deleted_date IS NULL AND md.status = 'READY' AND md.page_crcs = 0
                ORDER BY b.id LIMIT $n
                """);
            command.P("$l", libraryId).P("$n", limit);
            var list = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(reader.GetString(0));
            }
            return list;
        }, cancellationToken);
    }

    public Task SaveCrcsAsync(string bookId, IReadOnlyDictionary<string, uint> crcByEntryName, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var update = session.Command($"UPDATE media_page SET crc32 = $c WHERE book_key = {PageSql.BookKey("$b")} AND file_name = $f AND crc32 IS NULL");
            foreach (var (name, crc) in crcByEntryName)
            {
                update.Parameters.Clear();
                update.P("$c", (long)crc).P("$b", bookId).P("$f", name);
                update.ExecuteNonQuery();
            }
            // the names the checksums made unnecessary (PageSql.IdentifiedPages)
            var names = session.Command($"""
                UPDATE media_page SET file_name = NULL
                WHERE book_key = {PageSql.BookKey("$b")} AND crc32 IS NOT NULL AND file_size IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM media_page o WHERE o.book_key = media_page.book_key AND o.number <> media_page.number
                        AND o.crc32 = media_page.crc32 AND o.file_size = media_page.file_size)
                """);
            names.P("$b", bookId);
            names.ExecuteNonQuery();
            var media = session.Command("UPDATE media SET page_crcs = 1 WHERE book_id = $b");
            media.P("$b", bookId);
            media.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    public Task<List<PageToHash>> ListPagesToHashAsync(string libraryId, int minBooks, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            // no index over the checksums of every page: only this task needs one, and it would be a third of the page table. The pages are
            // read twice from start to end instead: first for the pairs seen often enough at all, then for the books they are in.
            var minimum = Math.Max(2, minBooks);
            var repeated = RepeatedChecksums(session, minimum, cancellationToken);
            var list = new List<PageToHash>();
            if (repeated.Count == 0)
            {
                return list;
            }
            var books = new Dictionary<long, (string Id, string FileKey, bool Listed)>();
            var counted = session.Command($"""
                SELECT b.book_key, b.id, {PageHashSql.FileKey}, b.library_id = $l FROM book b JOIN library l ON l.id = b.library_id
                WHERE {PageHashSql.Counted}
                """);
            counted.P("$l", libraryId);
            using (var reader = counted.ExecuteReader())
            {
                while (reader.Read())
                {
                    books[reader.GetInt64(0)] = (reader.GetString(1), reader.GetString(2), reader.Bool(3));
                }
            }
            var files = repeated.ToDictionary(key => key, _ => new HashSet<string>(StringComparer.Ordinal));
            var found = new List<(long Checksum, PageToHash Page)>();
            var pages = session.Command($"""
                SELECT book_key, number, {Checksum}, file_hash <> '' FROM media_page
                WHERE crc32 IS NOT NULL AND file_size IS NOT NULL AND {Checksum} IN (SELECT value FROM json_each($checksums))
                """);
            pages.P("$checksums", "[" + string.Join(',', repeated) + "]");
            // a damaged page cannot be hashed: it is not tried again in every run, only once a new analysis found it repaired
            var damaged = new HashSet<(string BookId, int Number)>();
            using (var reader = session.Command("SELECT book_id, number FROM damaged_page").ExecuteReader())
            {
                while (reader.Read())
                {
                    damaged.Add((reader.GetString(0), reader.GetInt32(1)));
                }
            }
            using (var reader = pages.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (books.TryGetValue(reader.GetInt64(0), out var book))
                    {
                        var checksum = reader.GetInt64(2);
                        files[checksum].Add(book.FileKey);
                        if (book.Listed && !reader.Bool(3) && !damaged.Contains((book.Id, reader.GetInt32(1))))
                        {
                            found.Add((checksum, new PageToHash(book.Id, reader.GetInt32(1))));
                        }
                    }
                }
            }
            list.AddRange(found.Where(page => files[page.Checksum].Count >= minimum).Select(page => page.Page)
                .OrderBy(page => page.BookId, StringComparer.Ordinal).ThenBy(page => page.Number));
            return list;
        }, cancellationToken);
    }

    /// <summary>A page's CRC-32 and size as one number in SQL (a page is far smaller than 4 GiB, so the size fits)</summary>
    private const string Checksum = "((crc32 << 32) | file_size)";

    /// <summary>The checksums at least <paramref name="minimum"/> pages of the server have (8 bytes of memory per page while it runs)</summary>
    private static HashSet<long> RepeatedChecksums(DbSession session, int minimum, CancellationToken cancellationToken)
    {
        var all = new List<long>((int)session.Command("SELECT COALESCE(SUM(page_count), 0) FROM media").ScalarLong());
        using (var command = session.NewCommand($"SELECT {Checksum} FROM media_page WHERE crc32 IS NOT NULL AND file_size IS NOT NULL"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                all.Add(reader.GetInt64(0));
            }
        }
        all.Sort();
        var repeated = new HashSet<long>();
        for (var i = minimum - 1; i < all.Count; i++)
        {
            if (all[i] == all[i - minimum + 1])
            {
                repeated.Add(all[i]);
            }
        }
        return repeated;
    }

    public Task SavePageHashAsync(string bookId, int number, string hash, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command($"UPDATE media_page SET file_hash = $h WHERE book_key = {PageSql.BookKey("$b")} AND number = $n");
            command.P("$h", hash).P("$b", bookId).P("$n", number);
            command.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    public Task<ResultPage<PageHashKnown>> ListKnownAsync(IReadOnlyCollection<string>? actions, PageRequest page, string? libraryId = null, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var filters = new List<string>();
            if (actions is { Count: > 0 })
            {
                filters.Add($"ph.action IN (SELECT value FROM json_each({p.Add(Db.JsonArray(actions))}))");
            }
            if (!string.IsNullOrEmpty(libraryId))
            {
                filters.Add($"EXISTS (SELECT 1 FROM {PageHashSql.CountedPages} WHERE mp.file_hash = ph.hash AND {PageHashSql.Counted} AND b.library_id = {p.Add(libraryId)})");
            }
            var where = filters.Count > 0 ? "WHERE " + string.Join(" AND ", filters) : "";
            var select = $"""
                SELECT ph.hash, ph.size, ph.action, ph.delete_count, ph.created_date, ph.last_modified_date,
                    (SELECT COUNT(*) FROM {PageHashSql.CountedPages} WHERE mp.file_hash = ph.hash AND {PageHashSql.Counted}) AS match_count
                FROM page_hash ph {where}
                """;
            long total;
            using (var count = session.NewCommand($"SELECT COUNT(*) FROM page_hash ph {where}"))
            {
                p.ApplyTo(count);
                total = count.ScalarLong();
            }
            var orderBy = OrderBy(page.Sort, property => property switch
            {
                "hash" => "x.hash",
                "matchCount" => "x.match_count",
                "deleteCount" => "x.delete_count",
                "deleteSize" => "x.size * x.delete_count",
                "fileSize" or "size" => "x.size",
                "created" or "createdDate" => "x.created_date",
                "lastModified" or "lastModifiedDate" => "x.last_modified_date",
                _ => null,
            }, "x.match_count DESC", "x.hash");
            var list = new List<PageHashKnown>();
            using (var command = session.NewCommand($"SELECT * FROM ({select}) x ORDER BY {orderBy}{Limit(page)}"))
            {
                p.ApplyTo(command);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(new PageHashKnown(reader.GetString(0), reader.LongOrNull(1), reader.GetString(2), reader.Int(3), reader.Int(6), reader.Time(4), reader.Time(5)));
                }
            }
            var content = list.ConvertAll(known => Sample(session, known.Hash) is { } sample
                ? known with { BookId = sample.BookId, PageNumber = sample.Number, MediaType = sample.MediaType, Width = sample.Width, Height = sample.Height }
                : known);
            return Page(content, page, total);
        }, cancellationToken);
    }

    public Task<ResultPage<PageHashUnknown>> ListUnknownAsync(int minBooks, PageRequest page, string? libraryId = null, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var min = p.Add(Math.Max(2, minBooks));
            var inLibrary = string.IsNullOrEmpty(libraryId) ? "" : $" AND SUM(b.library_id = {p.Add(libraryId)}) > 0";
            // one row per hash; the bare columns come from the row of MIN(b.url) (SQLite's rule for a single min()), the first book by path
            var groups = $"""
                SELECT mp.file_hash AS hash, mp.file_size AS size, COUNT(*) AS match_count, COUNT(DISTINCT mp.book_key) AS book_count,
                    COUNT(DISTINCT b.series_id) AS series_count, MIN(b.url) AS url, b.id, mp.number, mp.media_type, mp.width, mp.height
                FROM {PageHashSql.CountedPages}
                WHERE {UndecidedPages}
                GROUP BY mp.file_hash HAVING COUNT(DISTINCT {PageHashSql.FileKey}) >= {min}{inLibrary}
                """;
            long total;
            using (var count = session.NewCommand($"SELECT COUNT(*) FROM ({groups})"))
            {
                p.ApplyTo(count);
                total = count.ScalarLong();
            }
            var orderBy = OrderBy(page.Sort, property => property switch
            {
                "hash" => "x.hash",
                "size" or "fileSize" => "x.size",
                "matchCount" => "x.match_count",
                "totalSize" => "x.size * x.match_count",
                _ => null,
            }, "x.match_count DESC", "x.hash");
            var list = new List<PageHashUnknown>();
            using var command = session.NewCommand($"SELECT * FROM ({groups}) x ORDER BY {orderBy}{Limit(page)}");
            p.ApplyTo(command);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PageHashUnknown(reader.GetString(0), reader.LongOrNull(1), reader.Int(2), reader.Int(3), reader.Int(4), reader.GetString(6),
                    reader.GetInt32(7), reader.PageMediaType(8), reader.IntOrNull(9), reader.IntOrNull(10)));
            }
            return Page(list, page, total);
        }, cancellationToken);
    }

    /// <summary>The pages (<see cref="PageHashSql.CountedPages"/>) whose image has a hash and no decision</summary>
    private const string UndecidedPages =
        $"mp.file_hash <> '' AND {PageHashSql.Counted} AND NOT EXISTS (SELECT 1 FROM page_hash ph WHERE ph.hash = mp.file_hash)";

    public Task<LibraryTally> CountUnknownAsync(int minBooks, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            // <> '' again for the pages of each hash: the index only holds pages with one, and SQLite uses it only when the query says so
            using var command = session.NewCommand($"""
                WITH u AS MATERIALIZED (SELECT mp.file_hash AS hash FROM {PageHashSql.CountedPages} WHERE {UndecidedPages}
                    GROUP BY mp.file_hash HAVING COUNT(DISTINCT {PageHashSql.FileKey}) >= {p.Add(Math.Max(2, minBooks))})
                SELECT NULL, COUNT(*) FROM u
                UNION ALL
                SELECT x.library_id, COUNT(*) FROM (SELECT DISTINCT b.library_id, mp.file_hash FROM u CROSS JOIN {PageHashSql.CountedPages}
                    WHERE mp.file_hash = u.hash AND mp.file_hash <> '' AND {PageHashSql.Counted}) x GROUP BY x.library_id
                """);
            p.ApplyTo(command);
            return Db.Tally(command);
        }, cancellationToken);
    }

    public Task<ResultPage<PageHashMatch>> ListMatchesAsync(string hash, PageRequest page, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var from = $"""
                FROM {PageHashSql.CountedPages} JOIN series_metadata sm ON sm.series_id = b.series_id JOIN book_metadata bm ON bm.book_id = b.id
                WHERE mp.file_hash = $h AND {PageHashSql.Counted}
                """;
            long total;
            using (var count = session.NewCommand($"SELECT COUNT(*) {from}"))
            {
                count.P("$h", hash);
                total = count.ScalarLong();
            }
            var orderBy = OrderBy(page.Sort, property => property switch
            {
                "url" => "b.url",
                "fileSize" or "size" => "mp.file_size",
                "pageNumber" or "number" => "mp.number",
                _ => null,
            }, "b.url", "mp.number");
            var skipped = $"EXISTS (SELECT 1 FROM page_hash ph WHERE ph.hash = mp.file_hash AND ph.action IN {PageHashSql.SkipActions})";
            using var command = session.NewCommand($"""
                SELECT b.id, b.url, mp.number, COALESCE(mp.file_name, ''), mp.file_size, mp.media_type, b.series_id, sm.title, bm.title, b.library_id, {skipped}
                {from} ORDER BY {orderBy}, b.id{Limit(page)}
                """);
            command.P("$h", hash);
            var list = new List<PageHashMatch>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PageHashMatch(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.Long(4), reader.PageMediaType(5),
                    reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetString(9), reader.Bool(10)));
            }
            return Page(list, page, total);
        }, cancellationToken);
    }

    public Task<PageHashKnown?> GetKnownAsync(string hash, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT ph.hash, ph.size, ph.action, ph.delete_count, ph.created_date, ph.last_modified_date,
                    (SELECT COUNT(*) FROM {PageHashSql.CountedPages} WHERE mp.file_hash = ph.hash AND {PageHashSql.Counted})
                FROM page_hash ph WHERE ph.hash = $h
                """);
            command.P("$h", hash);
            PageHashKnown? known = null;
            using (var reader = command.ExecuteReader())
            {
                if (reader.Read())
                {
                    known = new PageHashKnown(reader.GetString(0), reader.LongOrNull(1), reader.GetString(2), reader.Int(3), reader.Int(6), reader.Time(4), reader.Time(5));
                }
            }
            return known is not null && Sample(session, hash) is { } sample
                ? known with { BookId = sample.BookId, PageNumber = sample.Number, MediaType = sample.MediaType, Width = sample.Width, Height = sample.Height }
                : known;
        }, cancellationToken);
    }

    public Task<PageToHash?> FindPageAsync(string hash, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Sample(session, hash) is { } sample ? new PageToHash(sample.BookId, sample.Number) : null, cancellationToken);
    }

    public Task SetKnownAsync(string hash, long? size, string action, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            var command = session.Command("""
                INSERT INTO page_hash (hash, size, action, delete_count, created_date, last_modified_date)
                VALUES ($h, COALESCE($s, (SELECT MAX(file_size) FROM media_page WHERE file_hash = $h)), $a, 0, $now, $now)
                ON CONFLICT (hash) DO UPDATE SET action = excluded.action, size = COALESCE(excluded.size, page_hash.size),
                    last_modified_date = excluded.last_modified_date
                """);
            command.P("$h", hash).P("$s", size is >= 0 ? size : null).P("$a", action).P("$now", now);
            command.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    public Task<bool> DeleteKnownAsync(string hash, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM page_hash WHERE hash = $h");
            command.P("$h", hash);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);
    }

    /// <summary>The first page with the image in a counted library, by book path</summary>
    private static (string BookId, int Number, string MediaType, int? Width, int? Height)? Sample(DbSession session, string hash)
    {
        var command = session.Command($"""
            SELECT b.id, mp.number, mp.media_type, mp.width, mp.height FROM {PageHashSql.CountedPages}
            WHERE mp.file_hash = $h AND {PageHashSql.Counted} ORDER BY b.url, mp.number LIMIT 1
            """);
        command.P("$h", hash);
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), reader.GetInt32(1), reader.PageMediaType(2), reader.IntOrNull(3), reader.IntOrNull(4)) : null;
    }

    /// <summary>The ORDER BY list from whitelisted sort properties (unknown ones are ignored, as Komga), else the defaults</summary>
    private static string OrderBy(IReadOnlyList<SortOrder> sort, Func<string, string?> column, params string[] defaults)
    {
        var parts = new List<string>();
        foreach (var order in sort)
        {
            if (column(order.Property) is { } expression)
            {
                parts.Add(expression + (order.Descending ? " DESC" : " ASC"));
            }
        }
        if (parts.Count == 0)
        {
            parts.AddRange(defaults);
        }
        else
        {
            parts.Add(defaults[^1]);
        }
        return string.Join(", ", parts);
    }

    private static string Limit(PageRequest page) => page.Unpaged ? "" : $" LIMIT {page.Size} OFFSET {(long)page.Page * page.Size}";

    private static ResultPage<T> Page<T>(IReadOnlyList<T> content, PageRequest page, long total) => page.Unpaged
        ? ResultPage.Create(content, 0, (int)Math.Max(total, 20), total, true)
        : ResultPage.Create(content, page.Page, page.Size, total, true);
}
