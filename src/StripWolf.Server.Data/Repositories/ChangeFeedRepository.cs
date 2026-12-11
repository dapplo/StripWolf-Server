using Microsoft.Data.Sqlite;
using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>What a <see cref="FeedChange"/> is about</summary>
public enum ChangeFeedKind
{
    Series,
    Book,

    /// <summary>A user's read progress of a book (<see cref="FeedChange.EntityId"/> is the book)</summary>
    ReadProgress,

    /// <summary>A user's read progress of a series changed (a series row of the change log with a user)</summary>
    ReadProgressSeries,
    ReadList,
    Collection,

    /// <summary>A user's access changed (<see cref="FeedChange.EntityId"/> is the user)</summary>
    Access,
}

/// <summary>A member of a collection (a series) or read list (a book) with its library, for filtering by access</summary>
public readonly record struct FeedMember(string Id, string LibraryId);

/// <summary>
/// One entity that changed, coalesced over the rows of the change log that were read. <see cref="Deleted"/>: the entity is gone,
/// soft-deleted or (read progress) removed. <see cref="Added"/>: it was created after the previous batch.
/// </summary>
public sealed record FeedChange(ChangeFeedKind Kind, string EntityId, string? UserId, bool Deleted, bool Added, string? LibraryId, string? SeriesId)
{
    /// <summary>The series of a collection or the books of a read list (empty for every other kind and for deleted ones)</summary>
    public IReadOnlyList<FeedMember> Members { get; init; } = [];
}

/// <summary>The changes after a cursor and the cursor to continue from</summary>
public sealed record ChangeFeedBatch(IReadOnlyList<FeedChange> Changes, long Cursor, bool HasMore);

/// <summary>
/// Reads the change log (the table behind the StripWolf sync) as a feed for the server-sent events: the changes after a cursor,
/// coalesced per entity, with the library and series each belongs to, plus a visibility check for a <see cref="LibraryAccess"/>.
/// </summary>
public sealed class ChangeFeedRepository(Database database)
{
    /// <summary>The latest sequence number of the change log</summary>
    public Task<long> LatestAsync(CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => session.Command("SELECT COALESCE(MAX(seq), 0) FROM change_log").ScalarLong(), cancellationToken);
    }

    /// <summary>The changes after <paramref name="after"/>, at most <paramref name="maxRows"/> rows of the change log</summary>
    public Task<ChangeFeedBatch> ReadAsync(long after, int maxRows, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Read(session, after, Math.Max(1, maxRows)), cancellationToken);
    }

    private static ChangeFeedBatch Read(DbSession session, long after, int maxRows)
    {
        var max = session.Command("SELECT COALESCE(MAX(seq), 0) FROM change_log").ScalarLong();
        if (max <= after)
        {
            return new ChangeFeedBatch([], max < after ? max : after, false);
        }
        var upTo = Math.Min(max, after + maxRows);

        // "added": created after the last change that was already read; without one (an empty or pruned log) up to a second
        // before the first change read now, the time an entity is created in the transaction that logs it
        var sinceCommand = session.Command("SELECT created_date FROM change_log WHERE seq <= $a ORDER BY seq DESC LIMIT 1");
        sinceCommand.P("$a", after);
        var since = sinceCommand.ScalarString();
        if (since is null)
        {
            var first = session.Command("SELECT strftime('%Y-%m-%dT%H:%M:%fZ', created_date, '-1 second') FROM change_log WHERE seq > $a ORDER BY seq LIMIT 1");
            first.P("$a", after);
            since = first.ScalarString() ?? "";
        }

        var rows = new List<(string Kind, string Id, string? User, bool Deleted, string? Library)>();
        var command = session.Command("""
            SELECT kind, entity_id, user_id, MAX(seq), deleted, library_id FROM change_log
            WHERE seq > $a AND seq <= $b
            GROUP BY kind, entity_id, user_id
            ORDER BY 4
            """);
        command.P("$a", after).P("$b", upTo);
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add((reader.GetString(0), reader.GetString(1), reader.StrOrNull(2), reader.Bool(4), reader.StrOrNull(5)));
            }
        }

        var bookIds = new HashSet<string>(StringComparer.Ordinal);
        var seriesIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.Kind is ChangeKind.Book or ChangeKind.ReadProgress)
            {
                bookIds.Add(row.Id);
            }
            else if (row.Kind == ChangeKind.Series)
            {
                seriesIds.Add(row.Id);
            }
        }
        var books = Entities(session, "SELECT id, library_id, series_id, created_date > $s, deleted_date IS NOT NULL FROM book WHERE id IN (SELECT value FROM json_each($ids))", bookIds, since);
        var series = Entities(session, "SELECT id, library_id, NULL, created_date > $s, deleted_date IS NOT NULL FROM series WHERE id IN (SELECT value FROM json_each($ids))", seriesIds, since);

        var changes = new List<FeedChange>(rows.Count);
        foreach (var (kind, id, user, deleted, library) in rows)
        {
            switch (kind)
            {
                case ChangeKind.Book:
                    changes.Add(books.TryGetValue(id, out var book)
                        ? new FeedChange(ChangeFeedKind.Book, id, null, deleted || book.Deleted, book.Added && !deleted, book.Library, book.Series)
                        : new FeedChange(ChangeFeedKind.Book, id, null, true, false, library, null));
                    break;
                case ChangeKind.ReadProgress when user is not null:
                    books.TryGetValue(id, out var progressBook);
                    changes.Add(new FeedChange(ChangeFeedKind.ReadProgress, id, user, deleted, false, progressBook.Library ?? library, progressBook.Series));
                    break;
                case ChangeKind.Series when user is not null:
                    series.TryGetValue(id, out var progressSeries);
                    changes.Add(new FeedChange(ChangeFeedKind.ReadProgressSeries, id, user, deleted, false, progressSeries.Library ?? library, id));
                    break;
                case ChangeKind.Series:
                    changes.Add(series.TryGetValue(id, out var one)
                        ? new FeedChange(ChangeFeedKind.Series, id, null, deleted || one.Deleted, one.Added && !deleted, one.Library, id)
                        : new FeedChange(ChangeFeedKind.Series, id, null, true, false, library, id));
                    break;
                case ChangeKind.Collection:
                    changes.Add(List(session, ChangeFeedKind.Collection, id, deleted, since,
                        "SELECT created_date > $s FROM collection WHERE id = $id",
                        "SELECT cs.series_id, s.library_id FROM collection_series cs JOIN series s ON s.id = cs.series_id WHERE cs.collection_id = $id ORDER BY cs.number"));
                    break;
                case ChangeKind.ReadList:
                    changes.Add(List(session, ChangeFeedKind.ReadList, id, deleted, since,
                        "SELECT created_date > $s FROM readlist WHERE id = $id",
                        "SELECT rb.book_id, b.library_id FROM readlist_book rb JOIN book b ON b.id = rb.book_id WHERE rb.readlist_id = $id ORDER BY rb.number"));
                    break;
                case ChangeKind.Access:
                    changes.Add(new FeedChange(ChangeFeedKind.Access, id, id, false, false, null, null));
                    break;
            }
        }
        return new ChangeFeedBatch(changes, upTo, upTo < max);
    }

    private readonly record struct Entity(string? Library, string? Series, bool Added, bool Deleted);

    private static Dictionary<string, Entity> Entities(DbSession session, string sql, HashSet<string> ids, string since)
    {
        var result = new Dictionary<string, Entity>(StringComparer.Ordinal);
        if (ids.Count == 0)
        {
            return result;
        }
        var command = session.Command(sql);
        command.P("$ids", Db.JsonArray(ids)).P("$s", since);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result[reader.GetString(0)] = new Entity(reader.GetString(1), reader.StrOrNull(2), reader.Bool(3), reader.Bool(4));
        }
        return result;
    }

    private static FeedChange List(DbSession session, ChangeFeedKind kind, string id, bool deleted, string since, string createdSql, string membersSql)
    {
        var created = session.Command(createdSql);
        created.P("$id", id).P("$s", since);
        var value = created.ExecuteScalar();
        if (deleted || value is null or DBNull)
        {
            return new FeedChange(kind, id, null, true, false, null, null);
        }
        var members = new List<FeedMember>();
        var command = session.Command(membersSql);
        command.P("$id", id);
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                members.Add(new FeedMember(reader.GetString(0), reader.GetString(1)));
            }
        }
        return new FeedChange(kind, id, null, false, Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture) != 0, null, null) { Members = members };
    }

    /// <summary>
    /// Which of these series and books <paramref name="access"/> sees (libraries, content restrictions, ignored files), the same
    /// rules as every list. Deleted ones are not checked here: the caller decides by library.
    /// </summary>
    public Task<(HashSet<string> Series, HashSet<string> Books)> VisibleAsync(LibraryAccess access, IReadOnlyCollection<string> seriesIds,
        IReadOnlyCollection<string> bookIds, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var series = new HashSet<string>(StringComparer.Ordinal);
            var books = new HashSet<string>(StringComparer.Ordinal);
            if (seriesIds.Count > 0)
            {
                var sp = new SqlParams();
                var command = session.NewCommand($"""
                    SELECT s.id FROM series s JOIN series_metadata sm ON sm.series_id = s.id
                    WHERE s.id IN (SELECT value FROM json_each({sp.Add(Db.JsonArray(seriesIds))})) AND {AccessSql.Series(access, sp)}
                    """);
                sp.ApplyTo(command);
                ReadInto(command, series);
            }
            if (bookIds.Count > 0)
            {
                var sp = new SqlParams();
                var command = session.NewCommand($"""
                    SELECT b.id FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id
                    WHERE b.id IN (SELECT value FROM json_each({sp.Add(Db.JsonArray(bookIds))})) AND {AccessSql.Books(access, sp)}
                    """);
                sp.ApplyTo(command);
                ReadInto(command, books);
            }
            return (series, books);
        }, cancellationToken);
    }

    private static void ReadInto(SqliteCommand command, HashSet<string> ids)
    {
        using (command)
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
        }
    }
}
