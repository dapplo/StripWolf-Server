using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>
/// "Gone from disk" records (<c>gone_series</c>, <c>gone_series_label</c>, <c>gone_series_book</c>): a labelled series that is deleted
/// for good leaves its title, labels and book hashes, so its shelf picks can come back when the same files return. All helpers run
/// inside a write transaction.
/// </summary>
internal static class GoneSeriesSql
{
    /// <summary>
    /// Remembers every series that <paramref name="seriesIdsSql"/> selects (one column, the series id; <c>$p</c> is bound to
    /// <paramref name="parameter"/>) and that has labels. Call it right before those series are deleted.
    /// </summary>
    public static void Remember(DbSession session, string seriesIdsSql, string? parameter)
    {
        var select = session.Command($"""
            SELECT s.id, COALESCE(sm.title, s.name), COALESCE(l.name, '')
            FROM series s LEFT JOIN series_metadata sm ON sm.series_id = s.id LEFT JOIN library l ON l.id = s.library_id
            WHERE s.id IN ({seriesIdsSql}) AND EXISTS (SELECT 1 FROM series_sharing_label sl WHERE sl.series_id = s.id)
            """);
        select.P("$p", parameter);
        var gone = new List<(string SeriesId, string Title, string Library)>();
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                gone.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }
        }
        var now = session.Now();
        foreach (var (seriesId, title, library) in gone)
        {
            var id = Tsid.New();
            var insert = session.Command("INSERT INTO gone_series (id, title, library_name, gone_date) VALUES ($id, $t, $l, $now)");
            insert.P("$id", id).P("$t", title).P("$l", library).P("$now", now);
            insert.ExecuteNonQuery();
            var labels = session.Command("INSERT INTO gone_series_label (gone_id, label) SELECT $id, label FROM series_sharing_label WHERE series_id = $s");
            labels.P("$id", id).P("$s", seriesId);
            labels.ExecuteNonQuery();
            var hashes = session.Command("INSERT OR IGNORE INTO gone_series_book (file_hash, gone_id) SELECT file_hash, $id FROM book WHERE series_id = $s AND file_hash <> ''");
            hashes.P("$id", id).P("$s", seriesId);
            hashes.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// A book just got its file hash: every record holding that hash gives its labels to the book's series and is removed. Returns
    /// whether the series got a label it did not have.
    /// </summary>
    public static bool Restore(DbSession session, string bookId, string fileHash)
    {
        var records = session.Command("SELECT gone_id FROM gone_series_book WHERE file_hash = $h");
        records.P("$h", fileHash);
        var ids = new List<string>();
        using (var reader = records.ExecuteReader())
        {
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
        }
        if (ids.Count == 0)
        {
            return false;
        }
        var series = session.Command("SELECT series_id FROM book WHERE id = $b AND deleted_date IS NULL");
        series.P("$b", bookId);
        if (series.ScalarString() is not { } seriesId)
        {
            return false;
        }
        var added = 0;
        foreach (var id in ids)
        {
            var labels = session.Command("INSERT OR IGNORE INTO series_sharing_label (series_id, label) SELECT $s, label FROM gone_series_label WHERE gone_id = $id");
            labels.P("$s", seriesId).P("$id", id);
            added += labels.ExecuteNonQuery();
            var delete = session.Command("DELETE FROM gone_series WHERE id = $id");
            delete.P("$id", id);
            delete.ExecuteNonQuery();
        }
        if (added > 0)
        {
            var touch = session.Command("UPDATE series_metadata SET last_modified_date = $now WHERE series_id = $s");
            touch.P("$now", session.Now()).P("$s", seriesId);
            touch.ExecuteNonQuery();
            Writes.Log(session, ChangeKind.Series, seriesId);
            Writes.LogBooksOfSeries(session, seriesId);
        }
        return added > 0;
    }

    /// <summary>Every record, newest first</summary>
    public static List<GoneSeries> All(DbSession session)
    {
        var labels = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        using (var reader = session.Command("SELECT gone_id, label FROM gone_series_label ORDER BY label").ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetString(0);
                if (!labels.TryGetValue(id, out var list))
                {
                    labels[id] = list = [];
                }
                list.Add(reader.GetString(1));
            }
        }
        var result = new List<GoneSeries>();
        using (var reader = session.Command("""
            SELECT g.id, g.title, g.library_name, g.gone_date, (SELECT COUNT(*) FROM gone_series_book b WHERE b.gone_id = g.id)
            FROM gone_series g ORDER BY g.gone_date DESC, g.id DESC
            """).ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetString(0);
                result.Add(new GoneSeries
                {
                    Id = id,
                    Title = reader.GetString(1),
                    LibraryName = reader.GetString(2),
                    GoneDate = reader.Time(3),
                    BookCount = reader.GetInt32(4),
                    Labels = labels.GetValueOrDefault(id) ?? [],
                });
            }
        }
        return result;
    }
}
