using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The change log behind <c>GET /api/stripwolf/v1/sync</c>. Every write that changes what a client sees appends
/// <c>(seq, kind, entity_id, user_id, deleted)</c>; this reads the changes after a cursor, coalesced per entity and joined to
/// current DTOs, and prunes old rows while remembering the oldest cursor that is still complete.
/// </summary>
public sealed class SyncRepository(Database database) : ISyncRepository
{
    /// <summary>Default maximum number of changed entities per response</summary>
    public const int DefaultLimit = ISyncRepository.DefaultLimit;

    /// <summary>The latest sequence number (a client that loaded everything now continues from here)</summary>
    public Task<long> CurrentCursorAsync(CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => session.Command("SELECT COALESCE(MAX(seq), 0) FROM change_log").ScalarLong(), cancellationToken);
    }

    /// <summary>The oldest cursor that still gets complete answers (older ones are told to resync)</summary>
    public Task<long> MinimumCursorAsync(CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(MinimumCursor, cancellationToken);
    }

    /// <summary>
    /// Records that a user's access (shared libraries or content restrictions) changed: every cursor the user's clients hold from
    /// before now answers <c>resync = true</c>, so they drop entities they may no longer see.
    /// </summary>
    public Task MarkAccessChangedAsync(string userId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            Writes.Log(session, ChangeKind.Access, userId, userId);
            var seq = session.Command("SELECT MAX(seq) FROM change_log").ScalarLong();
            var meta = session.Command("INSERT INTO meta (key, value) VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = excluded.value");
            meta.P("$k", AccessKey(userId)).P("$v", seq.ToString(System.Globalization.CultureInfo.InvariantCulture));
            meta.ExecuteNonQuery();
            return 0;
        }, cancellationToken);
    }

    /// <summary>
    /// One page of a full sync pass: every entity the user can see as it is now, in the order series, books, read progress, read lists,
    /// collections, page bookmarks (each by id), at most <paramref name="limit"/> entities. Start with <paramref name="position"/> null; each page returns
    /// the position to continue from in <see cref="SyncResult.Continuation"/> while <see cref="SyncResult.HasMore"/> is true.
    /// <see cref="SyncResult.Cursor"/> is the change-log cursor taken when the pass started: after the last page the client
    /// continues with <c>since</c> = that cursor (changes made during the pass are then delivered again, which is harmless).
    /// </summary>
    public Task<SyncResult> GetSnapshotAsync(SyncPosition? position, string userId, LibraryAccess access, int limit = DefaultLimit, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 5000);
        return database.ReadAsync(session =>
        {
            session.Exec("BEGIN");
            try
            {
                return GetSnapshot(session, position, userId, access, limit);
            }
            finally
            {
                session.Exec("COMMIT");
            }
        }, cancellationToken);
    }

    /// <summary>
    /// What changed for <paramref name="userId"/> after <paramref name="since"/>: at most <paramref name="limit"/> entities, each once
    /// with its current state (series/books the user cannot see are skipped; hard deletions are listed as ids). A null or too old
    /// cursor yields <c>resync = true</c> with the current cursor.
    /// </summary>
    public Task<SyncResult> GetChangesAsync(long? since, string userId, LibraryAccess access, int limit = DefaultLimit, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 5000);
        return database.ReadAsync(session =>
        {
            // one read transaction: cursor, change rows and DTOs come from the same snapshot
            session.Exec("BEGIN");
            try
            {
                var result = GetChanges(session, since, userId, access, limit);
                return result;
            }
            finally
            {
                session.Exec("COMMIT");
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Deletes change rows older than <paramref name="maxAge"/> and keeps at most <paramref name="maxRows"/>; clients with an older
    /// cursor will be told to resync. Before that, rows older than <see cref="SupersededAge"/> that a later row of the same entity
    /// supersedes are deleted: every reader takes only the last row of an entity after its cursor, so they change no answer (a scan
    /// of a large library logs each book many times: in one collection 1.4 million rows for 162,000 entities, 111 MB of the database).
    /// Returns the number of deleted rows.
    /// </summary>
    public Task<int> PruneAsync(TimeSpan maxAge, int maxRows = 1_000_000, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            // the live change feed (EventHub) reads the rows of the last moments and takes "added" from the row at its cursor
            var superseded = session.Command($"""
                DELETE FROM change_log
                WHERE created_date < $t AND kind <> '{ChangeKind.Access}'
                  AND EXISTS (SELECT 1 FROM change_log later
                              WHERE later.entity_id = change_log.entity_id AND later.seq > change_log.seq
                                AND later.kind = change_log.kind AND later.user_id IS change_log.user_id)
                """);
            superseded.P("$t", session.Now() - SupersededAge);
            var deleted = superseded.ExecuteNonQuery();

            var max = session.Command("SELECT COALESCE(MAX(seq), 0) FROM change_log").ScalarLong();
            var byAge = session.Command("SELECT COALESCE(MAX(seq), 0) FROM change_log WHERE created_date < $t");
            byAge.P("$t", session.Now() - maxAge);
            var cut = Math.Max(byAge.ScalarLong(), max - maxRows);
            if (cut <= 0)
            {
                return deleted;
            }
            var delete = session.Command("DELETE FROM change_log WHERE seq <= $cut");
            delete.P("$cut", cut);
            deleted += delete.ExecuteNonQuery();
            var meta = session.Command("UPDATE meta SET value = CAST(MAX(CAST(value AS INTEGER), $cut) AS TEXT) WHERE key = 'change_log_min_cursor'");
            meta.P("$cut", cut);
            meta.ExecuteNonQuery();
            return deleted;
        }, cancellationToken);
    }

    /// <summary>How old a superseded change row must be before <see cref="PruneAsync"/> deletes it</summary>
    public static readonly TimeSpan SupersededAge = TimeSpan.FromDays(1);

    private static string AccessKey(string userId) => "access_cursor:" + userId;

    /// <summary>The cursor of the user's last access change (0 when never changed)</summary>
    private static long AccessCursor(DbSession session, string userId)
    {
        var command = session.Command("SELECT value FROM meta WHERE key = $k");
        command.P("$k", AccessKey(userId));
        return long.TryParse(command.ScalarString(), System.Globalization.CultureInfo.InvariantCulture, out var cursor) ? cursor : 0;
    }

    private static SyncResult GetSnapshot(DbSession session, SyncPosition? position, string userId, LibraryAccess access, int limit)
    {
        var max = session.Command("SELECT COALESCE(MAX(seq), 0) FROM change_log").ScalarLong();
        var snapshot = position?.Cursor ?? max;
        if (snapshot > max || snapshot < MinimumCursor(session) || snapshot < AccessCursor(session, userId))
        {
            // the change log no longer covers the start of this pass (or access changed meanwhile): start over
            return new SyncResult { Cursor = max, Resync = true };
        }
        var phase = position?.Phase ?? SyncPhase.Series;
        var after = position?.AfterId ?? "";
        var ids = new Dictionary<SyncPhase, List<string>>();
        var remaining = limit;
        SyncPosition? next = null;
        while (phase <= SyncPhase.Bookmarks)
        {
            var batch = SnapshotIds(session, phase, after, userId, access, remaining);
            ids[phase] = batch;
            remaining -= batch.Count;
            if (remaining == 0)
            {
                // the page is full: continue after the last id of this phase (the next page may find nothing more)
                next = new SyncPosition(snapshot, phase, batch[^1]);
                break;
            }
            phase++;
            after = "";
        }
        List<string> Of(SyncPhase p) => ids.TryGetValue(p, out var list) ? list : [];

        var progress = new List<SyncReadProgress>();
        foreach (var bookId in Of(SyncPhase.ReadProgress))
        {
            if (ReadProgressRepository.Get(session, userId, bookId, access) is { } current)
            {
                progress.Add(new SyncReadProgress(bookId, current));
            }
        }
        return new SyncResult
        {
            Cursor = snapshot,
            HasMore = next is not null,
            Full = true,
            Continuation = next?.ToString(),
            Series = SeriesRepository.GetMany(session, Of(SyncPhase.Series), userId, access).OrderBy(s => s.Id, StringComparer.Ordinal).ToList(),
            Books = BookRepository.GetMany(session, Of(SyncPhase.Book), userId, access).OrderBy(b => b.Id, StringComparer.Ordinal).ToList(),
            ReadProgress = progress,
            ReadLists = Of(SyncPhase.ReadLists).Select(id => ReadListRepository.Get(session, id, access)).OfType<ReadList>().ToList(),
            Collections = Of(SyncPhase.Collections).Select(id => CollectionRepository.Get(session, id, access)).OfType<Collection>().ToList(),
            Bookmarks = PageBookmarkRepository.OfBooks(session, userId, Of(SyncPhase.Bookmarks)),
        };
    }

    private static List<string> SnapshotIds(DbSession session, SyncPhase phase, string after, string userId, LibraryAccess access, int limit)
    {
        var p = new SqlParams();
        var a = p.Add(after);
        var sql = phase switch
        {
            SyncPhase.Series => $"SELECT s.id FROM series s JOIN series_metadata sm ON sm.series_id = s.id WHERE s.id > {a} AND {AccessSql.Series(access, p)} ORDER BY s.id",
            SyncPhase.Book => $"SELECT b.id FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id WHERE b.id > {a} AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)} ORDER BY b.id",
            SyncPhase.ReadProgress => $"""
                SELECT rp.book_id FROM read_progress rp JOIN book b ON b.id = rp.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
                WHERE rp.user_id = {p.Add(userId)} AND rp.book_id > {a} AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)} ORDER BY rp.book_id
                """,
            SyncPhase.Bookmarks => $"""
                SELECT DISTINCT pb.book_id FROM page_bookmark pb JOIN book b ON b.id = pb.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
                WHERE pb.user_id = {p.Add(userId)} AND pb.deleted = 0 AND pb.book_id > {a} AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}
                ORDER BY pb.book_id
                """,
            // read lists and collections are filtered per item (a list is visible when one of its members is)
            SyncPhase.ReadLists => $"SELECT id FROM readlist WHERE id > {a} ORDER BY id",
            _ => $"SELECT id FROM collection WHERE id > {a} ORDER BY id",
        };
        using var command = session.NewCommand(sql + $" LIMIT {p.Add(limit)}");
        p.ApplyTo(command);
        var list = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(reader.GetString(0));
        }
        return list;
    }

    private static HashSet<string> HiddenBooks(DbSession session, IReadOnlyCollection<string> bookIds, LibraryAccess access)
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        if (bookIds.Count == 0)
        {
            return hidden;
        }
        var p = new SqlParams();
        using var command = session.NewCommand($"""
            SELECT b.id FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE b.id IN (SELECT value FROM json_each({p.Add(Db.JsonArray(bookIds))})) AND {AccessSql.Books(access.WithIgnored(), p)}
              AND (b.ignored_reason IS NOT NULL OR {SupersedeSql.HiddenFor(access, p)})
            """);
        p.ApplyTo(command);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            hidden.Add(reader.GetString(0));
        }
        return hidden;
    }

    /// <summary>Of these series or books (<paramref name="table"/>: series or book, a constant), those in a library the caller sees</summary>
    private static List<string> HiddenInVisibleLibraries(DbSession session, string table, List<string> ids, LibraryAccess access)
    {
        if (ids.Count == 0)
        {
            return ids;
        }
        var command = session.Command($"SELECT id, library_id FROM {(table == "series" ? "series" : "book")} WHERE id IN (SELECT value FROM json_each($ids))");
        command.P("$ids", Db.JsonArray(ids));
        var result = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (access.CanSeeLibrary(reader.GetString(1)))
            {
                result.Add(reader.GetString(0));
            }
        }
        return result;
    }

    /// <summary>Series the caller could see that are made only of ignored files: they left the catalogue "as if deleted"</summary>
    private static HashSet<string> IgnoredSeries(DbSession session, IReadOnlyCollection<string> seriesIds, LibraryAccess access)
    {
        var ignored = new HashSet<string>(StringComparer.Ordinal);
        if (seriesIds.Count == 0)
        {
            return ignored;
        }
        var p = new SqlParams();
        using var command = session.NewCommand($"""
            SELECT s.id FROM series s JOIN series_metadata sm ON sm.series_id = s.id
            WHERE s.id IN (SELECT value FROM json_each({p.Add(Db.JsonArray(seriesIds))})) AND {AccessSql.Series(access.WithIgnored(), p)} AND s.ignored = 1
            """);
        p.ApplyTo(command);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ignored.Add(reader.GetString(0));
        }
        return ignored;
    }

    private static long MinimumCursor(DbSession session)
    {
        var value = session.Command("SELECT value FROM meta WHERE key = 'change_log_min_cursor'").ScalarString();
        return long.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var cursor) ? cursor : 0;
    }

    private static SyncResult GetChanges(DbSession session, long? since, string userId, LibraryAccess access, int limit)
    {
        var max = session.Command("SELECT COALESCE(MAX(seq), 0) FROM change_log").ScalarLong();
        if (since is not { } cursor || cursor < MinimumCursor(session) || cursor > max || cursor < AccessCursor(session, userId))
        {
            return new SyncResult { Cursor = max, Resync = true };
        }

        // Deletions are listed only for libraries the user can see (rows without a library are listed)
        var sp = new SqlParams();
        var libraryFilter = access.LibraryIds is { } ids ? $"library_id IN (SELECT value FROM json_each({sp.Add(Db.JsonArray(ids))}))" : "1";
        using var command = session.NewCommand($"""
            SELECT kind, entity_id, MAX(seq) AS last, deleted FROM change_log
            WHERE seq > {sp.Add(cursor)} AND seq <= {sp.Add(max)} AND (user_id IS NULL OR user_id = {sp.Add(userId)}) AND kind <> '{ChangeKind.Access}'
              AND (deleted = 0 OR library_id IS NULL OR {libraryFilter})
            GROUP BY kind, entity_id
            ORDER BY last
            LIMIT {sp.Add(limit + 1)}
            """);
        sp.ApplyTo(command);
        var rows = new List<(string Kind, string Id, long Seq, bool Deleted)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.Bool(3)));
            }
        }
        var hasMore = rows.Count > limit;
        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }
        var next = hasMore ? rows[^1].Seq : max;

        var series = new List<string>();
        var books = new List<string>();
        var progress = new List<string>();
        var readLists = new List<string>();
        var collections = new List<string>();
        var bookmarks = new List<string>();
        var deletedSeries = new List<string>();
        var deletedBooks = new List<string>();
        var deletedProgress = new List<string>();
        var deletedReadLists = new List<string>();
        var deletedCollections = new List<string>();
        foreach (var (kind, id, _, deleted) in rows)
        {
            var (live, gone) = kind switch
            {
                ChangeKind.Series => (series, deletedSeries),
                ChangeKind.Book => (books, deletedBooks),
                ChangeKind.ReadProgress => (progress, deletedProgress),
                ChangeKind.ReadList => (readLists, deletedReadLists),
                ChangeKind.Collection => (collections, deletedCollections),
                // always the whole list of a book, an empty one when the last bookmark went
                ChangeKind.Bookmarks => (bookmarks, bookmarks),
                _ => (new List<string>(), new List<string>()),
            };
            (deleted ? gone : live).Add(id);
        }

        // Series of only ignored files left the catalogue: listed as deletions
        var ignoredSeries = IgnoredSeries(session, series, access);
        if (ignoredSeries.Count > 0)
        {
            series.RemoveAll(ignoredSeries.Contains);
            deletedSeries.AddRange(ignoredSeries);
        }

        // Books superseded by a replacement the caller sees, and ignored files, are hidden "as if deleted": listed as deletions
        var hidden = HiddenBooks(session, books, access);
        if (hidden.Count > 0)
        {
            books.RemoveAll(hidden.Contains);
            deletedBooks.AddRange(hidden);
            progress.RemoveAll(hidden.Contains);
        }

        // Series and books of a library the caller sees that changed and that their content restrictions now hide (taken off a shelf,
        // a label or age rating changed): listed as deletions so clients drop them. Changes in libraries the caller does not see stay
        // unlisted, as before.
        var seriesItems = SeriesRepository.GetMany(session, series, userId, access);
        var bookItems = BookRepository.GetMany(session, books, userId, access);
        if (access.Restrictions.IsRestricted)
        {
            var seen = seriesItems.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            deletedSeries.AddRange(HiddenInVisibleLibraries(session, "series", series.Where(id => !seen.Contains(id)).ToList(), access));
            var seenBooks = bookItems.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var gone = HiddenInVisibleLibraries(session, "book", books.Where(id => !seenBooks.Contains(id)).ToList(), access).ToHashSet(StringComparer.Ordinal);
            deletedBooks.AddRange(gone);
            progress.RemoveAll(gone.Contains);
        }

        var progressItems = new List<SyncReadProgress>();
        foreach (var bookId in progress)
        {
            if (ReadProgressRepository.Get(session, userId, bookId, access) is { } p)
            {
                progressItems.Add(new SyncReadProgress(bookId, p));
            }
            else
            {
                deletedProgress.Add(bookId);
            }
        }

        return new SyncResult
        {
            Cursor = next,
            HasMore = hasMore,
            Series = seriesItems,
            Books = bookItems,
            ReadProgress = progressItems,
            ReadLists = readLists.Select(id => ReadListRepository.Get(session, id, access)).OfType<ReadList>().ToList(),
            Collections = collections.Select(id => CollectionRepository.Get(session, id, access)).OfType<Collection>().ToList(),
            Bookmarks = PageBookmarkRepository.OfBooks(session, userId, PageBookmarkRepository.Visible(session, bookmarks, access)),
            Deleted = new SyncDeleted
            {
                Series = deletedSeries,
                Books = deletedBooks,
                ReadProgress = deletedProgress,
                ReadLists = deletedReadLists,
                Collections = deletedCollections,
            },
        };
    }
}
