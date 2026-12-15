using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The history of finished scans, analyses and scan test runs of each library (<c>scan_history</c>, docs/scan-speed.md), with the
/// settings they ran with; the newest <see cref="KeptPerLibrary"/> per library are kept. A deleted library's rows go with it.
/// </summary>
public sealed class ScanHistoryRepository(Database database) : IScanHistoryRepository
{
    /// <summary>Rows kept per library; older ones are deleted when a new one is added</summary>
    public const int KeptPerLibrary = 100;

    /// <inheritdoc />
    public Task<ScanHistoryEntry> AddAsync(ScanHistoryEntry entry, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var insert = session.Command("""
                INSERT INTO scan_history (library_id, kind, outcome, started_date, seconds, files_found, books_analyzed, bytes_read, errors,
                    analysis_seconds, cpu_seconds, workers, disk_reads, read_kilobytes, hash_files, slowed, test_id, test_step)
                SELECT $l, $k, $o, $s, $sec, $f, $b, $bytes, $e, $as, $cpu, $w, $dr, $rk, $h, $slowed, $t, $ts
                WHERE EXISTS (SELECT 1 FROM library WHERE id = $l)
                RETURNING id
                """);
            insert.P("$l", entry.LibraryId).P("$k", entry.Kind).P("$o", entry.Outcome).P("$s", entry.StartedAt)
                .P("$sec", Math.Round(entry.Seconds, 2)).P("$f", entry.FilesFound).P("$b", entry.BooksAnalyzed).P("$bytes", entry.BytesRead)
                .P("$e", entry.Errors).P("$as", Math.Round(entry.AnalysisSeconds, 2)).P("$cpu", Math.Round(entry.CpuSeconds, 2))
                .P("$w", entry.Workers).P("$dr", entry.DiskReads).P("$rk", entry.ReadKilobytes).P("$h", entry.HashFiles).P("$slowed", entry.Slowed)
                .P("$t", entry.TestId).P("$ts", entry.TestStep);
            if (insert.ExecuteScalar() is not long id)
            {
                // the library is gone
                return entry;
            }
            var prune = session.Command("""
                DELETE FROM scan_history WHERE library_id = $l AND id <= (
                    SELECT id FROM scan_history WHERE library_id = $l ORDER BY id DESC LIMIT 1 OFFSET $k)
                """);
            prune.P("$l", entry.LibraryId).P("$k", KeptPerLibrary);
            prune.ExecuteNonQuery();
            return entry with { Id = id };
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ScanHistoryEntry>> ListAsync(string libraryId, int size, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync<IReadOnlyList<ScanHistoryEntry>>(session =>
        {
            var command = session.Command("""
                SELECT id, library_id, kind, outcome, started_date, seconds, files_found, books_analyzed, bytes_read, errors, analysis_seconds,
                    cpu_seconds, workers, disk_reads, read_kilobytes, hash_files, slowed, test_id, test_step
                FROM scan_history
                WHERE library_id = $l
                ORDER BY id DESC LIMIT $size
                """);
            command.P("$l", libraryId).P("$size", Math.Clamp(size, 1, KeptPerLibrary));
            var list = new List<ScanHistoryEntry>();
            using var r = command.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ScanHistoryEntry(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.Time(4), r.GetDouble(5),
                    (int)r.Long(6), (int)r.Long(7), r.Long(8), (int)r.Long(9), r.GetDouble(10), r.GetDouble(11), (int)r.Long(12),
                    (int)r.Long(13), (int)r.Long(14), r.Bool(15), r.Bool(16), r.StrOrNull(17), r.StrOrNull(18)));
            }
            return list;
        }, cancellationToken);
    }
}
