using StripWolf.Formats.Catalogues;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Series matched to catalogue volumes and their books' issues (<c>series_catalogue_match</c>, <c>book_catalogue_match</c>,
/// docs/isbn-lookup.md "Find in catalogue")
/// </summary>
public sealed class CatalogueMatchRepository(Database database) : ICatalogueMatchRepository
{
    private const string SeriesColumns = "series_id, source, volume_id, volume_name, year_began, matched_date, list_only";

    /// <summary>The catalogue in <paramref name="column"/> is one of the parameter $sources (<see cref="Sources"/>)</summary>
    private static string Asked(string column) => $"instr($sources, ',' || {column} || ',') > 0";

    private static string Sources(IReadOnlyCollection<string> sources) => "," + string.Join(',', sources) + ",";

    public Task<SeriesCatalogueMatch?> GetSeriesAsync(string seriesId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session => Series(session, seriesId), cancellationToken);

    private static SeriesCatalogueMatch? Series(DbSession session, string seriesId)
    {
        var command = session.Command($"SELECT {SeriesColumns} FROM series_catalogue_match WHERE series_id = $s");
        command.P("$s", seriesId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSeries(reader) : null;
    }

    private static SeriesCatalogueMatch ReadSeries(Microsoft.Data.Sqlite.SqliteDataReader reader, int at = 0) =>
        new(reader.GetString(at), reader.GetString(at + 1), reader.GetString(at + 2), reader.GetString(at + 3), reader.IntOrNull(at + 4), reader.Time(at + 5), reader.Bool(at + 6));

    public Task<Dictionary<string, BookCatalogueMatch>> BooksAsync(string seriesId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT m.book_id, m.source, m.volume_id, m.issue_id, m.number, m.state, m.fields, m.by_person, m.checked_date
                FROM book_catalogue_match m JOIN book b ON b.id = m.book_id
                WHERE b.series_id = $s AND b.deleted_date IS NULL
                """);
            command.P("$s", seriesId);
            var matches = new Dictionary<string, BookCatalogueMatch>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                matches[reader.GetString(0)] = new BookCatalogueMatch(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), reader.GetString(6).Split(',', StringSplitOptions.RemoveEmptyEntries), reader.Bool(7), reader.Time(8));
            }
            return matches;
        }, cancellationToken);

    public Task<int> SaveAsync(SeriesCatalogueMatch volume, IReadOnlyList<(string BookId, string Number, string? IssueId)> books, string? userId,
        CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var now = session.Now();
            var series = session.Command("""
                INSERT INTO series_catalogue_match (series_id, source, volume_id, volume_name, year_began, matched_by, matched_date, list_only)
                SELECT id, $source, $volume, $name, $year, (SELECT id FROM "user" WHERE id = $u), $now, 0 FROM series WHERE id = $s
                ON CONFLICT (series_id) DO UPDATE SET source = excluded.source, volume_id = excluded.volume_id, volume_name = excluded.volume_name,
                    year_began = excluded.year_began, matched_by = excluded.matched_by, matched_date = excluded.matched_date, list_only = 0
                """);
            series.P("$source", volume.Source).P("$volume", volume.VolumeId).P("$name", volume.VolumeName).P("$year", volume.YearBegan).P("$u", userId)
                .P("$now", now).P("$s", volume.SeriesId);
            if (series.ExecuteNonQuery() == 0)
            {
                return 0;
            }
            var pending = 0;
            foreach (var (bookId, number, issueId) in books)
            {
                var state = issueId is null ? CatalogueMatchStates.Skipped : CatalogueMatchStates.Pending;
                // the same issue as before keeps its state: its details are not fetched again
                var save = session.Command("""
                    INSERT INTO book_catalogue_match (book_id, series_id, source, volume_id, issue_id, number, state, by_person, matched_date, checked_date)
                    SELECT id, series_id, $source, $volume, $issue, $number, $state, 1, $now, $now FROM book WHERE id = $b AND series_id = $s AND deleted_date IS NULL
                    ON CONFLICT (book_id) DO UPDATE SET series_id = excluded.series_id, source = excluded.source, volume_id = excluded.volume_id,
                        number = excluded.number, by_person = 1, matched_date = excluded.matched_date, checked_date = excluded.checked_date,
                        state = CASE WHEN book_catalogue_match.issue_id = excluded.issue_id AND book_catalogue_match.source = excluded.source
                                      AND book_catalogue_match.state IN ('APPLIED', 'PENDING') THEN book_catalogue_match.state ELSE excluded.state END,
                        fields = CASE WHEN book_catalogue_match.issue_id = excluded.issue_id AND book_catalogue_match.source = excluded.source THEN book_catalogue_match.fields ELSE '' END,
                        record = CASE WHEN book_catalogue_match.issue_id = excluded.issue_id AND book_catalogue_match.source = excluded.source THEN book_catalogue_match.record ELSE NULL END,
                        issue_id = excluded.issue_id
                    RETURNING state
                    """);
                save.P("$source", volume.Source).P("$volume", volume.VolumeId).P("$issue", issueId ?? "").P("$number", number).P("$state", state)
                    .P("$now", now).P("$b", bookId).P("$s", volume.SeriesId);
                if (save.ScalarString() == CatalogueMatchStates.Pending)
                {
                    pending++;
                }
            }
            return pending;
        }, cancellationToken);

    public Task<bool> ForgetAsync(string seriesId, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var books = session.Command("DELETE FROM book_catalogue_match WHERE series_id = $s");
            books.P("$s", seriesId);
            books.ExecuteNonQuery();
            var list = session.Command("DELETE FROM series_catalogue_list WHERE series_id = $s");
            list.P("$s", seriesId);
            list.ExecuteNonQuery();
            var series = session.Command("DELETE FROM series_catalogue_match WHERE series_id = $s");
            series.P("$s", seriesId);
            if (series.ExecuteNonQuery() == 0)
            {
                return false;
            }
            RecordSearch(session, seriesId, "", VolumeSearchResults.Dismissed);
            return true;
        }, cancellationToken);

    public Task<List<PendingCatalogueMatch>> ListPendingAsync(string libraryId, string? seriesId, IReadOnlyCollection<string> sources, DateTime retryFailedBefore, int max,
        CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT m.book_id, m.series_id, m.source, m.issue_id, m.record
                FROM book_catalogue_match m JOIN book b ON b.id = m.book_id
                WHERE b.library_id = $l AND b.deleted_date IS NULL AND m.series_id = b.series_id AND ($s IS NULL OR m.series_id = $s) AND m.issue_id <> ''
                  AND {Asked("m.source")}
                  AND (m.state = '{CatalogueMatchStates.Pending}' OR (m.state = '{CatalogueMatchStates.Failed}' AND m.checked_date < $failed))
                ORDER BY m.by_person DESC, m.matched_date, m.book_id
                LIMIT $max
                """);
            command.P("$l", libraryId).P("$s", seriesId).P("$sources", Sources(sources)).P("$failed", retryFailedBefore).P("$max", max);
            var list = new List<PendingCatalogueMatch>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PendingCatalogueMatch(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.StrOrNull(4)));
            }
            return list;
        }, cancellationToken);

    /// <summary>Books of a matched series (aliases b, bm, sc) that are not lined up with its volume yet (parameter $none)</summary>
    private const string NewBook = $"""
        sc.list_only = 0 AND b.deleted_date IS NULL AND b.series_id = sc.series_id AND bm.number <> ''
        AND NOT EXISTS (SELECT 1 FROM book_catalogue_match m WHERE m.book_id = b.id AND m.series_id = sc.series_id AND m.source = sc.source
            AND m.volume_id = sc.volume_id AND (m.state <> '{CatalogueMatchStates.None}' OR (m.checked_date >= $none AND m.number = bm.number)))
        """;

    public Task<List<(SeriesCatalogueMatch Volume, List<(string BookId, string Number)> Books)>> ListNewBooksAsync(string libraryId, IReadOnlyCollection<string> sources, DateTime retryNoneBefore,
        CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT sc.series_id, sc.source, sc.volume_id, sc.volume_name, sc.year_began, sc.matched_date, sc.list_only, b.id, bm.number
                FROM series_catalogue_match sc JOIN series s ON s.id = sc.series_id
                JOIN book b ON b.series_id = sc.series_id JOIN book_metadata bm ON bm.book_id = b.id
                WHERE s.library_id = $l AND s.deleted_date IS NULL AND {Asked("sc.source")} AND {NewBook}
                ORDER BY sc.series_id, bm.number_sort, b.id
                """);
            command.P("$l", libraryId).P("$sources", Sources(sources)).P("$none", retryNoneBefore);
            var list = new List<(SeriesCatalogueMatch Volume, List<(string BookId, string Number)> Books)>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (list.Count == 0 || list[^1].Volume.SeriesId != reader.GetString(0))
                {
                    list.Add((ReadSeries(reader), []));
                }
                list[^1].Books.Add((reader.GetString(7), reader.GetString(8)));
            }
            return list;
        }, cancellationToken);

    public Task<SeriesIssueList?> IssueListAsync(string seriesId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var list = session.Command("""
                SELECT l.checked_date FROM series_catalogue_list l
                JOIN series_catalogue_match sc ON sc.series_id = l.series_id AND sc.source = l.source AND sc.volume_id = l.volume_id
                WHERE l.series_id = $s
                """);
            list.P("$s", seriesId);
            DateTime date;
            using (var found = list.ExecuteReader())
            {
                if (!found.Read())
                {
                    return null;
                }
                date = found.Time(0);
            }
            var command = session.Command("SELECT issue_id, number, cover_date FROM series_catalogue_issue WHERE series_id = $s ORDER BY position");
            command.P("$s", seriesId);
            var issues = new List<CatalogueIssue>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                issues.Add(new CatalogueIssue(reader.GetString(0), reader.GetString(1), reader.DateOrNull(2), null));
            }
            return new SeriesIssueList(date, issues);
        }, cancellationToken);

    public Task SaveIssueListAsync(SeriesCatalogueMatch volume, IReadOnlyList<CatalogueIssue> issues, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            SaveIssueList(session, volume, issues);
            return true;
        }, cancellationToken);

    private static void SaveIssueList(DbSession session, SeriesCatalogueMatch volume, IReadOnlyList<CatalogueIssue> issues)
    {
        // its issues go with it
        var delete = session.Command("DELETE FROM series_catalogue_list WHERE series_id = $s");
        delete.P("$s", volume.SeriesId);
        delete.ExecuteNonQuery();
        var list = session.Command("""
            INSERT INTO series_catalogue_list (series_id, source, volume_id, checked_date)
            SELECT series_id, source, volume_id, $now FROM series_catalogue_match WHERE series_id = $s AND source = $source AND volume_id = $volume
            """);
        list.P("$now", session.Now()).P("$s", volume.SeriesId).P("$source", volume.Source).P("$volume", volume.VolumeId);
        if (list.ExecuteNonQuery() == 0)
        {
            return;
        }
        for (var i = 0; i < issues.Count; i++)
        {
            var insert = session.Command("INSERT INTO series_catalogue_issue (series_id, position, issue_id, number, cover_date) VALUES ($s, $p, $i, $n, $d)");
            insert.P("$s", volume.SeriesId).P("$p", i).P("$i", issues[i].Id).P("$n", issues[i].Number).P("$d", issues[i].CoverDate);
            insert.ExecuteNonQuery();
        }
    }

    public Task<List<VolumeSearchSeries>> ListVolumeSearchesAsync(string libraryId, DateTime retryFailedBefore, DateTime retryNoneBefore,
        CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT s.id, sm.title, s.name, sm.language
                FROM series s JOIN series_metadata sm ON sm.series_id = s.id
                LEFT JOIN series_volume_search v ON v.series_id = s.id
                WHERE s.library_id = $l AND s.deleted_date IS NULL AND s.oneshot = 0
                  AND NOT EXISTS (SELECT 1 FROM series_catalogue_match sc WHERE sc.series_id = s.id)
                  AND NOT EXISTS (SELECT 1 FROM missing_choice c WHERE c.series_id = s.id AND c.complete = 1)
                  AND (v.series_id IS NULL
                    OR (v.result = '{VolumeSearchResults.Failed}' AND v.searched_date < $failed)
                    OR (v.result IN ('{VolumeSearchResults.None}', '{VolumeSearchResults.Found}') AND (v.searched_date < $none OR v.title <> sm.title)))
                ORDER BY v.searched_date, sm.title_sort COLLATE NOCASE, s.id
                """);
            command.P("$l", libraryId).P("$failed", retryFailedBefore).P("$none", retryNoneBefore);
            var due = new List<VolumeSearchSeries>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                due.Add(new VolumeSearchSeries(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
            }
            return due;
        }, cancellationToken);

    public Task SaveVolumeSearchAsync(string seriesId, string title, string result, SeriesCatalogueMatch? volume, IReadOnlyList<CatalogueIssue> issues,
        CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            RecordSearch(session, seriesId, title, result);
            if (volume is null)
            {
                return true;
            }
            var match = session.Command("""
                INSERT INTO series_catalogue_match (series_id, source, volume_id, volume_name, year_began, matched_by, matched_date, list_only)
                SELECT id, $source, $volume, $name, $year, NULL, $now, 1 FROM series WHERE id = $s
                ON CONFLICT (series_id) DO NOTHING
                """);
            match.P("$source", volume.Source).P("$volume", volume.VolumeId).P("$name", volume.VolumeName).P("$year", volume.YearBegan).P("$now", session.Now())
                .P("$s", seriesId);
            if (match.ExecuteNonQuery() > 0)
            {
                SaveIssueList(session, volume, issues);
            }
            return true;
        }, cancellationToken);

    private static void RecordSearch(DbSession session, string seriesId, string title, string result)
    {
        var command = session.Command("""
            INSERT INTO series_volume_search (series_id, title, result, searched_date) SELECT id, $t, $r, $now FROM series WHERE id = $s
            ON CONFLICT (series_id) DO UPDATE SET title = excluded.title, result = excluded.result, searched_date = excluded.searched_date
            """);
        command.P("$t", title).P("$r", result).P("$now", session.Now()).P("$s", seriesId);
        command.ExecuteNonQuery();
    }

    /// <summary>The stored issues of a matched series (aliases sc, s) are of its volume and recent enough (parameters $lists, $listonly)</summary>
    private const string HasIssueList = "EXISTS (SELECT 1 FROM series_catalogue_list l WHERE l.series_id = sc.series_id AND l.source = sc.source AND l.volume_id = sc.volume_id AND l.checked_date >= CASE sc.list_only WHEN 1 THEN $listonly ELSE $lists END)";

    public Task<List<SeriesCatalogueMatch>> ListDueIssueListsAsync(string libraryId, string? seriesId, IReadOnlyCollection<string> sources, DateTime checkedBefore,
        DateTime listOnlyBefore, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT sc.series_id, sc.source, sc.volume_id, sc.volume_name, sc.year_began, sc.matched_date, sc.list_only
                FROM series_catalogue_match sc JOIN series s ON s.id = sc.series_id
                WHERE s.library_id = $l AND s.deleted_date IS NULL AND ($s IS NULL OR s.id = $s) AND {Asked("sc.source")} AND NOT {HasIssueList}
                ORDER BY (SELECT l.checked_date FROM series_catalogue_list l WHERE l.series_id = sc.series_id), sc.series_id
                """);
            command.P("$l", libraryId).P("$s", seriesId).P("$sources", Sources(sources)).P("$lists", checkedBefore).P("$listonly", listOnlyBefore);
            var due = new List<SeriesCatalogueMatch>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                due.Add(ReadSeries(reader));
            }
            return due;
        }, cancellationToken);

    public Task<bool> HasWorkAsync(string libraryId, IReadOnlyCollection<string> sources, DateTime retryFailedBefore, DateTime retryNoneBefore, DateTime listsCheckedBefore,
        DateTime listOnlyBefore, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT EXISTS (
                    SELECT 1 FROM book_catalogue_match m JOIN book b ON b.id = m.book_id
                    WHERE b.library_id = $l AND b.deleted_date IS NULL AND m.series_id = b.series_id AND m.issue_id <> ''
                      AND {Asked("m.source")} AND (m.state = '{CatalogueMatchStates.Pending}' OR (m.state = '{CatalogueMatchStates.Failed}' AND m.checked_date < $failed)))
                OR EXISTS (
                    SELECT 1 FROM series_catalogue_match sc JOIN series s ON s.id = sc.series_id
                    JOIN book b ON b.series_id = sc.series_id JOIN book_metadata bm ON bm.book_id = b.id
                    WHERE s.library_id = $l AND s.deleted_date IS NULL AND {Asked("sc.source")} AND {NewBook})
                OR EXISTS (
                    SELECT 1 FROM series_catalogue_match sc JOIN series s ON s.id = sc.series_id
                    WHERE s.library_id = $l AND s.deleted_date IS NULL AND {Asked("sc.source")} AND NOT {HasIssueList})
                """);
            command.P("$l", libraryId).P("$sources", Sources(sources)).P("$failed", retryFailedBefore).P("$none", retryNoneBefore).P("$lists", listsCheckedBefore)
                .P("$listonly", listOnlyBefore);
            return command.ScalarLong() != 0;
        }, cancellationToken);

    public Task RecordLinedUpAsync(SeriesCatalogueMatch volume, IReadOnlyList<(string BookId, string Number, string? IssueId)> books, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var now = session.Now();
            foreach (var (bookId, number, issueId) in books)
            {
                // an admin's match or skip, and a match by number to the same volume that is not NONE, stay as they are
                var save = session.Command($"""
                    INSERT INTO book_catalogue_match (book_id, series_id, source, volume_id, issue_id, number, state, by_person, matched_date, checked_date)
                    SELECT id, series_id, $source, $volume, $issue, $number, $state, 0, $now, $now FROM book WHERE id = $b AND series_id = $s AND deleted_date IS NULL
                    ON CONFLICT (book_id) DO UPDATE SET series_id = excluded.series_id, source = excluded.source, volume_id = excluded.volume_id,
                        issue_id = excluded.issue_id, number = excluded.number, state = excluded.state, fields = '', record = NULL, by_person = 0,
                        matched_date = excluded.matched_date, checked_date = excluded.checked_date
                    WHERE book_catalogue_match.state = '{CatalogueMatchStates.None}' OR book_catalogue_match.series_id <> excluded.series_id
                       OR book_catalogue_match.volume_id <> excluded.volume_id OR book_catalogue_match.source <> excluded.source
                    """);
                save.P("$source", volume.Source).P("$volume", volume.VolumeId).P("$issue", issueId ?? "").P("$number", number)
                    .P("$state", issueId is null ? CatalogueMatchStates.None : CatalogueMatchStates.Pending).P("$now", now).P("$b", bookId).P("$s", volume.SeriesId);
                save.ExecuteNonQuery();
            }
            return true;
        }, cancellationToken);

    public Task MarkFailedAsync(string bookId, string issueId, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command($"UPDATE book_catalogue_match SET state = '{CatalogueMatchStates.Failed}', checked_date = $now WHERE book_id = $b AND issue_id = $i");
            command.P("$now", session.Now()).P("$b", bookId).P("$i", issueId);
            return command.ExecuteNonQuery();
        }, cancellationToken);

    public Task<List<string>?> ApplyAsync(string bookId, string issueId, IsbnMetadataInput input, string? record, string? isbn, string? placeholderTitle,
        CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var match = session.Command("SELECT 1 FROM book_catalogue_match WHERE book_id = $b AND issue_id = $i AND issue_id <> ''");
            match.P("$b", bookId).P("$i", issueId);
            if (match.ExecuteScalar() is null)
            {
                return null;
            }
            var now = session.Now();
            var isbnSet = false;
            if (isbn is not null)
            {
                // a collected edition's ISBN, as a catalogue match: a barcode or the OCR still replaces it
                var setIsbn = session.Command($"""
                    UPDATE book_metadata SET isbn = $isbn, isbn_source = '{IsbnSources.Matched}', last_modified_date = $now
                    WHERE book_id = $b AND isbn = '' AND isbn_lock = 0
                    """);
                setIsbn.P("$isbn", isbn).P("$now", now).P("$b", bookId);
                isbnSet = setIsbn.ExecuteNonQuery() > 0;
            }
            if (IsbnLookupRepository.Fill(session, bookId, null, input, placeholderTitle) is not { } filled)
            {
                return null;
            }
            if (isbnSet)
            {
                filled.Add(IsbnLookupFields.Isbn);
                var touch = session.Command("UPDATE book SET last_modified_date = $now WHERE id = $b");
                touch.P("$now", now).P("$b", bookId);
                touch.ExecuteNonQuery();
                Writes.Log(session, ChangeKind.Book, bookId);
                Writes.IndexBook(session, bookId);
            }
            var save = session.Command($"""
                UPDATE book_catalogue_match SET state = '{CatalogueMatchStates.Applied}', fields = $f, record = $r, checked_date = $now
                WHERE book_id = $b AND issue_id = $i
                """);
            save.P("$f", string.Join(',', filled)).P("$r", record).P("$now", now).P("$b", bookId).P("$i", issueId);
            save.ExecuteNonQuery();
            return filled;
        }, cancellationToken);
}
