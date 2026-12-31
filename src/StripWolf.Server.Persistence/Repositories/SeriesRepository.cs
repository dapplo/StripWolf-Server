using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>Series queries returning Komga DTOs, always for one user (read counts) and within a <see cref="LibraryAccess"/></summary>
public sealed class SeriesRepository(Database database) : ISeriesRepository
{
    /// <summary>
    /// <c>GET /api/v1/series</c>, <c>POST /api/v1/series/list</c>: condition, full-text search, paging and Komga sorts.
    /// With a full-text search and no sort the result is sorted by relevance (as Komga).
    /// </summary>
    public Task<ResultPage<Series>> SearchAsync(SearchRequest search, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Search(session, search, userId, access, page, null), cancellationToken);
    }

    /// <summary><c>GET /api/v1/series/latest</c>: sorted by lastModified desc</summary>
    public Task<ResultPage<Series>> LatestAsync(SearchCondition? filter, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default)
    {
        return SearchAsync(new SearchRequest(filter, null), userId, access, page.WithSort(SortOrder.Desc("lastModified")), cancellationToken);
    }

    /// <summary><c>GET /api/v1/series/new</c>: sorted by created desc, only the series added after <paramref name="since"/> (UTC) when given</summary>
    public Task<ResultPage<Series>> NewAsync(SearchCondition? filter, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default,
        DateTime? since = null)
    {
        return database.ReadAsync(
            session => Search(session, new SearchRequest(filter, null), userId, access, page.WithSort(SortOrder.Desc("created")),
                p => since is { } after ? $"s.created_date > {p.Add(Db.Ts(after))}" : null),
            cancellationToken);
    }

    /// <summary><c>GET /api/v1/series/updated</c>: modified after creation (with <paramref name="since"/>, UTC: modified after it, but added before, as <see cref="NewAsync"/> has the rest), sorted by lastModified desc</summary>
    public Task<ResultPage<Series>> UpdatedAsync(SearchCondition? filter, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default,
        DateTime? since = null)
    {
        return database.ReadAsync(
            session => Search(session, new SearchRequest(filter, null), userId, access, page.WithSort(SortOrder.Desc("lastModified")),
                p => "s.created_date <> s.last_modified_date" + (since is { } after ? $" AND s.last_modified_date > {p.Add(Db.Ts(after))} AND s.created_date <= {p.Add(Db.Ts(after))}" : "")),
            cancellationToken);
    }

    /// <summary>One series, null when it does not exist or is not accessible</summary>
    public Task<Series?> GetAsync(string seriesId, string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => GetMany(session, [seriesId], userId, access).FirstOrDefault(), cancellationToken);
    }

    /// <summary>Several series by id (inaccessible or unknown ids are left out), in no particular order</summary>
    public Task<List<Series>> GetManyAsync(IReadOnlyCollection<string> seriesIds, string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => GetMany(session, seriesIds, userId, access), cancellationToken);
    }

    /// <summary>The library id of an accessible series (for permission checks), null otherwise</summary>
    public Task<string?> GetLibraryIdAsync(string seriesId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            using var command = session.NewCommand($"SELECT s.library_id FROM series s JOIN series_metadata sm ON sm.series_id = s.id WHERE s.id = {p.Add(seriesId)} AND {AccessSql.Series(access, p)}");
            p.ApplyTo(command);
            return command.ScalarString();
        }, cancellationToken);
    }

    /// <summary><c>POST /api/v1/series/list/alphabetical-groups</c>: count of series per lower-cased first character of the sort title</summary>
    public Task<List<GroupCount>> AlphabeticalGroupsAsync(SearchRequest search, string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var (from, where) = BuildFromWhere(session, search, userId, access, p, null, out _);
            using var command = session.NewCommand($"SELECT lower(substr(sm.title_sort, 1, 1)) AS g, COUNT(*) {from} WHERE {where} GROUP BY g ORDER BY g");
            p.ApplyTo(command);
            var list = new List<GroupCount>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new GroupCount(reader.Str(0), reader.GetInt32(1)));
            }
            return list;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<List<SeriesFolderCount>> FolderGroupsAsync(SearchRequest search, string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var (from, where) = BuildFromWhere(session, search, userId, access, p, null, out _);
            using var command = session.NewCommand($"SELECT s.folder AS g, COUNT(*), MAX(s.folder_author) {from} WHERE {where} GROUP BY g ORDER BY g");
            p.ApplyTo(command);
            var list = new List<SeriesFolderCount>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SeriesFolderCount(reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
            return list;
        }, cancellationToken);
    }

    internal static List<Series> GetMany(DbSession session, IReadOnlyCollection<string> seriesIds, string userId, LibraryAccess access)
    {
        if (seriesIds.Count == 0)
        {
            return [];
        }
        var p = new SqlParams();
        var user = p.Add(userId);
        var ids = p.Add(Db.JsonArray(seriesIds));
        using var command = session.NewCommand($"SELECT {SeriesSql.Columns}{SeriesSql.CoverColumn(user)} {SeriesSql.From(user)} WHERE s.id IN (SELECT value FROM json_each({ids})) AND {AccessSql.Series(access, p)}");
        p.ApplyTo(command);
        return SeriesSql.ReadAll(session, command);
    }

    /// <summary>The series of <paramref name="ids"/> (already filtered for access) in that order</summary>
    private static List<Series> ReadInOrder(DbSession session, List<string> ids, string userId)
    {
        if (ids.Count == 0)
        {
            return [];
        }
        var p = new SqlParams();
        var user = p.Add(userId);
        var json = p.Add(Db.JsonArray(ids));
        using var command = session.NewCommand($"SELECT {SeriesSql.Columns}{SeriesSql.CoverColumn(user)} {SeriesSql.From(user)} WHERE s.id IN (SELECT value FROM json_each({json}))");
        p.ApplyTo(command);
        var position = new Dictionary<string, int>(ids.Count, StringComparer.Ordinal);
        for (var i = 0; i < ids.Count; i++)
        {
            position[ids[i]] = i;
        }
        var rows = SeriesSql.ReadAll(session, command);
        rows.Sort((a, b) => position[a.Id].CompareTo(position[b.Id]));
        return rows;
    }

    private static (string From, string Where) BuildFromWhere(DbSession session, SearchRequest search, string userId, LibraryAccess access, SqlParams p, Func<SqlParams, string?>? extra, out ConditionSql conditions)
    {
        var user = p.Add(userId);
        var match = search.FullTextSearch is null ? null : FullText.ToMatchQuery(search.FullTextSearch);
        var from = SeriesSql.From(user, match is null ? null : FullText.Source("series", p.Add(match)));
        conditions = new ConditionSql(SearchTarget.Series, p, session.Now());
        var where = $"({conditions.Translate(search.Condition)}) AND {AccessSql.Series(access, p)}";
        if (extra?.Invoke(p) is { } more)
        {
            where += " AND " + more;
        }
        if (search.FullTextSearch is not null && match is null)
        {
            where += " AND 0"; // nothing searchable in the text
        }
        return (from, where);
    }

    private static ResultPage<Series> Search(DbSession session, SearchRequest search, string userId, LibraryAccess access, PageRequest page, Func<SqlParams, string?>? extra)
    {
        var p = new SqlParams();
        var (from, where) = BuildFromWhere(session, search, userId, access, p, extra, out var conditions);
        var hasFullText = from.Contains("fts.id", StringComparison.Ordinal);
        var sort = page.Sort.Count == 0 && hasFullText ? [SortOrder.Asc("relevance")] : page.Sort;

        var orderBy = new List<string>();
        foreach (var order in sort)
        {
            var expression = order.Property switch
            {
                "relevance" when hasFullText => "fts.rank",
                "collection.number" when conditions.CollectionId is not null =>
                    $"(SELECT number FROM collection_series WHERE collection_id = {p.Add(conditions.CollectionId)} AND series_id = s.id)",
                _ => SortSql.Series(order.Property),
            };
            if (expression is not null)
            {
                orderBy.Add(expression + (order.Descending ? " DESC" : " ASC"));
            }
        }
        var sorted = orderBy.Count > 0;
        orderBy.Add("s.id");

        var ordering = string.Join(", ", orderBy);

        if (page.Unpaged)
        {
            var coverUser = p.Add(userId);
            using var command = session.NewCommand($"SELECT {SeriesSql.Columns}{SeriesSql.CoverColumn(coverUser)} {from} WHERE {where} ORDER BY {ordering}");
            p.ApplyTo(command);
            return ResultPage.Everything(SeriesSql.ReadAll(session, command), sorted);
        }
        long? total = null;
        if (page.WithTotal)
        {
            using var count = session.NewCommand($"SELECT COUNT(*) {from} WHERE {where}");
            p.ApplyTo(count);
            total = count.ScalarLong();
        }
        // the page's ids first, then their rows: SQLite works out the selected columns (the cover subquery among them) for every
        // row it skips with OFFSET too, so a single query got slower the further a client paged
        var (ids, more) = Db.PageIds(session, p, $"SELECT s.id {from} WHERE {where} ORDER BY {ordering}", page, total);
        return new ResultPage<Series>(ReadInOrder(session, ids, userId), page.Page, page.Size, total, sorted) { HasMore = more };
    }
}
