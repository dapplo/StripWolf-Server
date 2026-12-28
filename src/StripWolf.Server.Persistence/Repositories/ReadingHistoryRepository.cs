using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// What the users read and when (table <c>reading_history</c>; docs/stripwolf-api.md, "Reading history"). An entry is written with the
/// read progress (<see cref="Record"/>): the changes of a book with less than <see cref="Pause"/> between them are one entry.
/// </summary>
public sealed class ReadingHistoryRepository(Database database) : IReadingHistoryRepository
{
    /// <summary>Reading on after a longer pause than this is a new entry</summary>
    internal static readonly TimeSpan Pause = TimeSpan.FromHours(3);

    /// <summary>What the user read and when, newest first</summary>
    public Task<ResultPage<ReadingHistoryEntry>> ListAsync(string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var from = $"""
                FROM reading_history h JOIN book b ON b.id = h.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
                WHERE h.user_id = {p.Add(userId)} AND b.deleted_date IS NULL AND {AccessSql.Books(access, p)}
                """;
            using var count = session.NewCommand("SELECT COUNT(*) " + from);
            p.ApplyTo(count);
            var total = count.ScalarLong();
            using var command = session.NewCommand($"""
                SELECT h.id, h.book_id, h.started_date, h.ended_date, h.from_page, h.to_page, h.completed {from}
                ORDER BY h.ended_date DESC, h.id DESC LIMIT {p.Add(page.Size)} OFFSET {p.Add((long)page.Page * page.Size)}
                """);
            p.ApplyTo(command);
            var rows = new List<(string Id, string Book, DateTime Started, DateTime Ended, int From, int To, bool Completed)>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    rows.Add((reader.GetString(0), reader.GetString(1), reader.Time(2), reader.Time(3), reader.GetInt32(4), reader.GetInt32(5), reader.Bool(6)));
                }
            }
            var books = BookRepository.GetMany(session, [.. rows.Select(row => row.Book).Distinct(StringComparer.Ordinal)], userId, access).ToDictionary(book => book.Id, StringComparer.Ordinal);
            var content = rows.Where(row => books.ContainsKey(row.Book))
                .Select(row => new ReadingHistoryEntry(row.Id, books[row.Book], row.Started, row.Ended, row.From, row.To, row.Completed)).ToList();
            return ResultPage.Create<ReadingHistoryEntry>(content, page.Page, page.Size, total, true);
        }, cancellationToken);
    }

    /// <summary>Removes one entry of the user, or all of them with <paramref name="id"/> null; returns how many. Read progress stays.</summary>
    public Task<int> DeleteAsync(string userId, string? id, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM reading_history WHERE user_id = $u AND ($id IS NULL OR id = $id)");
            command.P("$u", userId).P("$id", id);
            return command.ExecuteNonQuery();
        }, cancellationToken);
    }

    /// <summary>
    /// The user's progress in a book moved from <paramref name="fromPage"/> to <paramref name="toPage"/>. Goes on with the entry of a
    /// moment ago, else begins one, unless the book was marked as read by hand (<paramref name="byHand"/>), which is no reading.
    /// </summary>
    internal static void Record(DbSession session, string userId, string bookId, int fromPage, int toPage, bool completed, DateTime timestamp, bool byHand)
    {
        var extend = session.Command("""
            UPDATE reading_history SET ended_date = $t, to_page = $to, completed = MAX(completed, $completed)
            WHERE id = (SELECT id FROM reading_history WHERE user_id = $u AND book_id = $b ORDER BY ended_date DESC LIMIT 1)
              AND ended_date <= $t AND ended_date >= $since
            """);
        extend.P("$u", userId).P("$b", bookId).P("$to", toPage).P("$completed", completed).P("$t", timestamp).P("$since", timestamp - Pause);
        if (extend.ExecuteNonQuery() > 0 || byHand)
        {
            return;
        }
        var insert = session.Command("""
            INSERT INTO reading_history (id, user_id, book_id, started_date, ended_date, from_page, to_page, completed)
            VALUES ($id, $u, $b, $t, $t, $from, $to, $completed)
            """);
        insert.P("$id", Tsid.New()).P("$u", userId).P("$b", bookId).P("$t", timestamp).P("$from", fromPage).P("$to", toPage).P("$completed", completed);
        insert.ExecuteNonQuery();
    }
}
