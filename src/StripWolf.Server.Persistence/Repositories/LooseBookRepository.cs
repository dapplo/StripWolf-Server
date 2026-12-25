using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>Loose books (one-shots in a library's root or one-shots folder) and the books put in another series (<c>loose_book_join</c>, docs/loose-books.md)</summary>
public sealed class LooseBookRepository(Database database) : ILooseBookRepository
{
    /// <summary>A loose book <c>b</c> of the series <c>s</c>: a one-shot that is not deleted, ignored or superseded</summary>
    private static readonly string Loose = $"s.oneshot = 1 AND b.deleted_date IS NULL AND s.deleted_date IS NULL AND {SupersedeSql.Counted("b")}";

    public Task<Dictionary<string, string>> JoinsAsync(string libraryId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("SELECT book_url, series_url FROM loose_book_join WHERE library_id = $l");
            command.P("$l", libraryId);
            var joins = new Dictionary<string, string>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                joins[reader.GetString(0)] = reader.GetString(1);
            }
            return joins;
        }, cancellationToken);

    public Task<List<LooseBookJoin>> ListJoinsAsync(string libraryId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT j.library_id, j.book_url, j.series_url, b.id, b.name, s.id, sm.title, j.joined_date
                FROM loose_book_join j
                LEFT JOIN book b ON b.library_id = j.library_id AND b.url = j.book_url AND b.deleted_date IS NULL
                LEFT JOIN series s ON s.library_id = j.library_id AND s.url = j.series_url AND s.deleted_date IS NULL
                LEFT JOIN series_metadata sm ON sm.series_id = s.id
                WHERE j.library_id = $l
                ORDER BY j.joined_date DESC, j.book_url
                """);
            command.P("$l", libraryId);
            var list = new List<LooseBookJoin>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new LooseBookJoin(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.StrOrNull(3), reader.StrOrNull(4),
                    reader.StrOrNull(5), reader.StrOrNull(6), reader.Time(7)));
            }
            return list;
        }, cancellationToken);

    public Task<List<LooseBook>> ListLooseAsync(string libraryId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            // the number of the file's metadata (ComicInfo) or an edit; the position number of a one-shot (always 1) says nothing
            var command = session.Command($"""
                SELECT b.id, b.series_id, b.library_id, b.url, b.name, b.file_hash, ci.series,
                    CASE WHEN m.number_source = 1 OR m.number_lock = 1 THEN NULLIF(m.number, '') END,
                    CASE WHEN m.title_lock = 1 THEN m.title END, m.isbn
                FROM book b
                JOIN series s ON s.id = b.series_id
                JOIN book_metadata m ON m.book_id = b.id
                LEFT JOIN book_comicinfo ci ON ci.book_id = b.id
                WHERE b.library_id = $l AND {Loose}
                ORDER BY b.name COLLATE NOCASE, b.id
                """);
            command.P("$l", libraryId);
            var list = new List<LooseBook>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new LooseBook(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                    reader.StrOrNull(6), reader.StrOrNull(7), reader.StrOrNull(8), reader.GetString(9)));
            }
            return list;
        }, cancellationToken);

    public Task<Dictionary<string, int>> CountLooseAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT b.library_id, COUNT(*) FROM series s JOIN book b ON b.series_id = s.id WHERE {Loose} GROUP BY b.library_id");
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                counts[reader.GetString(0)] = reader.GetInt32(1);
            }
            return counts;
        }, cancellationToken);

    /// <summary>
    /// The books of a series with one file hash (<c>$v</c>). Asked once per loose book, so it must start from the few books with that
    /// hash: the index only holds books that have one, which SQLite can use only when the query says so too (a parameter does not),
    /// and the <c>+</c> keeps it from walking all books of the library instead.
    /// </summary>
    private static readonly string TwinByHash = Twin("book b", "b.file_hash = $v AND b.file_hash <> ''");

    /// <summary>The books of a series with one ISBN (<c>$v</c>), found through the ISBN index (see <see cref="TwinByHash"/>)</summary>
    private static readonly string TwinByIsbn = Twin("book_metadata m CROSS JOIN book b ON b.id = m.book_id", "m.isbn = $v AND m.isbn <> ''");

    private static string Twin(string books, string same) => $"""
        SELECT b.id, b.name, s.id, sm.title
        FROM {books}
        CROSS JOIN series s ON s.id = b.series_id
        JOIN series_metadata sm ON sm.series_id = s.id
        WHERE {same} AND +b.library_id = $l AND b.id <> $b AND b.deleted_date IS NULL AND s.oneshot = 0 AND s.deleted_date IS NULL
        ORDER BY b.id
        LIMIT 1
        """;

    public Task<LooseBookTwin?> FindTwinAsync(string libraryId, string bookId, string hash, string isbn, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            foreach (var (sql, value, reason) in new[] { (TwinByHash, hash, ImportReasons.SameFile), (TwinByIsbn, isbn, ImportReasons.SameIsbn) })
            {
                if (value.Length == 0)
                {
                    continue;
                }
                var command = session.Command(sql);
                command.P("$l", libraryId).P("$v", value).P("$b", bookId);
                using var reader = command.ExecuteReader();
                if (reader.Read())
                {
                    return new LooseBookTwin(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reason);
                }
            }
            return (LooseBookTwin?)null;
        }, cancellationToken);

    public Task AddJoinAsync(string libraryId, string bookUrl, string seriesUrl, string? userId, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("""
                INSERT INTO loose_book_join (library_id, book_url, series_url, joined_by, joined_date) VALUES ($l, $b, $s, $u, $now)
                ON CONFLICT (library_id, book_url) DO UPDATE SET series_url = excluded.series_url, joined_by = excluded.joined_by, joined_date = excluded.joined_date
                """);
            command.P("$l", libraryId).P("$b", bookUrl).P("$s", seriesUrl).P("$u", userId).P("$now", session.Now());
            command.ExecuteNonQuery();
            return true;
        }, cancellationToken);

    public Task RenameJoinAsync(string libraryId, string bookUrl, string newBookUrl, string newSeriesUrl, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("UPDATE OR REPLACE loose_book_join SET book_url = $nb, series_url = $ns WHERE library_id = $l AND book_url = $b");
            command.P("$l", libraryId).P("$b", bookUrl).P("$nb", newBookUrl).P("$ns", newSeriesUrl);
            return command.ExecuteNonQuery();
        }, cancellationToken);

    public Task<bool> RemoveJoinAsync(string libraryId, string bookUrl, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM loose_book_join WHERE library_id = $l AND book_url = $b");
            command.P("$l", libraryId).P("$b", bookUrl);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);
}
