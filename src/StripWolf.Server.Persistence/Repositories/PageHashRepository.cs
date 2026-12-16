using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Repeated pages (docs/architecture.md, "Repeated pages"): the CRC-32 and size that archives declare per page find the candidates
/// without reading a page (<c>ix_media_page_crc</c>); only those pages are hashed (XXH3-128 in <c>media_page.file_hash</c>, as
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
            var update = session.Command("UPDATE media_page SET crc32 = $c WHERE book_id = $b AND file_name = $f AND crc32 IS NULL");
            foreach (var (name, crc) in crcByEntryName)
            {
                update.Parameters.Clear();
                update.P("$c", (long)crc).P("$b", bookId).P("$f", name);
                update.ExecuteNonQuery();
            }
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
            // r: CRC and size pairs seen often enough at all (the covering index alone); c: those in enough different files of the
            // counted libraries
            var command = session.Command($"""
                WITH r AS MATERIALIZED (
                    SELECT crc32, file_size FROM media_page WHERE crc32 IS NOT NULL GROUP BY crc32, file_size HAVING COUNT(*) >= $min),
                c AS MATERIALIZED (
                    SELECT mp.crc32, mp.file_size FROM {PageHashSql.CountedPages} JOIN r ON r.crc32 = mp.crc32 AND r.file_size = mp.file_size
                    WHERE {PageHashSql.Counted}
                    GROUP BY mp.crc32, mp.file_size HAVING COUNT(DISTINCT {PageHashSql.FileKey}) >= $min)
                SELECT mp.book_id, mp.number FROM c JOIN media_page mp ON mp.crc32 = c.crc32 AND mp.file_size = c.file_size
                    JOIN book b ON b.id = mp.book_id
                WHERE b.library_id = $l AND b.deleted_date IS NULL AND mp.file_hash = ''
                ORDER BY mp.book_id, mp.number
                """);
            command.P("$min", Math.Max(2, minBooks)).P("$l", libraryId);
            var list = new List<PageToHash>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PageToHash(reader.GetString(0), reader.GetInt32(1)));
            }
            return list;
        }, cancellationToken);
    }

    public Task SavePageHashAsync(string bookId, int number, string hash, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("UPDATE media_page SET file_hash = $h WHERE book_id = $b AND number = $n");
            command.P("$h", hash).P("$b", bookId).P("$n", number);
            command.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    public Task<ResultPage<PageHashKnown>> ListKnownAsync(IReadOnlyCollection<string>? actions, PageRequest page, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var where = actions is { Count: > 0 } ? $"WHERE ph.action IN (SELECT value FROM json_each({p.Add(Db.JsonArray(actions))}))" : "";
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

    public Task<ResultPage<PageHashUnknown>> ListUnknownAsync(int minBooks, PageRequest page, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            // one row per hash; the bare columns come from the row of MIN(b.url) (SQLite's rule for a single min()), the first book by path
            var groups = $"""
                SELECT mp.file_hash AS hash, mp.file_size AS size, COUNT(*) AS match_count, COUNT(DISTINCT mp.book_id) AS book_count,
                    COUNT(DISTINCT b.series_id) AS series_count, MIN(b.url) AS url, mp.book_id, mp.number, mp.media_type, mp.width, mp.height
                FROM {PageHashSql.CountedPages}
                WHERE mp.file_hash <> '' AND {PageHashSql.Counted} AND NOT EXISTS (SELECT 1 FROM page_hash ph WHERE ph.hash = mp.file_hash)
                GROUP BY mp.file_hash HAVING COUNT(DISTINCT {PageHashSql.FileKey}) >= $min
                """;
            long total;
            using (var count = session.NewCommand($"SELECT COUNT(*) FROM ({groups})"))
            {
                count.P("$min", Math.Max(2, minBooks));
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
            command.P("$min", Math.Max(2, minBooks));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PageHashUnknown(reader.GetString(0), reader.LongOrNull(1), reader.Int(2), reader.Int(3), reader.Int(4), reader.GetString(6),
                    reader.GetInt32(7), reader.GetString(8), reader.IntOrNull(9), reader.IntOrNull(10)));
            }
            return Page(list, page, total);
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
                "fileName" => "mp.file_name",
                "fileSize" or "size" => "mp.file_size",
                "pageNumber" or "number" => "mp.number",
                _ => null,
            }, "b.url", "mp.number");
            var skipped = $"EXISTS (SELECT 1 FROM page_hash ph WHERE ph.hash = mp.file_hash AND ph.action IN {PageHashSql.SkipActions})";
            using var command = session.NewCommand($"""
                SELECT mp.book_id, b.url, mp.number, mp.file_name, mp.file_size, mp.media_type, b.series_id, sm.title, bm.title, b.library_id, {skipped}
                {from} ORDER BY {orderBy}, mp.book_id{Limit(page)}
                """);
            command.P("$h", hash);
            var list = new List<PageHashMatch>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PageHashMatch(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.Long(4), reader.GetString(5),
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
            SELECT mp.book_id, mp.number, mp.media_type, mp.width, mp.height FROM {PageHashSql.CountedPages}
            WHERE mp.file_hash = $h AND {PageHashSql.Counted} ORDER BY b.url, mp.number LIMIT 1
            """);
        command.P("$h", hash);
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.IntOrNull(3), reader.IntOrNull(4)) : null;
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
