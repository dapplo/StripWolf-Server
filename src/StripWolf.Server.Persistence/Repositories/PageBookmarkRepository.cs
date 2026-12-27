using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The users' own bookmarks on pages (table <c>page_bookmark</c>; docs/stripwolf-api.md, "Page bookmarks"). Every change is in the
/// change log per user and book, so the user's other devices get the book's list with their next sync.
/// </summary>
public sealed class PageBookmarkRepository(Database database) : IPageBookmarkRepository
{
    /// <summary>The user's bookmarks of a book in page order, null when the book is not accessible</summary>
    public Task<IReadOnlyList<PageBookmark>?> ListAsync(string userId, string bookId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => PageCount(session, bookId, access) is null ? null : Of(session, userId, bookId), cancellationToken);
    }

    /// <summary>The books with bookmarks of the user, the one bookmarked last first, each with its bookmarks</summary>
    public Task<ResultPage<BookmarkedBook>> ListBooksAsync(string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var from = $"""
                FROM page_bookmark pb JOIN book b ON b.id = pb.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
                WHERE pb.user_id = {p.Add(userId)} AND pb.deleted = 0 AND b.deleted_date IS NULL AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}
                """;
            using var count = session.NewCommand("SELECT COUNT(DISTINCT pb.book_id) " + from);
            p.ApplyTo(count);
            var total = count.ScalarLong();
            var ids = new List<string>();
            using var command = session.NewCommand(
                $"SELECT pb.book_id {from} GROUP BY pb.book_id ORDER BY MAX(pb.last_modified_date) DESC, pb.book_id LIMIT {p.Add(page.Size)} OFFSET {p.Add((long)page.Page * page.Size)}");
            p.ApplyTo(command);
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    ids.Add(reader.GetString(0));
                }
            }
            var books = BookRepository.GetMany(session, ids, userId, access).ToDictionary(book => book.Id, StringComparer.Ordinal);
            var content = ids.Where(books.ContainsKey).Select(id => new BookmarkedBook(books[id], Of(session, userId, id))).ToList();
            return ResultPage.Create<BookmarkedBook>(content, page.Page, page.Size, total, true);
        }, cancellationToken);
    }

    /// <summary>
    /// Applies changes in one transaction and in order; each wins only when its timestamp is not older than the stored change of that
    /// page (last writer wins). Results are in request order.
    /// </summary>
    public Task<IReadOnlyList<PageBookmarkResult>> ApplyAsync(string userId, IReadOnlyList<PageBookmarkChange> changes, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync<IReadOnlyList<PageBookmarkResult>>(session =>
        {
            var results = new List<PageBookmarkResult>(changes.Count);
            var changed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var change in changes)
            {
                results.Add(Apply(session, userId, change, access, changed));
            }
            foreach (var bookId in changed)
            {
                Writes.Log(session, ChangeKind.Bookmarks, bookId, userId);
            }
            return results;
        }, cancellationToken);
    }

    private static PageBookmarkResult Apply(DbSession session, string userId, PageBookmarkChange change, LibraryAccess access, HashSet<string> changed)
    {
        PageBookmarkResult Result(PageBookmarkOutcome outcome, PageBookmark? current) => new(change.BookId, change.Page, outcome, current);

        if (PageCount(session, change.BookId, access) is not { } pageCount)
        {
            return Result(PageBookmarkOutcome.NotFound, null);
        }
        var stored = session.Command("SELECT page, note, created_date, last_modified_date, deleted FROM page_bookmark WHERE user_id = $u AND book_id = $b AND page = $p");
        stored.P("$u", userId).P("$b", change.BookId).P("$p", change.Page);
        PageBookmark? current = null;
        DateTime? modified = null;
        using (var reader = stored.ExecuteReader())
        {
            if (reader.Read())
            {
                modified = reader.Time(3);
                current = reader.Bool(4) ? null : Read(reader);
            }
        }
        var timestamp = Db.ParseTs(Db.Ts(change.Timestamp));
        if (modified > timestamp)
        {
            return Result(PageBookmarkOutcome.Stale, current);
        }
        // removing works for any page: the file may have been replaced by one with fewer pages
        if (!change.Deleted && (change.Page < 1 || change.Page > pageCount))
        {
            return Result(PageBookmarkOutcome.Invalid, current);
        }
        var upsert = session.Command("""
            INSERT INTO page_bookmark (user_id, book_id, page, note, deleted, created_date, last_modified_date)
            VALUES ($u, $b, $p, $note, $deleted, $created, $t)
            ON CONFLICT (user_id, book_id, page) DO UPDATE SET note = excluded.note, deleted = excluded.deleted,
                created_date = excluded.created_date, last_modified_date = excluded.last_modified_date
            """);
        var result = change.Deleted ? null : new PageBookmark(change.Page, change.Note ?? current?.Note ?? "", current?.Created ?? timestamp, timestamp);
        upsert.P("$u", userId).P("$b", change.BookId).P("$p", change.Page).P("$note", result?.Note ?? "").P("$deleted", change.Deleted)
            .P("$created", result?.Created ?? timestamp).P("$t", timestamp);
        upsert.ExecuteNonQuery();
        if (result is not null || current is not null)
        {
            changed.Add(change.BookId);
        }
        return Result(PageBookmarkOutcome.Applied, result);
    }

    /// <summary>The bookmarks move along when a file replaces a book: those on pages the new file has</summary>
    internal static void Carry(DbSession session, string fromBookId, string toBookId, int pageCount)
    {
        var command = session.Command("""
            INSERT INTO page_bookmark (user_id, book_id, page, note, deleted, created_date, last_modified_date)
            SELECT user_id, $to, page, note, 0, created_date, last_modified_date FROM page_bookmark
            WHERE book_id = $from AND deleted = 0 AND page <= $pages
            ON CONFLICT (user_id, book_id, page) DO NOTHING
            RETURNING user_id
            """);
        command.P("$from", fromBookId).P("$to", toBookId).P("$pages", pageCount);
        var users = new HashSet<string>(StringComparer.Ordinal);
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                users.Add(reader.GetString(0));
            }
        }
        foreach (var user in users)
        {
            Writes.Log(session, ChangeKind.Bookmarks, toBookId, user);
        }
    }

    /// <summary>The user's whole bookmark list of each book (empty when there are none left)</summary>
    internal static List<SyncBookmarks> OfBooks(DbSession session, string userId, IReadOnlyList<string> bookIds) =>
        bookIds.Select(id => new SyncBookmarks(id, Of(session, userId, id))).ToList();

    /// <summary>Of these books, those the caller sees, in the same order</summary>
    internal static List<string> Visible(DbSession session, List<string> bookIds, LibraryAccess access)
    {
        if (bookIds.Count == 0)
        {
            return bookIds;
        }
        var p = new SqlParams();
        using var command = session.NewCommand($"""
            SELECT b.id FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE b.id IN (SELECT value FROM json_each({p.Add(Db.JsonArray(bookIds))})) AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}
            """);
        p.ApplyTo(command);
        var visible = new HashSet<string>(StringComparer.Ordinal);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            visible.Add(reader.GetString(0));
        }
        return bookIds.Where(visible.Contains).ToList();
    }

    private static IReadOnlyList<PageBookmark> Of(DbSession session, string userId, string bookId)
    {
        var command = session.Command("SELECT page, note, created_date, last_modified_date FROM page_bookmark WHERE user_id = $u AND book_id = $b AND deleted = 0 ORDER BY page");
        command.P("$u", userId).P("$b", bookId);
        var list = new List<PageBookmark>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(Read(reader));
        }
        return list;
    }

    private static PageBookmark Read(Microsoft.Data.Sqlite.SqliteDataReader reader) => new(reader.GetInt32(0), reader.GetString(1), reader.Time(2), reader.Time(3));

    /// <summary>The number of pages of a book, null when the caller does not see it</summary>
    private static int? PageCount(DbSession session, string bookId, LibraryAccess access)
    {
        var p = new SqlParams();
        using var command = session.NewCommand($"""
            SELECT md.page_count FROM book b JOIN media md ON md.book_id = b.id JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE b.id = {p.Add(bookId)} AND {AccessSql.Books(access, p)}
            """);
        p.ApplyTo(command);
        return command.ExecuteScalar() is long pages ? (int)pages : null;
    }
}
