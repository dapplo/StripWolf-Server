using StripWolf.Formats.Panels;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain.Panels;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>
/// Writes of <c>page_panel</c> (docs/panels.md). A new analysis replaces the ACBF panels with the ones the file has now; panels a
/// person drew or the detection found are not in the file, so they are taken before the pages are replaced and put back on the page
/// with the same checksum and size (else the same file name); a page that is gone loses them.
/// </summary>
internal static class PagePanelWrites
{
    /// <summary>A row kept across a new analysis</summary>
    internal sealed record KeptRow(string Source, bool Reviewed, string Panels, int Count, string FileName, long? Crc32, long? FileSize);

    /// <summary>Removes every panel row of the book and returns the ones that are not from the file (EDITED, DETECTED)</summary>
    public static List<KeptRow> TakeKept(DbSession session, string bookId)
    {
        var select = session.Command("""
            SELECT source, reviewed, panels, panel_count, file_name, crc32, file_size FROM page_panel
            WHERE book_id = $b AND source <> 'ACBF' ORDER BY number
            """);
        select.P("$b", bookId);
        var kept = new List<KeptRow>();
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                kept.Add(new KeptRow(reader.GetString(0), reader.Bool(1), reader.GetString(2), reader.Int(3), reader.Str(4), reader.LongOrNull(5), reader.LongOrNull(6)));
            }
        }
        var delete = session.Command("DELETE FROM page_panel WHERE book_id = $b");
        delete.P("$b", bookId);
        delete.ExecuteNonQuery();
        return kept;
    }

    /// <summary>Puts the kept rows back on their pages and adds the file's ACBF panels where no person's panels are</summary>
    public static void Restore(DbSession session, string bookId, IReadOnlyList<MediaPageInput> pages, List<KeptRow> kept, DateTime now)
    {
        var match = new PageMatcher(pages);
        var taken = new Dictionary<int, string>();
        foreach (var row in kept)
        {
            var number = match.Find(row.FileName, row.Crc32, row.FileSize);
            if (number == 0)
            {
                continue;
            }
            var page = pages[number - 1];
            Insert(session, bookId, number, row.Source, row.Reviewed, row.Panels, row.Count, page, now);
            taken[number] = row.Source;
        }
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            if (page.AcbfPanels is not { Count: > 0 } panels)
            {
                continue;
            }
            var number = i + 1;
            if (taken.TryGetValue(number, out var source))
            {
                if (PanelSources.Rank(source) >= PanelSources.Rank(PanelSources.Acbf))
                {
                    continue;
                }
                var remove = session.Command("DELETE FROM page_panel WHERE book_id = $b AND number = $n");
                remove.P("$b", bookId).P("$n", number);
                remove.ExecuteNonQuery();
            }
            Insert(session, bookId, number, PanelSources.Acbf, true, PanelCodec.Encode(panels), panels.Count, page, now);
        }
    }

    /// <summary>
    /// Stores the ACBF panels read for a book analyzed before panels were kept (the panel task): only pages without a person's panels
    /// get them; the book counts as read afterwards
    /// </summary>
    public static void SaveAcbf(DbSession session, string bookId, IReadOnlyDictionary<int, IReadOnlyList<Panel>> panelsByPage, DateTime now)
    {
        var pages = new Dictionary<int, (string FileName, long? Crc, long? Size)>();
        var select = session.Command($"SELECT number, file_name, crc32, file_size FROM media_page WHERE book_key = {PageSql.BookKey("$b")}");
        select.P("$b", bookId);
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                pages[reader.GetInt32(0)] = (reader.Str(1), reader.LongOrNull(2), reader.LongOrNull(3));
            }
        }
        var existing = session.Command("SELECT source FROM page_panel WHERE book_id = $b AND number = $n");
        foreach (var (number, panels) in panelsByPage)
        {
            if (panels.Count == 0 || !pages.TryGetValue(number, out var page))
            {
                continue;
            }
            existing.Parameters.Clear();
            existing.P("$b", bookId).P("$n", number);
            if (existing.ScalarString() is { } source && PanelSources.Rank(source) >= PanelSources.Rank(PanelSources.Acbf))
            {
                continue;
            }
            var upsert = session.Command("""
                INSERT OR REPLACE INTO page_panel (book_id, number, source, reviewed, panels, panel_count, file_name, crc32, file_size, last_modified_date)
                VALUES ($b, $n, $s, 1, $p, $c, $f, $crc, $size, $now)
                """);
            upsert.P("$b", bookId).P("$n", number).P("$s", PanelSources.Acbf).P("$p", PanelCodec.Encode(panels)).P("$c", panels.Count)
                .P("$f", page.FileName).P("$crc", page.Crc).P("$size", page.Size).P("$now", now);
            upsert.ExecuteNonQuery();
        }
        var done = session.Command("UPDATE media SET panels_read = 1 WHERE book_id = $b");
        done.P("$b", bookId);
        done.ExecuteNonQuery();
    }

    /// <summary>
    /// A person's panels for one page (the panel editor): stored as <see cref="PanelSources.Edited"/> in place of whatever the page had;
    /// no panels and not reviewed removes the page's row. <paramref name="fileName"/> is the page's entry name when the caller could read
    /// it from the archive ("" otherwise): a new analysis finds a page whose image changed by it. Null when the book has no such page.
    /// </summary>
    public static PagePanels? SaveEdited(DbSession session, string bookId, int number, bool reviewed, IReadOnlyList<Panel> panels, string fileName, DateTime now)
    {
        var select = session.Command($"SELECT file_name, crc32, file_size FROM media_page WHERE book_key = {PageSql.BookKey("$b")} AND number = $n");
        select.P("$b", bookId).P("$n", number);
        long? crc, size;
        using (var reader = select.ExecuteReader())
        {
            if (!reader.Read())
            {
                return null;
            }
            (fileName, crc, size) = (reader.StrOrNull(0) ?? fileName, reader.LongOrNull(1), reader.LongOrNull(2));
        }
        if (!reviewed && panels.Count == 0)
        {
            var delete = session.Command("DELETE FROM page_panel WHERE book_id = $b AND number = $n");
            delete.P("$b", bookId).P("$n", number);
            delete.ExecuteNonQuery();
            return new PagePanels(number, PanelSources.Edited, false, []);
        }
        var upsert = session.Command("""
            INSERT OR REPLACE INTO page_panel (book_id, number, source, reviewed, panels, panel_count, file_name, crc32, file_size, last_modified_date)
            VALUES ($b, $n, $s, $r, $p, $c, $f, $crc, $size, $now)
            """);
        upsert.P("$b", bookId).P("$n", number).P("$s", PanelSources.Edited).P("$r", reviewed).P("$p", PanelCodec.Encode(panels))
            .P("$c", panels.Count).P("$f", fileName).P("$crc", crc).P("$size", size).P("$now", now);
        upsert.ExecuteNonQuery();
        return new PagePanels(number, PanelSources.Edited, reviewed, PanelCodec.Decode(PanelCodec.Encode(panels)));
    }

    private static void Insert(DbSession session, string bookId, int number, string source, bool reviewed, string panels, int count, MediaPageInput page, DateTime now)
    {
        var insert = session.Command("""
            INSERT INTO page_panel (book_id, number, source, reviewed, panels, panel_count, file_name, crc32, file_size, last_modified_date)
            VALUES ($b, $n, $s, $r, $p, $c, $f, $crc, $size, $now)
            """);
        insert.P("$b", bookId).P("$n", number).P("$s", source).P("$r", reviewed).P("$p", panels).P("$c", count).P("$f", page.FileName)
            .P("$crc", page.Crc32 is { } crc ? (long?)crc : null).P("$size", page.FileSize).P("$now", now);
        insert.ExecuteNonQuery();
    }
}

/// <summary>
/// Finds the page a row written for an earlier analysis belongs to now: the page with the same checksum and size (identical images,
/// blank pages or repeated credits, share one: each row takes the first page of it still free, preferring the page of the same name),
/// else the page of the same file name; 0 when it is gone. A page is given out once.
/// </summary>
internal sealed class PageMatcher
{
    private readonly Dictionary<(long Crc, long Size), List<int>> _byChecksum = [];
    private readonly Dictionary<string, int> _byName = new(StringComparer.Ordinal);
    private readonly HashSet<int> _taken = [];

    public PageMatcher(IReadOnlyList<MediaPageInput> pages)
    {
        for (var i = 0; i < pages.Count; i++)
        {
            if (pages[i].Crc32 is { } crc && pages[i].FileSize is { } size)
            {
                if (!_byChecksum.TryGetValue((crc, size), out var numbers))
                {
                    _byChecksum[(crc, size)] = numbers = [];
                }
                numbers.Add(i + 1);
            }
            _byName.TryAdd(pages[i].FileName, i + 1);
        }
    }

    public int Find(string fileName, long? crc32, long? fileSize)
    {
        var named = _byName.TryGetValue(fileName, out var n) && !_taken.Contains(n) ? n : 0;
        int number;
        if (crc32 is { } crc && fileSize is { } size && _byChecksum.TryGetValue((crc, size), out var same))
        {
            number = same.Contains(named) ? named : same.FirstOrDefault(candidate => !_taken.Contains(candidate));
        }
        else
        {
            number = named;
        }
        if (number != 0)
        {
            _taken.Add(number);
        }
        return number;
    }
}
