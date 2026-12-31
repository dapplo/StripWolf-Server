using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>Replaces the child lists of series and book metadata, and recomputes series aggregates</summary>
internal static class MetadataWrites
{
    public enum SeriesSet
    {
        Genres,
        Tags,
        SharingLabels,
    }

    public static void ReplaceSeriesSet(DbSession session, string seriesId, SeriesSet set, IEnumerable<string> values)
    {
        var (table, column) = set switch
        {
            SeriesSet.Genres => ("series_genre", "genre"),
            SeriesSet.Tags => ("series_tag", "tag"),
            _ => ("series_sharing_label", "label"),
        };
        var delete = session.Command($"DELETE FROM {table} WHERE series_id = $s");
        delete.P("$s", seriesId);
        delete.ExecuteNonQuery();
        var insert = session.Command($"INSERT OR IGNORE INTO {table} (series_id, {column}) VALUES ($s, $v)");
        foreach (var value in Clean(values))
        {
            insert.Parameters.Clear();
            insert.P("$s", seriesId).P("$v", value);
            insert.ExecuteNonQuery();
        }
    }

    public static void ReplaceSeriesLinks(DbSession session, string seriesId, IEnumerable<WebLink> links)
    {
        var delete = session.Command("DELETE FROM series_link WHERE series_id = $s");
        delete.P("$s", seriesId);
        delete.ExecuteNonQuery();
        var insert = session.Command("INSERT INTO series_link (series_id, position, label, url) VALUES ($s, $p, $l, $u)");
        var position = 0;
        foreach (var link in links)
        {
            insert.Parameters.Clear();
            insert.P("$s", seriesId).P("$p", position++).P("$l", link.Label.Trim()).P("$u", link.Url.Trim());
            insert.ExecuteNonQuery();
        }
    }

    public static void ReplaceAlternateTitles(DbSession session, string seriesId, IEnumerable<AlternateTitle> titles)
    {
        var delete = session.Command("DELETE FROM series_alternate_title WHERE series_id = $s");
        delete.P("$s", seriesId);
        delete.ExecuteNonQuery();
        var insert = session.Command("INSERT INTO series_alternate_title (series_id, position, label, title) VALUES ($s, $p, $l, $t)");
        var position = 0;
        foreach (var title in titles)
        {
            insert.Parameters.Clear();
            insert.P("$s", seriesId).P("$p", position++).P("$l", title.Label.Trim()).P("$t", title.Title.Trim());
            insert.ExecuteNonQuery();
        }
    }

    public static void ReplaceBookAuthors(DbSession session, string bookId, IEnumerable<Author> authors)
    {
        var delete = session.Command("DELETE FROM book_author WHERE book_id = $b");
        delete.P("$b", bookId);
        delete.ExecuteNonQuery();
        var insert = session.Command("INSERT INTO book_author (book_id, position, name, role) VALUES ($b, $p, $n, $r)");
        var position = 0;
        var seen = new HashSet<(string, string)>();
        foreach (var author in authors)
        {
            var name = author.Name.Trim();
            var role = author.Role.Trim().ToLowerInvariant();
            if (name.Length == 0 || !seen.Add((name.ToLowerInvariant(), role)))
            {
                continue;
            }
            insert.Parameters.Clear();
            insert.P("$b", bookId).P("$p", position++).P("$n", name).P("$r", role);
            insert.ExecuteNonQuery();
        }
    }

    public static void ReplaceBookTags(DbSession session, string bookId, IEnumerable<string> tags)
    {
        var delete = session.Command("DELETE FROM book_tag WHERE book_id = $b");
        delete.P("$b", bookId);
        delete.ExecuteNonQuery();
        var insert = session.Command("INSERT OR IGNORE INTO book_tag (book_id, tag) VALUES ($b, $v)");
        foreach (var tag in Clean(tags))
        {
            insert.Parameters.Clear();
            insert.P("$b", bookId).P("$v", tag);
            insert.ExecuteNonQuery();
        }
    }

    public static void ReplaceBookLinks(DbSession session, string bookId, IEnumerable<WebLink> links)
    {
        var delete = session.Command("DELETE FROM book_link WHERE book_id = $b");
        delete.P("$b", bookId);
        delete.ExecuteNonQuery();
        var insert = session.Command("INSERT INTO book_link (book_id, position, label, url) VALUES ($b, $p, $l, $u)");
        var position = 0;
        foreach (var link in links)
        {
            insert.Parameters.Clear();
            insert.P("$b", bookId).P("$p", position++).P("$l", link.Label.Trim()).P("$u", link.Url.Trim());
            insert.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Recomputes what a series shows about its books (Komga's MetadataAggregator over non-deleted books): booksCount, authors
    /// (distinct by role and name), tags, earliest release date, first non-blank summary by numberSort with its number;
    /// plus the read counters of every user. Logs the series as changed.
    /// </summary>
    public static void RefreshSeriesAggregates(DbSession session, string seriesId)
    {
        var now = session.Now();
        var update = session.Command($"""
            UPDATE series SET book_count = (SELECT COUNT(*) FROM book bc WHERE bc.series_id = $s AND bc.deleted_date IS NULL
                AND {SupersedeSql.Counted("bc")}), last_modified_date = $now WHERE id = $s
            """);
        update.P("$s", seriesId).P("$now", now);
        update.ExecuteNonQuery();
        IgnoreSql.RefreshSeriesFlag(session, seriesId);

        var metadata = session.Command("""
            UPDATE series_metadata SET
                books_release_date = (SELECT MIN(bm.release_date) FROM book b JOIN book_metadata bm ON bm.book_id = b.id WHERE b.series_id = $s AND b.deleted_date IS NULL AND b.ignored_reason IS NULL),
                books_summary = COALESCE((SELECT bm.summary FROM book b JOIN book_metadata bm ON bm.book_id = b.id
                    WHERE b.series_id = $s AND b.deleted_date IS NULL AND b.ignored_reason IS NULL AND trim(bm.summary) <> '' ORDER BY bm.number_sort, b.number LIMIT 1), ''),
                books_summary_number = COALESCE((SELECT bm.number FROM book b JOIN book_metadata bm ON bm.book_id = b.id
                    WHERE b.series_id = $s AND b.deleted_date IS NULL AND b.ignored_reason IS NULL AND trim(bm.summary) <> '' ORDER BY bm.number_sort, b.number LIMIT 1), ''),
                books_last_modified_date = $now
            WHERE series_id = $s
            """);
        metadata.P("$s", seriesId).P("$now", now);
        metadata.ExecuteNonQuery();

        var deleteAuthors = session.Command("DELETE FROM series_books_author WHERE series_id = $s");
        deleteAuthors.P("$s", seriesId);
        deleteAuthors.ExecuteNonQuery();
        var insertAuthors = session.Command($"""
            INSERT INTO series_books_author (series_id, position, name, role)
            SELECT $s, ROW_NUMBER() OVER (ORDER BY first_sort, first_position) - 1, name, role FROM (
                SELECT a.name AS name, a.role AS role, MIN(bm.number_sort) AS first_sort, MIN(a.position) AS first_position
                FROM book b JOIN book_metadata bm ON bm.book_id = b.id JOIN {BookCreditSql.Of("SELECT id FROM book WHERE series_id = $s")} a ON a.book_id = b.id
                WHERE b.series_id = $s AND b.deleted_date IS NULL AND b.ignored_reason IS NULL
                GROUP BY a.name, a.role)
            """);
        insertAuthors.P("$s", seriesId);
        insertAuthors.ExecuteNonQuery();

        var deleteTags = session.Command("DELETE FROM series_books_tag WHERE series_id = $s");
        deleteTags.P("$s", seriesId);
        deleteTags.ExecuteNonQuery();
        var insertTags = session.Command("""
            INSERT OR IGNORE INTO series_books_tag (series_id, tag)
            SELECT $s, t.tag FROM book b JOIN book_tag t ON t.book_id = b.id WHERE b.series_id = $s AND b.deleted_date IS NULL AND b.ignored_reason IS NULL
            """);
        insertTags.P("$s", seriesId);
        insertTags.ExecuteNonQuery();

        Writes.AggregateSeriesProgress(session, seriesId, null);
        Writes.Log(session, ChangeKind.Series, seriesId);
    }

    private static IEnumerable<string> Clean(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            var trimmed = value?.Trim();
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
            {
                yield return trimmed;
            }
        }
    }
}
