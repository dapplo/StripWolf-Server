using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>
/// The change log behind <c>GET /api/stripwolf/v1/sync</c>. Every write that changes what a client sees appends
/// <c>(seq, kind, entity_id, user_id, deleted)</c>; this reads the changes after a cursor, coalesced per entity and joined to
/// current DTOs, and prunes old rows while remembering the oldest cursor that is still complete.
/// </summary>
public sealed class SyncRepository(Database database)
{
    /// <summary>Default maximum number of changed entities per response</summary>
    public const int DefaultLimit = 500;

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
    /// What changed for <paramref name="userId"/> after <paramref name="since"/>: at most <paramref name="limit"/> entities, each once
    /// with its current state (series/books the user cannot see are skipped; hard deletions are listed as ids). A null or too old
    /// cursor yields <c>resync = true</c> with the current cursor.
    /// </summary>
    public Task<SyncResponseDto> GetChangesAsync(long? since, string userId, LibraryAccess access, int limit = DefaultLimit, CancellationToken cancellationToken = default)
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
    /// cursor will be told to resync. Returns the number of deleted rows.
    /// </summary>
    public Task<int> PruneAsync(TimeSpan maxAge, int maxRows = 1_000_000, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var max = session.Command("SELECT COALESCE(MAX(seq), 0) FROM change_log").ScalarLong();
            var byAge = session.Command("SELECT COALESCE(MAX(seq), 0) FROM change_log WHERE created_date < $t");
            byAge.P("$t", session.Now() - maxAge);
            var cut = Math.Max(byAge.ScalarLong(), max - maxRows);
            if (cut <= 0)
            {
                return 0;
            }
            var delete = session.Command("DELETE FROM change_log WHERE seq <= $cut");
            delete.P("$cut", cut);
            var deleted = delete.ExecuteNonQuery();
            var meta = session.Command("UPDATE meta SET value = CAST(MAX(CAST(value AS INTEGER), $cut) AS TEXT) WHERE key = 'change_log_min_cursor'");
            meta.P("$cut", cut);
            meta.ExecuteNonQuery();
            return deleted;
        }, cancellationToken);
    }

    private static long MinimumCursor(DbSession session)
    {
        var value = session.Command("SELECT value FROM meta WHERE key = 'change_log_min_cursor'").ScalarString();
        return long.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var cursor) ? cursor : 0;
    }

    private static SyncResponseDto GetChanges(DbSession session, long? since, string userId, LibraryAccess access, int limit)
    {
        var max = session.Command("SELECT COALESCE(MAX(seq), 0) FROM change_log").ScalarLong();
        if (since is not { } cursor || cursor < MinimumCursor(session) || cursor > max)
        {
            return new SyncResponseDto { Cursor = max, Resync = true };
        }

        var command = session.Command("""
            SELECT kind, entity_id, MAX(seq) AS last, deleted FROM change_log
            WHERE seq > $since AND seq <= $max AND (user_id IS NULL OR user_id = $u)
            GROUP BY kind, entity_id
            ORDER BY last
            LIMIT $limit
            """);
        command.P("$since", cursor).P("$max", max).P("$u", userId).P("$limit", limit + 1);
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
                _ => (collections, deletedCollections),
            };
            (deleted ? gone : live).Add(id);
        }

        var progressItems = new List<SyncReadProgressDto>();
        foreach (var bookId in progress)
        {
            if (ReadProgressRepository.Get(session, userId, bookId, access) is { } p)
            {
                progressItems.Add(new SyncReadProgressDto(bookId, p));
            }
            else
            {
                deletedProgress.Add(bookId);
            }
        }

        return new SyncResponseDto
        {
            Cursor = next,
            HasMore = hasMore,
            Series = SeriesRepository.GetMany(session, series, userId, access),
            Books = BookRepository.GetMany(session, books, userId, access),
            ReadProgress = progressItems,
            ReadLists = readLists.Select(id => ReadListRepository.Get(session, id, access)).OfType<ReadListDto>().ToList(),
            Collections = collections.Select(id => CollectionRepository.Get(session, id, access)).OfType<CollectionDto>().ToList(),
            Deleted = new SyncDeletedDto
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
