using StripWolf.Server.Application.Persistence;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>
/// Writes of <c>page_edit</c>, the page types a person set in the panel editor (docs/panels.md). They are applied to
/// <c>media_page</c>, so every reader of page types (pages, search, cover, conversions) sees them; a new analysis or a metadata refresh
/// writes ComicInfo's types and the edits are applied again, found by checksum or name like the panels (<see cref="PageMatcher"/>).
/// </summary>
internal static class PageEditWrites
{
    /// <summary>An edit kept across a new analysis</summary>
    internal sealed record KeptEdit(string? PageType, bool DoublePage, string FileName, long? Crc32, long? FileSize);

    /// <summary>
    /// Stores a page's type and double-page flag and applies them; false when the book has no such page. <paramref name="pageType"/>
    /// is canonical (checked by the caller), null for none.
    /// </summary>
    public static bool Save(DbSession session, string bookId, int number, string? pageType, bool doublePage, DateTime now)
    {
        var select = session.Command("SELECT file_name, crc32, file_size FROM media_page WHERE book_id = $b AND number = $n");
        select.P("$b", bookId).P("$n", number);
        string fileName;
        long? crc, size;
        using (var reader = select.ExecuteReader())
        {
            if (!reader.Read())
            {
                return false;
            }
            (fileName, crc, size) = (reader.GetString(0), reader.LongOrNull(1), reader.LongOrNull(2));
        }
        Insert(session, bookId, number, new KeptEdit(pageType, doublePage, fileName, crc, size), now, replace: true);
        Apply(session, bookId);
        return true;
    }

    /// <summary>The book's edits by page number</summary>
    public static Dictionary<int, (string? PageType, bool DoublePage)> List(DbSession session, string bookId)
    {
        var select = session.Command("SELECT number, page_type, double_page FROM page_edit WHERE book_id = $b");
        select.P("$b", bookId);
        var result = new Dictionary<int, (string?, bool)>();
        using var reader = select.ExecuteReader();
        while (reader.Read())
        {
            result[reader.GetInt32(0)] = (reader.Str(1) is { Length: > 0 } type ? type : null, reader.Bool(2));
        }
        return result;
    }

    /// <summary>Removes the book's edits and returns them (before its pages are replaced)</summary>
    public static List<KeptEdit> TakeKept(DbSession session, string bookId)
    {
        var select = session.Command("SELECT page_type, double_page, file_name, crc32, file_size FROM page_edit WHERE book_id = $b ORDER BY number");
        select.P("$b", bookId);
        var kept = new List<KeptEdit>();
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                kept.Add(new KeptEdit(reader.Str(0) is { Length: > 0 } type ? type : null, reader.Bool(1), reader.Str(2), reader.LongOrNull(3), reader.LongOrNull(4)));
            }
        }
        var delete = session.Command("DELETE FROM page_edit WHERE book_id = $b");
        delete.P("$b", bookId);
        delete.ExecuteNonQuery();
        return kept;
    }

    /// <summary>Puts the kept edits back on their pages (a page that is gone loses its edit) and applies them</summary>
    public static void Restore(DbSession session, string bookId, IReadOnlyList<MediaPageInput> pages, List<KeptEdit> kept, DateTime now)
    {
        if (kept.Count == 0)
        {
            return;
        }
        var match = new PageMatcher(pages);
        foreach (var edit in kept)
        {
            var number = match.Find(edit.FileName, edit.Crc32, edit.FileSize);
            if (number != 0)
            {
                var page = pages[number - 1];
                Insert(session, bookId, number, edit with { FileName = page.FileName, Crc32 = page.Crc32, FileSize = page.FileSize }, now, replace: false);
            }
        }
        Apply(session, bookId);
    }

    /// <summary>Writes the book's edits over the page types <c>media_page</c> has (from ComicInfo)</summary>
    public static void Apply(DbSession session, string bookId)
    {
        var update = session.Command("""
            UPDATE media_page SET
                page_type = (SELECT e.page_type FROM page_edit e WHERE e.book_id = media_page.book_id AND e.number = media_page.number),
                double_page = (SELECT e.double_page FROM page_edit e WHERE e.book_id = media_page.book_id AND e.number = media_page.number)
            WHERE book_id = $b AND number IN (SELECT number FROM page_edit WHERE book_id = $b)
            """);
        update.P("$b", bookId);
        update.ExecuteNonQuery();
    }

    private static void Insert(DbSession session, string bookId, int number, KeptEdit edit, DateTime now, bool replace)
    {
        var insert = session.Command($"""
            INSERT {(replace ? "OR REPLACE " : "")}INTO page_edit (book_id, number, page_type, double_page, file_name, crc32, file_size, last_modified_date)
            VALUES ($b, $n, $t, $d, $f, $crc, $size, $now)
            """);
        insert.P("$b", bookId).P("$n", number).P("$t", edit.PageType).P("$d", edit.DoublePage).P("$f", edit.FileName)
            .P("$crc", edit.Crc32).P("$size", edit.FileSize).P("$now", now);
        insert.ExecuteNonQuery();
    }
}
