using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// What the users still want to read and which series they set aside (docs/stripwolf-api.md, "Want to read and set aside"). A mark that
/// was taken away stays as a row without a date, so an older change a device made offline does not bring it back.
/// </summary>
public sealed class ReadingMarkRepository(Database database) : IReadingMarkRepository
{
    /// <summary>The marks the user has now, newest first (those that ended by reading are left out)</summary>
    public Task<IReadOnlyList<ReadingMark>> ListAsync(string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync<IReadOnlyList<ReadingMark>>(session =>
        {
            var p = new SqlParams();
            var user = p.Add(userId);
            using var command = session.NewCommand($"""
                SELECT 0, m.series_id, NULL, m.set_date {ReadingMarkSql.FromSeries}
                WHERE m.user_id = {user} AND {ReadingMarkSql.ActiveSeries(ReadingMarkKind.WantToRead)} AND {AccessSql.Series(access, p)}
                UNION ALL
                SELECT 1, m.series_id, NULL, m.set_date {ReadingMarkSql.FromSeries}
                WHERE m.user_id = {user} AND {ReadingMarkSql.ActiveSeries(ReadingMarkKind.SetAside)} AND {AccessSql.Series(access, p)}
                UNION ALL
                SELECT 0, NULL, m.book_id, m.set_date {ReadingMarkSql.FromBooks}
                WHERE m.user_id = {user} AND {ReadingMarkSql.ActiveBook} AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}
                ORDER BY 4 DESC
                """);
            p.ApplyTo(command);
            var marks = new List<ReadingMark>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                marks.Add(new ReadingMark(reader.Bool(0) ? ReadingMarkKind.SetAside : ReadingMarkKind.WantToRead, reader.StrOrNull(1), reader.StrOrNull(2), reader.Time(3)));
            }
            return marks;
        }, cancellationToken);
    }

    /// <summary>The books and series the user wants to read, the one marked last first. <paramref name="libraryIds"/> narrows to some libraries.</summary>
    public Task<ResultPage<WantToReadEntry>> WantToReadAsync(string userId, LibraryAccess access, PageRequest page, IReadOnlyCollection<string>? libraryIds = null, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var user = p.Add(userId);
            var scoped = access.Narrow(libraryIds);
            var wanted = $"""
                WITH wanted AS (
                    SELECT m.series_id AS id, 1 AS is_series, m.set_date AS added {ReadingMarkSql.FromSeries}
                    WHERE m.user_id = {user} AND s.deleted_date IS NULL AND {ReadingMarkSql.ActiveSeries(ReadingMarkKind.WantToRead)} AND {AccessSql.Series(scoped, p)}
                    UNION ALL
                    SELECT m.book_id, 0, m.set_date {ReadingMarkSql.FromBooks}
                    WHERE m.user_id = {user} AND b.deleted_date IS NULL AND {ReadingMarkSql.ActiveBook} AND {AccessSql.Books(scoped, p)} AND {SupersedeSql.ListedFor(scoped, p)}
                )
                """;
            using var count = session.NewCommand(wanted + " SELECT COUNT(*) FROM wanted");
            p.ApplyTo(count);
            var total = count.ScalarLong();
            using var command = session.NewCommand($"{wanted} SELECT id, is_series, added FROM wanted ORDER BY added DESC, id LIMIT {p.Add(page.Size)} OFFSET {p.Add((long)page.Page * page.Size)}");
            p.ApplyTo(command);
            var rows = new List<(string Id, bool IsSeries, DateTime Added)>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    rows.Add((reader.GetString(0), reader.Bool(1), reader.Time(2)));
                }
            }
            var series = SeriesRepository.GetMany(session, [.. rows.Where(row => row.IsSeries).Select(row => row.Id)], userId, scoped).ToDictionary(one => one.Id, StringComparer.Ordinal);
            var books = BookRepository.GetMany(session, [.. rows.Where(row => !row.IsSeries).Select(row => row.Id)], userId, scoped).ToDictionary(book => book.Id, StringComparer.Ordinal);
            var content = rows.Select(row => row.IsSeries
                ? new WantToReadEntry(null, series.GetValueOrDefault(row.Id), row.Added)
                : new WantToReadEntry(books.GetValueOrDefault(row.Id), null, row.Added)).ToList();
            return ResultPage.Create<WantToReadEntry>(content, page.Page, page.Size, total, true);
        }, cancellationToken);
    }

    /// <summary>
    /// Applies changes in one transaction and in order; each wins only when its timestamp is not older than the stored change of that
    /// mark (last writer wins). Results are in request order.
    /// </summary>
    public Task<IReadOnlyList<ReadingMarkOutcome>> ApplyAsync(string userId, IReadOnlyList<ReadingMarkChange> changes, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync<IReadOnlyList<ReadingMarkOutcome>>(session => [.. changes.Select(change => Apply(session, userId, change, access))], cancellationToken);
    }

    private static ReadingMarkOutcome Apply(DbSession session, string userId, ReadingMarkChange change, LibraryAccess access)
    {
        var (table, column, id) = change.SeriesId is { } series ? ("reading_mark_series", "series_id", series) : ("reading_mark_book", "book_id", change.BookId!);
        var p = new SqlParams();
        using var visible = session.NewCommand(change.SeriesId is not null
            ? $"SELECT 1 FROM series s JOIN series_metadata sm ON sm.series_id = s.id WHERE s.id = {p.Add(id)} AND {AccessSql.Series(access, p)}"
            : $"SELECT 1 FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id WHERE b.id = {p.Add(id)} AND {AccessSql.Books(access, p)}");
        p.ApplyTo(visible);
        if (visible.ExecuteScalar() is null)
        {
            return ReadingMarkOutcome.NotFound;
        }
        var upsert = session.Command($"""
            INSERT INTO {table} (user_id, {column}, mark, set_date, changed_date) VALUES ($u, $id, $mark, $set, $t)
            ON CONFLICT (user_id, {column}, mark) DO UPDATE SET set_date = excluded.set_date, changed_date = excluded.changed_date
            WHERE changed_date <= excluded.changed_date
            """);
        var timestamp = Db.Ts(change.Timestamp);
        upsert.P("$u", userId).P("$id", id).P("$mark", ReadingMarkSql.Name(change.Kind)).P("$set", change.Set ? timestamp : null).P("$t", timestamp);
        return upsert.ExecuteNonQuery() > 0 ? ReadingMarkOutcome.Applied : ReadingMarkOutcome.Stale;
    }
}
