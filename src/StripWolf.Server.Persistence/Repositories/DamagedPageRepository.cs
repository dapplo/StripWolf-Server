using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The pages whose bytes turned out to be damaged when they were read (table <c>damaged_page</c>; docs/architecture.md, "Damaged pages")
/// </summary>
public sealed class DamagedPageRepository(Database database) : IDamagedPageRepository
{
    private const int MaxReasonLength = 500;

    public Task<bool> AnyAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT EXISTS (SELECT 1 FROM damaged_page WHERE book_id = $b)");
            command.P("$b", bookId);
            return command.ScalarLong() == 1;
        }, cancellationToken);
    }

    public Task RecordAsync(string bookId, DamagedPage page, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            Insert(session, bookId, page);
            return true;
        }, cancellationToken);
    }

    public Task ReplaceAsync(string bookId, IReadOnlyCollection<DamagedPage> pages, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var delete = session.Command("DELETE FROM damaged_page WHERE book_id = $b");
            delete.P("$b", bookId);
            delete.ExecuteNonQuery();
            foreach (var page in pages)
            {
                Insert(session, bookId, page);
            }
            return true;
        }, cancellationToken);
    }

    // from the book table: a book deleted while its page was read has nothing to record
    private static void Insert(DbSession session, string bookId, DamagedPage page)
    {
        var insert = session.Command("""
            INSERT INTO damaged_page (book_id, number, reason, found_date) SELECT id, $n, $r, $now FROM book WHERE id = $b
            ON CONFLICT (book_id, number) DO NOTHING
            """);
        insert.P("$b", bookId).P("$n", page.Number).P("$now", session.Now())
            .P("$r", page.Reason.Length > MaxReasonLength ? page.Reason[..MaxReasonLength] : page.Reason);
        insert.ExecuteNonQuery();
    }
}
