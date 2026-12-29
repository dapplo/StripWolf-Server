using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>Per-user read progress. Every change updates the series counters and the change log.</summary>
public sealed class ReadProgressRepository(Database database) : IReadProgressRepository
{
    /// <summary>The user's progress on a book, null when unread or not accessible</summary>
    public Task<ReadProgress?> GetAsync(string userId, string bookId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Get(session, userId, bookId, access), cancellationToken);
    }

    /// <summary><c>PATCH /api/v1/books/{id}/read-progress</c> with Komga's rules (page in 1..pageCount; completed=true means the last page)</summary>
    public Task<ReadProgressResult> UpdateAsync(string userId, string bookId, ReadProgressUpdate update, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session => Update(session, userId, bookId, update, access), cancellationToken);
    }

    /// <summary><c>DELETE /api/v1/books/{id}/read-progress</c> (mark unread). false when the book is not accessible.</summary>
    public Task<bool> DeleteAsync(string userId, string bookId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session => Delete(session, userId, bookId, access, null) != ReadProgressOutcome.NotFound, cancellationToken);
    }

    /// <summary><c>POST /api/v1/series/{id}/read-progress</c>: every non-deleted book of the series becomes read. false when not accessible.</summary>
    public Task<bool> MarkSeriesReadAsync(string userId, string seriesId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            if (!SeriesAccessible(session, seriesId, access))
            {
                return false;
            }
            MarkRead(session, userId, seriesId);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// <c>PUT /api/stripwolf/v1/series/read-progress</c>: marks many series read or unread in one transaction; returns how many of
    /// them were accessible (the others are skipped)
    /// </summary>
    public Task<int> MarkSeriesManyAsync(string userId, IReadOnlyList<string> seriesIds, bool completed, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        var ids = seriesIds.Distinct(StringComparer.Ordinal).ToList();
        return database.WriteAsync(session =>
        {
            var found = 0;
            foreach (var seriesId in ids)
            {
                if (!SeriesAccessible(session, seriesId, access))
                {
                    continue;
                }
                found++;
                if (completed)
                {
                    MarkRead(session, userId, seriesId);
                }
                else
                {
                    MarkUnread(session, userId, seriesId);
                }
            }
            return found;
        }, cancellationToken);
    }

    private static void MarkRead(DbSession session, string userId, string seriesId)
    {
        var now = session.Now();
        var command = session.Command("""
            INSERT INTO read_progress (user_id, book_id, page, completed, read_date, device_id, device_name, created_date, last_modified_date)
            SELECT $u, b.id, MAX(md.page_count, 1), 1, $now, '', '', $now, $now
            FROM book b JOIN media md ON md.book_id = b.id
            WHERE b.series_id = $s AND b.deleted_date IS NULL AND b.ignored_reason IS NULL
              AND NOT EXISTS (SELECT 1 FROM read_progress x WHERE x.user_id = $u AND x.book_id = b.id AND x.completed = 1)
            ON CONFLICT (user_id, book_id) DO UPDATE SET page = excluded.page, completed = 1, read_date = excluded.read_date, last_modified_date = excluded.last_modified_date
            RETURNING book_id
            """);
        command.P("$u", userId).P("$s", seriesId).P("$now", now);
        var changed = ReadIds(command);
        Finish(session, userId, seriesId, changed);
    }

    /// <summary><c>DELETE /api/v1/series/{id}/read-progress</c>: every book of the series becomes unread. false when not accessible.</summary>
    public Task<bool> MarkSeriesUnreadAsync(string userId, string seriesId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            if (!SeriesAccessible(session, seriesId, access))
            {
                return false;
            }
            MarkUnread(session, userId, seriesId);
            return true;
        }, cancellationToken);
    }

    private static void MarkUnread(DbSession session, string userId, string seriesId)
    {
        var command = session.Command("DELETE FROM read_progress WHERE user_id = $u AND book_id IN (SELECT id FROM book WHERE series_id = $s) RETURNING book_id");
        command.P("$u", userId).P("$s", seriesId);
        var changed = ReadIds(command);
        foreach (var bookId in changed)
        {
            Writes.Log(session, ChangeKind.ReadProgress, bookId, userId, deleted: true);
        }
        Writes.AggregateSeriesProgress(session, seriesId, userId);
        if (changed.Count > 0)
        {
            Writes.Log(session, ChangeKind.Series, seriesId, userId);
        }
    }

    /// <summary>
    /// <c>PUT /api/stripwolf/v1/read-progress</c>: applies a batch in one transaction; each item wins only when its timestamp is
    /// newer than the stored progress (last writer wins). Results are in request order.
    /// </summary>
    public Task<ReadProgressBatchResponse> ApplyBatchAsync(string userId, IReadOnlyList<ReadProgressBatchItem> items, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var results = new List<ReadProgressBatchResult>(items.Count);
            foreach (var item in items)
            {
                ReadProgressResult result;
                if (item.Deleted)
                {
                    var outcome = Delete(session, userId, item.BookId, access, item.Timestamp);
                    result = new ReadProgressResult(outcome, outcome == ReadProgressOutcome.Stale ? Get(session, userId, item.BookId, access) : null);
                }
                else
                {
                    result = Update(session, userId, item.BookId,
                        new ReadProgressUpdate(item.Page, item.Completed, item.DeviceId ?? "", item.DeviceName ?? "", item.Timestamp), access);
                }
                results.Add(new ReadProgressBatchResult(item.BookId, result.Outcome switch
                {
                    ReadProgressOutcome.Applied => ReadProgressBatchStatus.Applied,
                    ReadProgressOutcome.Stale => ReadProgressBatchStatus.Stale,
                    ReadProgressOutcome.NotFound => ReadProgressBatchStatus.NotFound,
                    _ => ReadProgressBatchStatus.Invalid,
                }, result.Progress));
            }
            return new ReadProgressBatchResponse(results);
        }, cancellationToken);
    }

    private static ReadProgressResult Update(DbSession session, string userId, string bookId, ReadProgressUpdate update, LibraryAccess access)
    {
        var p = new SqlParams();
        using var info = session.NewCommand($"""
            SELECT b.series_id, md.page_count FROM book b JOIN media md ON md.book_id = b.id JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE b.id = {p.Add(bookId)} AND {AccessSql.Books(access, p)}
            """);
        p.ApplyTo(info);
        string seriesId;
        int pageCount;
        using (var reader = info.ExecuteReader())
        {
            if (!reader.Read())
            {
                return new ReadProgressResult(ReadProgressOutcome.NotFound, null);
            }
            seriesId = reader.GetString(0);
            pageCount = reader.GetInt32(1);
        }

        int page;
        bool completed;
        if (update.Completed == true)
        {
            // Komga: completed means the last page
            page = Math.Max(pageCount, 1);
            completed = true;
        }
        else if (update.Page is { } requested)
        {
            if (requested < 1 || requested > pageCount)
            {
                return new ReadProgressResult(ReadProgressOutcome.Invalid, Get(session, userId, bookId, access));
            }
            page = requested;
            // Komga: reaching the last page completes the book
            completed = requested == pageCount;
        }
        else
        {
            return new ReadProgressResult(ReadProgressOutcome.Invalid, Get(session, userId, bookId, access));
        }

        var timestamp = update.Timestamp is { } t ? Truncate(t) : session.Now();
        if (update.Timestamp is not null)
        {
            var existing = session.Command("SELECT last_modified_date FROM read_progress WHERE user_id = $u AND book_id = $b");
            existing.P("$u", userId).P("$b", bookId);
            if (existing.ScalarString() is { } stored && string.CompareOrdinal(stored, Db.Ts(timestamp)) > 0)
            {
                return new ReadProgressResult(ReadProgressOutcome.Stale, Get(session, userId, bookId, access));
            }
        }

        // where they were: the page a new entry of the reading history begins at (a finished book begins again)
        var before = session.Command("SELECT page FROM read_progress WHERE user_id = $u AND book_id = $b AND completed = 0");
        before.P("$u", userId).P("$b", bookId);
        var fromPage = before.ExecuteScalar() is long stood ? (int)stood : 1;

        var upsert = session.Command("""
            INSERT INTO read_progress (user_id, book_id, page, completed, read_date, device_id, device_name, created_date, last_modified_date)
            VALUES ($u, $b, $page, $completed, $t, $device, $deviceName, $t, $t)
            ON CONFLICT (user_id, book_id) DO UPDATE SET page = excluded.page, completed = excluded.completed, read_date = excluded.read_date,
                device_id = excluded.device_id, device_name = excluded.device_name, last_modified_date = excluded.last_modified_date
            """);
        upsert.P("$u", userId).P("$b", bookId).P("$page", page).P("$completed", completed).P("$t", timestamp)
            .P("$device", update.DeviceId).P("$deviceName", update.DeviceName);
        upsert.ExecuteNonQuery();
        // only a completion without a page and a device is a "mark as read" without reading
        ReadingHistoryRepository.Record(session, userId, bookId, fromPage, page, completed, timestamp, byHand: update.Page is null && update.DeviceId.Length == 0);
        Finish(session, userId, seriesId, [bookId]);
        return new ReadProgressResult(ReadProgressOutcome.Applied, Get(session, userId, bookId, LibraryAccess.All));
    }

    private static ReadProgressOutcome Delete(DbSession session, string userId, string bookId, LibraryAccess access, DateTime? timestamp)
    {
        var p = new SqlParams();
        using var info = session.NewCommand($"SELECT b.series_id FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id WHERE b.id = {p.Add(bookId)} AND {AccessSql.Books(access, p)}");
        p.ApplyTo(info);
        if (info.ScalarString() is not { } seriesId)
        {
            return ReadProgressOutcome.NotFound;
        }
        if (timestamp is { } t)
        {
            var existing = session.Command("SELECT last_modified_date FROM read_progress WHERE user_id = $u AND book_id = $b");
            existing.P("$u", userId).P("$b", bookId);
            if (existing.ScalarString() is { } stored && string.CompareOrdinal(stored, Db.Ts(Truncate(t))) > 0)
            {
                return ReadProgressOutcome.Stale;
            }
        }
        var delete = session.Command("DELETE FROM read_progress WHERE user_id = $u AND book_id = $b");
        delete.P("$u", userId).P("$b", bookId);
        if (delete.ExecuteNonQuery() > 0)
        {
            Writes.Log(session, ChangeKind.ReadProgress, bookId, userId, deleted: true);
            Writes.AggregateSeriesProgress(session, seriesId, userId);
            Writes.Log(session, ChangeKind.Series, seriesId, userId);
        }
        return ReadProgressOutcome.Applied;
    }

    private static void Finish(DbSession session, string userId, string seriesId, IReadOnlyCollection<string> bookIds)
    {
        foreach (var bookId in bookIds)
        {
            Writes.Log(session, ChangeKind.ReadProgress, bookId, userId);
        }
        Writes.AggregateSeriesProgress(session, seriesId, userId);
        if (bookIds.Count > 0)
        {
            Writes.Log(session, ChangeKind.Series, seriesId, userId);
        }
    }

    internal static ReadProgress? Get(DbSession session, string userId, string bookId, LibraryAccess access)
    {
        var p = new SqlParams();
        using var command = session.NewCommand($"""
            SELECT r.page, r.completed, r.read_date, r.created_date, r.last_modified_date, r.device_id, r.device_name
            FROM read_progress r JOIN book b ON b.id = r.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE r.user_id = {p.Add(userId)} AND r.book_id = {p.Add(bookId)} AND {AccessSql.Books(access, p)}
            """);
        p.ApplyTo(command);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new ReadProgress
            {
                Page = reader.GetInt32(0),
                Completed = reader.Bool(1),
                ReadDate = reader.Time(2),
                Created = reader.Time(3),
                LastModified = reader.Time(4),
                DeviceId = reader.GetString(5),
                DeviceName = reader.GetString(6),
            }
            : null;
    }

    private static bool SeriesAccessible(DbSession session, string seriesId, LibraryAccess access)
    {
        var p = new SqlParams();
        using var command = session.NewCommand($"SELECT 1 FROM series s JOIN series_metadata sm ON sm.series_id = s.id WHERE s.id = {p.Add(seriesId)} AND {AccessSql.Series(access, p)}");
        p.ApplyTo(command);
        return command.ExecuteScalar() is not null;
    }

    private static List<string> ReadIds(Microsoft.Data.Sqlite.SqliteCommand command)
    {
        var ids = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }
        return ids;
    }

    private static DateTime Truncate(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }
}
