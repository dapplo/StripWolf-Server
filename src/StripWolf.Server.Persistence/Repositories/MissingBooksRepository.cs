using System.Globalization;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Missing books (docs/missing-books.md): the numbers of the series, an admin's decisions about them (<c>missing_choice</c>) and what the
/// remote servers have of them (<c>missing_remote_check</c>, <c>missing_remote_book</c>). The gaps themselves are never stored.
/// </summary>
public sealed class MissingBooksRepository(Database database) : IMissingBooksRepository
{
    public Task<List<SeriesNumbers>> SeriesAsync(string? libraryId, LibraryAccess access, CancellationToken cancellationToken = default) =>
        SeriesAsync(libraryId, null, access, cancellationToken);

    public async Task<SeriesNumbers?> OneSeriesAsync(string seriesId, LibraryAccess access, CancellationToken cancellationToken = default) =>
        (await SeriesAsync(null, seriesId, access, cancellationToken)).FirstOrDefault();

    private Task<List<SeriesNumbers>> SeriesAsync(string? libraryId, string? seriesId, LibraryAccess access, CancellationToken cancellationToken) =>
        database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var visible = AccessSql.Predicate(access, p, "s.library_id", "s.id", "sm");
            // spelled out only when set, so one series is found by its key
            var one = seriesId is null ? "" : "AND s.id = $series";
            // the metadata number is the position in the series unless it came from the file (ComicInfo) or an edit
            var command = session.Command($"""
                SELECT s.id, s.library_id, sm.title, s.name, s.book_count, CASE WHEN m.number_source = 1 OR m.number_lock = 1 THEN m.number ELSE b.file_number END
                FROM series s
                JOIN series_metadata sm ON sm.series_id = s.id
                JOIN book b ON b.series_id = s.id
                JOIN book_metadata m ON m.book_id = b.id
                WHERE s.oneshot = 0 AND s.deleted_date IS NULL AND b.deleted_date IS NULL AND {SupersedeSql.Counted("b")}
                  AND ($library IS NULL OR s.library_id = $library) {one} AND {visible}
                ORDER BY sm.title_sort COLLATE NOCASE, s.id
                """);
            command.P("$library", libraryId);
            if (seriesId is not null)
            {
                command.P("$series", seriesId);
            }
            p.ApplyTo(command);
            var list = new List<SeriesNumbers>();
            var numbers = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                if (list.Count == 0 || list[^1].SeriesId != id)
                {
                    numbers = [];
                    list.Add(new SeriesNumbers(id, reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4), numbers));
                }
                if (reader.StrOrNull(5) is { Length: > 0 } number)
                {
                    numbers.Add(number);
                }
            }
            return list;
        }, cancellationToken);

    public Task<Dictionary<string, MissingChoice>> ChoicesAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var choices = new Dictionary<string, MissingChoice>(StringComparer.Ordinal);
            using var reader = session.Command("SELECT series_id, complete, ignored FROM missing_choice").ExecuteReader();
            while (reader.Read())
            {
                choices[reader.GetString(0)] = new MissingChoice(reader.Bool(1), Numbers(reader.GetString(2)));
            }
            return choices;
        }, cancellationToken);

    public Task SaveChoiceAsync(string seriesId, MissingChoice choice, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var empty = !choice.Complete && choice.Ignored.Count == 0;
            var command = session.Command(empty
                ? "DELETE FROM missing_choice WHERE series_id = $s"
                : """
                    INSERT INTO missing_choice (series_id, complete, ignored) SELECT id, $c, $i FROM series WHERE id = $s
                    ON CONFLICT (series_id) DO UPDATE SET complete = excluded.complete, ignored = excluded.ignored
                    """);
            command.P("$s", seriesId);
            if (!empty)
            {
                command.P("$c", choice.Complete).P("$i", Text(choice.Ignored));
            }
            command.ExecuteNonQuery();
            return true;
        }, cancellationToken);

    public Task<List<MissingRemoteCheck>> ChecksAsync(string? seriesId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var checks = new List<MissingRemoteCheck>();
            var command = session.Command("SELECT series_id, remote_id, checked_date, numbers, error FROM missing_remote_check" + (seriesId is null ? "" : " WHERE series_id = $s"));
            if (seriesId is not null)
            {
                command.P("$s", seriesId);
            }
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                checks.Add(new MissingRemoteCheck(reader.GetString(0), reader.GetString(1), reader.Time(2), Numbers(reader.GetString(3)), reader.StrOrNull(4)));
            }
            return checks;
        }, cancellationToken);

    public Task SaveCheckAsync(MissingRemoteCheck check, IReadOnlyList<MissingRemoteBook> books, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("""
                INSERT INTO missing_remote_check (series_id, remote_id, checked_date, numbers, error)
                SELECT s.id, r.id, $date, $numbers, $error FROM series s, sync_remote r WHERE s.id = $s AND r.id = $r
                ON CONFLICT (series_id, remote_id) DO UPDATE SET checked_date = excluded.checked_date, numbers = excluded.numbers, error = excluded.error
                """);
            command.P("$s", check.SeriesId).P("$r", check.RemoteId).P("$date", check.CheckedDate).P("$numbers", Text(check.Numbers)).P("$error", check.Error);
            if (command.ExecuteNonQuery() == 0 || check.Error is not null)
            {
                return true;
            }
            var delete = session.Command("DELETE FROM missing_remote_book WHERE series_id = $s AND remote_id = $r");
            delete.P("$s", check.SeriesId).P("$r", check.RemoteId);
            delete.ExecuteNonQuery();
            foreach (var book in books)
            {
                var insert = session.Command("""
                    INSERT OR REPLACE INTO missing_remote_book (series_id, remote_id, remote_book_id, remote_series_id, number, title, file_name, size, remote_library)
                    VALUES ($s, $r, $b, $rs, $n, $t, $f, $size, $l)
                    """);
                insert.P("$s", check.SeriesId).P("$r", check.RemoteId).P("$b", book.BookId).P("$rs", book.RemoteSeriesId).P("$n", book.Number)
                    .P("$t", book.Title).P("$f", book.FileName).P("$size", book.Size).P("$l", book.RemoteLibrary);
                insert.ExecuteNonQuery();
            }
            return true;
        }, cancellationToken);

    public Task<List<MissingRemoteBook>> BooksAsync(string? seriesId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT m.series_id, m.remote_id, m.remote_book_id, m.remote_series_id, m.number, m.title, m.file_name, m.size, i.state, i.error, m.remote_library
                FROM missing_remote_book m
                LEFT JOIN remote_import i ON i.id = (SELECT max(x.id) FROM remote_import x WHERE x.remote_id = m.remote_id AND x.remote_book_id = m.remote_book_id)
                WHERE ($s IS NULL OR m.series_id = $s)
                ORDER BY m.series_id, m.number, m.remote_id, m.file_name
                """);
            command.P("$s", seriesId);
            var books = new List<MissingRemoteBook>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                books.Add(new MissingRemoteBook(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4), reader.GetString(5),
                    reader.GetString(6), reader.GetInt64(7), reader.StrOrNull(8), reader.StrOrNull(9), reader.GetString(10)));
            }
            return books;
        }, cancellationToken);

    private static string Text(IEnumerable<int> numbers) => string.Join(',', numbers.Select(number => number.ToString(CultureInfo.InvariantCulture)));

    private static List<int> Numbers(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(number => int.Parse(number, NumberStyles.None, CultureInfo.InvariantCulture)).ToList();
}
