using StripWolf.Formats.Identifiers;
namespace StripWolf.Server.Persistence.Sql;

/// <summary>Change kinds in <c>change_log</c></summary>
internal static class ChangeKind
{
    public const string Series = "series";
    public const string Book = "book";
    public const string ReadProgress = "readProgress";
    public const string ReadList = "readlist";
    public const string Collection = "collection";

    /// <summary>A user's own page bookmarks of a book (<c>entity_id</c>: the book)</summary>
    public const string Bookmarks = "bookmarks";

    /// <summary>A user's access changed (only used to force their clients to resync, never listed)</summary>
    public const string Access = "access";
}

/// <summary>Write helpers shared by repositories (all run inside a write transaction)</summary>
internal static class Writes
{
    public static void Log(DbSession session, string kind, string entityId, string? userId = null, bool deleted = false)
    {
        var command = session.Command("INSERT INTO change_log (kind, entity_id, user_id, deleted, created_date) VALUES ($k, $e, $u, $d, $t)");
        command.P("$k", kind).P("$e", entityId).P("$u", userId).P("$d", deleted).P("$t", session.Now());
        command.ExecuteNonQuery();
    }

    /// <summary>Logs every (non-deleted) book of a series as changed (e.g. the series title changed, which books embed)</summary>
    public static void LogBooksOfSeries(DbSession session, string seriesId)
    {
        var command = session.Command("INSERT INTO change_log (kind, entity_id, user_id, deleted, created_date) SELECT 'book', id, NULL, 0, $t FROM book WHERE series_id = $s");
        command.P("$t", session.Now()).P("$s", seriesId);
        command.ExecuteNonQuery();
    }

    /// <summary>Re-indexes a series for full-text search (title, sort title, alternate titles, publisher, genres, tags)</summary>
    public static void IndexSeries(DbSession session, string seriesId)
    {
        var doc = EnsureDoc(session, "series", seriesId);
        var delete = session.Command("DELETE FROM search_fts WHERE rowid = $r");
        delete.P("$r", doc);
        delete.ExecuteNonQuery();
        var insert = session.Command("""
            INSERT INTO search_fts (rowid, title, extra)
            SELECT $r, sm.title || ' ' || sm.title_sort || COALESCE((SELECT ' ' || group_concat(title, ' ') FROM series_alternate_title WHERE series_id = $s), ''),
                   sm.publisher
                   || COALESCE((SELECT ' ' || group_concat(genre, ' ') FROM series_genre WHERE series_id = $s), '')
                   || COALESCE((SELECT ' ' || group_concat(tag, ' ') FROM series_tag WHERE series_id = $s), '')
            FROM series_metadata sm WHERE sm.series_id = $s
            """);
        insert.P("$r", doc).P("$s", seriesId);
        insert.ExecuteNonQuery();
    }

    /// <summary>
    /// Stores the duplicate key of a book's non-ISBN barcode number from <paramref name="source"/> (<c>COMICINFO</c> or <c>BARCODE</c>)
    /// in <c>book_gtin</c>, or removes it when <paramref name="code"/> has none (<see cref="Gtin.DuplicateKey"/>)
    /// </summary>
    public static void SetGtin(DbSession session, string bookId, string source, string? code)
    {
        if (Gtin.DuplicateKey(code) is { } key)
        {
            var upsert = session.Command("INSERT INTO book_gtin (book_id, source, gtin) VALUES ($b, $s, $g) ON CONFLICT (book_id, source) DO UPDATE SET gtin = excluded.gtin");
            upsert.P("$b", bookId).P("$s", source).P("$g", key);
            upsert.ExecuteNonQuery();
        }
        else
        {
            var delete = session.Command("DELETE FROM book_gtin WHERE book_id = $b AND source = $s");
            delete.P("$b", bookId).P("$s", source);
            delete.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Replaces the ISBNs <paramref name="source"/> found for a book (<c>book_isbn</c>, in order of preference; docs/isbn-lookup.md,
    /// "Several ISBNs"); true when they changed
    /// </summary>
    public static bool SetIsbns(DbSession session, string bookId, string source, IReadOnlyList<string> isbns)
    {
        var current = new List<string>();
        var read = session.Command("SELECT isbn FROM book_isbn WHERE book_id = $b AND source = $s ORDER BY position");
        read.P("$b", bookId).P("$s", source);
        using (var reader = read.ExecuteReader())
        {
            while (reader.Read())
            {
                current.Add(reader.GetString(0));
            }
        }
        if (current.SequenceEqual(isbns, StringComparer.Ordinal))
        {
            return false;
        }
        var delete = session.Command("DELETE FROM book_isbn WHERE book_id = $b AND source = $s");
        delete.P("$b", bookId).P("$s", source);
        delete.ExecuteNonQuery();
        for (var position = 0; position < isbns.Count; position++)
        {
            var insert = session.Command("INSERT OR IGNORE INTO book_isbn (book_id, source, isbn, position) VALUES ($b, $s, $i, $p)");
            insert.P("$b", bookId).P("$s", source).P("$i", isbns[position]).P("$p", position);
            insert.ExecuteNonQuery();
        }
        return true;
    }

    /// <summary>Re-indexes a book for full-text search (title, file name, number, ISBN, tags, authors; ComicInfo characters, teams, locations, story arc)</summary>
    public static void IndexBook(DbSession session, string bookId)
    {
        var doc = EnsureDoc(session, "book", bookId);
        var delete = session.Command("DELETE FROM search_fts WHERE rowid = $r");
        delete.P("$r", doc);
        delete.ExecuteNonQuery();
        var insert = session.Command($"""
            INSERT INTO search_fts (rowid, title, extra)
            SELECT $r, bm.title || ' ' || b.name,
                   bm.number || ' ' || bm.isbn
                   || COALESCE((SELECT ' ' || group_concat(isbn, ' ') FROM book_isbn WHERE book_id = $b AND isbn <> bm.isbn), '')
                   || COALESCE((SELECT ' ' || group_concat(tag, ' ') FROM book_tag WHERE book_id = $b), '')
                   || COALESCE((SELECT ' ' || group_concat(name, ' ') FROM {BookCreditSql.Of("$b")} WHERE book_id = $b), '')
                   || COALESCE((SELECT ' ' || group_concat(name, ' ') FROM book_character WHERE book_id = $b), '')
                   || COALESCE((SELECT ' ' || group_concat(name, ' ') FROM book_team WHERE book_id = $b), '')
                   || COALESCE((SELECT ' ' || group_concat(name, ' ') FROM book_location WHERE book_id = $b), '')
                   || COALESCE((SELECT ' ' || story_arc FROM book_comicinfo WHERE book_id = $b AND story_arc IS NOT NULL), '')
            FROM book b JOIN book_metadata bm ON bm.book_id = b.id WHERE b.id = $b
            """);
        insert.P("$r", doc).P("$b", bookId);
        insert.ExecuteNonQuery();
    }

    private static long EnsureDoc(DbSession session, string kind, string entityId)
    {
        var command = session.Command("INSERT INTO search_doc (kind, entity_id) VALUES ($k, $e) ON CONFLICT (kind, entity_id) DO UPDATE SET kind = excluded.kind RETURNING rowid");
        command.P("$k", kind).P("$e", entityId);
        return command.ScalarLong();
    }

    /// <summary>
    /// Recomputes a user's read/in-progress counts for a series (non-deleted books only); the row is removed when nothing is read,
    /// which is what "unread" means in the series readStatus condition.
    /// </summary>
    public static void AggregateSeriesProgress(DbSession session, string seriesId, string? userId)
    {
        var delete = session.Command("DELETE FROM read_progress_series WHERE series_id = $s AND ($u IS NULL OR user_id = $u)");
        delete.P("$s", seriesId).P("$u", userId);
        delete.ExecuteNonQuery();
        var insert = session.Command($"""
            INSERT INTO read_progress_series (user_id, series_id, read_count, in_progress_count, most_recent_read_date)
            SELECT r.user_id, b.series_id, SUM(r.completed = 1), SUM(r.completed = 0), MAX(r.read_date)
            FROM book b JOIN read_progress r ON r.book_id = b.id
            WHERE b.series_id = $s AND b.deleted_date IS NULL AND {SupersedeSql.Counted("b")} AND ($u IS NULL OR r.user_id = $u)
            GROUP BY r.user_id, b.series_id
            """);
        insert.P("$s", seriesId).P("$u", userId);
        insert.ExecuteNonQuery();
    }

    /// <summary>The series of a book, null when the book does not exist</summary>
    public static string? SeriesOfBook(DbSession session, string bookId)
    {
        var command = session.Command("SELECT series_id FROM book WHERE id = $b");
        command.P("$b", bookId);
        return command.ScalarString();
    }
}
