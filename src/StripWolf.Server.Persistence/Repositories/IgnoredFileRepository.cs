using System.Text.Json;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The ignored files list (admins): files that are not part of the catalogue (<c>book.ignored_reason</c>, see <see cref="IgnoreSql"/>),
/// unclassified PDFs/EPUBs that need a look, and files an admin included by hand; plus the per-file overrides
/// (<c>file_override</c>, keyed by library and relative path so they survive rescans and recreated book rows).
/// </summary>
public sealed class IgnoredFileRepository(Database database) : IIgnoredFileRepository
{
    private static readonly string Reason = $"""
        CASE WHEN b.ignored_reason IS NOT NULL THEN b.ignored_reason
             WHEN fo.action = 'INCLUDE' THEN '{IgnoredReasons.Included}'
             WHEN md.status IN ('ERROR', 'UNSUPPORTED') AND md.comment LIKE 'ERR_1002%' THEN '{IgnoredReasons.Encrypted}'
             WHEN md.status = 'ERROR' THEN '{IgnoredReasons.Unreadable}'
             WHEN md.status = 'UNSUPPORTED' THEN '{IgnoredReasons.Unsupported}'
             WHEN md.content_kind = 'UNKNOWN' THEN '{IgnoredReasons.NeedsALook}'
             ELSE '{IgnoredReasons.DamagedPages}' END
        """;

    private static readonly string Rows = $"""
        SELECT b.id, b.library_id, l.name AS library_name, {IgnoreSql.RelativePath("b", "l")} AS path, b.name, b.file_size, md.media_type, b.url,
            md.status, {Reason} AS reason, md.comment, md.content_kind, fo.action, b.created_date,
            CASE WHEN l.last_scan_date > b.created_date THEN l.last_scan_date ELSE b.created_date END AS last_seen, md.comment_detail,
            md.last_modified_date AS last_read, md.page_count,
            (SELECT t.id FROM thumbnail t WHERE t.owner_kind = 'book' AND t.owner_id = b.id AND t.selected = 1 LIMIT 1) AS thumbnail_id, md.content_samples,
            (SELECT group_concat('page ' || dp.number || ' (' || dp.reason || ')', '; ' ORDER BY dp.number) FROM damaged_page dp WHERE dp.book_id = b.id) AS damaged
        FROM book b JOIN media md ON md.book_id = b.id JOIN library l ON l.id = b.library_id
        JOIN series_metadata sm ON sm.series_id = b.series_id
        LEFT JOIN file_override fo ON fo.library_id = b.library_id AND fo.path = {IgnoreSql.RelativePath("b", "l")}
        WHERE b.deleted_date IS NULL
          AND (b.ignored_reason IS NOT NULL OR fo.action = 'INCLUDE'
               OR (fo.action IS NULL AND (md.content_kind = 'UNKNOWN'
                   OR (md.status IN ('ERROR', 'UNSUPPORTED') AND md.content_kind IS NOT 'TEXT')
                   OR (md.status = 'READY' AND (md.comment LIKE 'ERR_1007%' OR md.comment_detail IS NOT NULL
                       OR EXISTS (SELECT 1 FROM damaged_page dp WHERE dp.book_id = b.id))))))
        """;

    /// <summary>
    /// One page of the list, ordered by library name and path. <paramref name="reason"/> filters by one of
    /// <see cref="IgnoredReasons"/>, <paramref name="search"/> by a part of the file name or path (case-insensitive).
    /// Only files of libraries (and series) <paramref name="access"/> can see are listed.
    /// </summary>
    public Task<ResultPage<IgnoredFile>> ListAsync(LibraryAccess access, PageRequest page, string? libraryId = null, string? reason = null, string? search = null,
        CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var where = new List<string> { AccessSql.Books(access.WithIgnored(), p) };
            var outer = new List<string>();
            if (!string.IsNullOrEmpty(libraryId))
            {
                where.Add($"b.library_id = {p.Add(libraryId)}");
            }
            if (!string.IsNullOrEmpty(reason))
            {
                outer.Add($"reason = {p.Add(reason)}");
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                outer.Add($"instr(lower(path), lower({p.Add(search.Trim())})) > 0");
            }
            var sql = $"SELECT * FROM ({Rows} AND {string.Join(" AND ", where)}) x" + (outer.Count > 0 ? " WHERE " + string.Join(" AND ", outer) : "");
            long total;
            using (var count = session.NewCommand($"SELECT COUNT(*) FROM ({sql})"))
            {
                p.ApplyTo(count);
                total = count.ScalarLong();
            }
            var limit = page.Unpaged ? "" : $" LIMIT {page.Size} OFFSET {(long)page.Page * page.Size}";
            using var command = session.NewCommand($"{sql} ORDER BY library_name COLLATE NOCASE, library_id, path{limit}");
            p.ApplyTo(command);
            var content = new List<IgnoredFile>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    content.Add(new IgnoredFile(
                        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetInt64(5),
                        Format(reader.GetString(6), reader.GetString(7)), reader.GetString(8), reader.GetString(9),
                        reader.GetString(9) == IgnoredReasons.TextBook ? null : Detail(reader.Str(10), reader.StrOrNull(15), reader.StrOrNull(20)), reader.StrOrNull(11), reader.StrOrNull(12), reader.Time(13), reader.Time(14),
                        !IgnoredReasons.OutOfCatalogue(reader.GetString(9)), reader.Time(16), null, reader.GetInt32(17), reader.StrOrNull(18), Samples(reader.StrOrNull(19))));
                }
            }
            return page.Unpaged
                ? ResultPage.Create<IgnoredFile>(content, 0, (int)Math.Max(total, 20), total, true)
                : ResultPage.Create<IgnoredFile>(content, page.Page, page.Size, total, true);
        }, cancellationToken);
    }

    /// <summary>What the analysis found wrong, and the damaged pages found when they were read completely</summary>
    private static string? Detail(string comment, string? commentDetail, string? damaged)
    {
        var found = IgnoredReasons.Describe(comment, commentDetail);
        if (damaged is null)
        {
            return found;
        }
        var pages = "Damaged pages: " + damaged;
        return found is null ? pages : $"{found}. {pages}";
    }

    /// <summary>The sampled pages of a PDF stored by the analysis; null when there are none or they cannot be read</summary>
    private static IReadOnlyList<ContentSample>? Samples(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize(json, DataJsonContext.Default.IReadOnlyListContentSample);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Counts per reason of the files <paramref name="access"/> can see</summary>
    public Task<IgnoredSummary> SummaryAsync(LibraryAccess access, string? libraryId = null, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var inLibrary = string.IsNullOrEmpty(libraryId) ? "" : $" WHERE library_id = {p.Add(libraryId)}";
            using var command = session.NewCommand($"SELECT reason, COUNT(*) FROM ({Rows} AND {AccessSql.Books(access.WithIgnored(), p)}){inLibrary} GROUP BY reason");
            p.ApplyTo(command);
            var counts = IgnoredReasons.All.ToDictionary(reason => reason, _ => 0, StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                counts[reader.GetString(0)] = reader.GetInt32(1);
            }
            return Summary(counts);
        }, cancellationToken);
    }

    /// <summary>Counts per library (only libraries with entries) of the files <paramref name="access"/> can see, as <see cref="SummaryAsync"/></summary>
    public Task<Dictionary<string, IgnoredSummary>> SummaryByLibraryAsync(LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            using var command = session.NewCommand($"SELECT library_id, reason, COUNT(*) FROM ({Rows} AND {AccessSql.Books(access.WithIgnored(), p)}) GROUP BY library_id, reason");
            p.ApplyTo(command);
            var byLibrary = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!byLibrary.TryGetValue(reader.GetString(0), out var counts))
                {
                    byLibrary[reader.GetString(0)] = counts = IgnoredReasons.All.ToDictionary(reason => reason, _ => 0, StringComparer.Ordinal);
                }
                counts[reader.GetString(1)] = reader.GetInt32(2);
            }
            return byLibrary.ToDictionary(pair => pair.Key, pair => Summary(pair.Value), StringComparer.Ordinal);
        }, cancellationToken);
    }

    private static IgnoredSummary Summary(Dictionary<string, int> counts)
    {
        var ignored = counts.Where(pair => IgnoredReasons.OutOfCatalogue(pair.Key)).Sum(pair => pair.Value);
        var failed = counts[IgnoredReasons.Unreadable] + counts[IgnoredReasons.DamagedPages] + counts[IgnoredReasons.Encrypted] + counts[IgnoredReasons.Unsupported];
        return new IgnoredSummary(ignored, counts[IgnoredReasons.NeedsALook], failed, counts);
    }

    /// <summary>
    /// Sets (or with null removes) the admin's decision for the file of a book that <paramref name="access"/> can see, ignored or not,
    /// and applies it at once (the book joins or leaves the catalogue). False when there is no such book.
    /// </summary>
    public Task<bool> SetOverrideAsync(string bookId, FileOverride? action, string? userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var p = new SqlParams();
            using var find = session.NewCommand($"""
                SELECT b.library_id, {IgnoreSql.RelativePath("b", "l")} FROM book b JOIN library l ON l.id = b.library_id
                JOIN series_metadata sm ON sm.series_id = b.series_id
                WHERE b.id = {p.Add(bookId)} AND b.deleted_date IS NULL AND {AccessSql.Books(access.WithIgnored(), p)}
                """);
            p.ApplyTo(find);
            string libraryId, path;
            using (var reader = find.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return false;
                }
                (libraryId, path) = (reader.GetString(0), reader.GetString(1));
            }
            if (action is { } value)
            {
                var upsert = session.Command("""
                    INSERT INTO file_override (library_id, path, action, created_by, created_date) VALUES ($l, $p, $a, $u, $now)
                    ON CONFLICT (library_id, path) DO UPDATE SET action = excluded.action, created_by = excluded.created_by, created_date = excluded.created_date
                    """);
                upsert.P("$l", libraryId).P("$p", path).P("$a", value == FileOverride.Include ? "INCLUDE" : "IGNORE").P("$u", userId).P("$now", session.Now());
                upsert.ExecuteNonQuery();
            }
            else
            {
                var delete = session.Command("DELETE FROM file_override WHERE library_id = $l AND path = $p");
                delete.P("$l", libraryId).P("$p", path);
                delete.ExecuteNonQuery();
            }
            IgnoreSql.Refresh(session, $"b.library_id = $l AND {IgnoreSql.RelativePath("b", "l")} = $p", command => command.P("$l", libraryId).P("$p", path));
            return true;
        }, cancellationToken);
    }

    /// <summary>The display format of a file: from the detected media type, else the extension</summary>
    public static string Format(string mediaType, string url) => mediaType switch
    {
        "application/pdf" => "PDF",
        "application/epub+zip" => "EPUB",
        "application/zip" or "application/x-zip-compressed" => "CBZ",
        "application/x-rar-compressed" or "application/x-rar-compressed; version=4" or "application/vnd.rar" => "CBR",
        "application/x-7z-compressed" => "CB7",
        "application/x-tar" => "CBT",
        "application/x-acbf+xml" => "ACBF",
        _ => Path.GetExtension(url).TrimStart('.').ToUpperInvariant() is { Length: > 0 and <= 8 } extension ? extension : "?",
    };
}
