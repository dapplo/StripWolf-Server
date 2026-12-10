using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Data.Sql;

/// <summary>
/// Ignored files: books that are not part of the catalogue (<c>book.ignored_reason</c> not NULL) and series made only of them
/// (<c>series.ignored</c>). The reason is derived in one place, here, from the media (status, comment, content kind), the
/// library (<c>include_text_books</c>) and the admin's per-file decision (<c>file_override</c>, keyed by library and relative path).
/// Readers never see these rows: <see cref="AccessSql"/> leaves them out of every query, the aggregates
/// (<see cref="SupersedeSql.Counted"/>) do not count them.
/// </summary>
internal static class IgnoreSql
{
    /// <summary>The path of book <paramref name="book"/> relative to the root of its library <paramref name="library"/> (aliases)</summary>
    public static string RelativePath(string book, string library) =>
        $"(CASE WHEN substr({book}.url, 1, length({library}.root) + 1) = {library}.root || '/' THEN substr({book}.url, length({library}.root) + 2) ELSE {book}.url END)";

    /// <summary>
    /// The reason a book should be ignored now (NULL: it is part of the catalogue). Needs aliases b (book), md (media), l (library)
    /// and fo (its file_override, LEFT JOIN). While a book waits for (re)analysis it keeps its reason, so a rescan does not make it
    /// flicker into the catalogue.
    /// </summary>
    private static readonly string Computed = $"""
        CASE
            WHEN fo.action = 'INCLUDE' THEN NULL
            WHEN fo.action = 'IGNORE' THEN '{IgnoredReasons.IgnoredByAdmin}'
            WHEN b.converted_from_book_id IS NOT NULL THEN NULL
            WHEN md.status IN ('UNKNOWN', 'OUTDATED') THEN b.ignored_reason
            WHEN md.content_kind = 'TEXT' AND l.include_text_books = 0 THEN '{IgnoredReasons.TextBook}'
            ELSE NULL
        END
        """;

    /// <summary>
    /// Recomputes the ignored reason of the books matching <paramref name="where"/> (over aliases b, md, l, fo; values bound by
    /// <paramref name="bind"/>). Changed books are logged for sync; their series' aggregates and ignored flag are refreshed unless
    /// <paramref name="refreshSeries"/> is false (the caller refreshes them itself). Returns the series of the changed books.
    /// </summary>
    public static HashSet<string> Refresh(DbSession session, string where, Action<Microsoft.Data.Sqlite.SqliteCommand> bind, bool refreshSeries = true)
    {
        var select = session.Command($"""
            SELECT b.id, b.series_id, b.ignored_reason, {Computed}
            FROM book b JOIN media md ON md.book_id = b.id JOIN library l ON l.id = b.library_id
            LEFT JOIN file_override fo ON fo.library_id = b.library_id AND fo.path = {RelativePath("b", "l")}
            WHERE {where}
            """);
        bind(select);
        var changed = new List<(string Id, string SeriesId, string? Reason)>();
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                var old = reader.IsDBNull(2) ? null : reader.GetString(2);
                var reason = reader.IsDBNull(3) ? null : reader.GetString(3);
                if (old != reason)
                {
                    changed.Add((reader.GetString(0), reader.GetString(1), reason));
                }
            }
        }
        var series = new HashSet<string>(StringComparer.Ordinal);
        if (changed.Count == 0)
        {
            return series;
        }
        var now = session.Now();
        var update = session.Command("UPDATE book SET ignored_reason = $r, last_modified_date = $now WHERE id = $b");
        foreach (var (id, seriesId, reason) in changed)
        {
            update.Parameters.Clear();
            update.P("$r", reason).P("$now", now).P("$b", id);
            update.ExecuteNonQuery();
            Writes.Log(session, ChangeKind.Book, id);
            series.Add(seriesId);
        }
        if (refreshSeries)
        {
            foreach (var seriesId in series)
            {
                MetadataWrites.RefreshSeriesAggregates(session, seriesId);
            }
        }
        return series;
    }

    /// <summary>A series is ignored when it has books and every one of them is an ignored file</summary>
    public static void RefreshSeriesFlag(DbSession session, string seriesId)
    {
        var update = session.Command("""
            UPDATE series SET ignored = (EXISTS (SELECT 1 FROM book x WHERE x.series_id = $s)
                AND NOT EXISTS (SELECT 1 FROM book x WHERE x.series_id = $s AND x.ignored_reason IS NULL))
            WHERE id = $s
            """);
        update.P("$s", seriesId);
        update.ExecuteNonQuery();
    }
}
