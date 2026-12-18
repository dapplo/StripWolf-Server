using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Collections of series (Komga's <c>/api/v1/collections</c>). Members keep their order. A caller with restricted access sees
/// only collections with at least one visible series, and only those series (<c>filtered</c> = true when some were hidden).
/// </summary>
public sealed class CollectionRepository(Database database) : ICollectionRepository
{
    /// <summary>Visible collections sorted by name, optionally only those containing series of <paramref name="libraryIds"/> or whose name contains <paramref name="search"/></summary>
    public Task<ResultPage<Collection>> ListAsync(LibraryAccess access, PageRequest page, string? search = null, IReadOnlyCollection<string>? libraryIds = null, Shelf? shelf = null, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            // the filters pick the lists (one of their series in these libraries / on this shelf); the lists keep showing all the caller may see
            var scoped = shelf is null ? access.Narrow(libraryIds) : access.Narrow(libraryIds).Within(shelf);
            var p = new SqlParams();
            var where = new List<string>();
            if (!scoped.IsUnrestricted)
            {
                where.Add($"c.id IN (SELECT cs.collection_id FROM collection_series cs JOIN series s ON s.id = cs.series_id JOIN series_metadata sm ON sm.series_id = s.id WHERE {AccessSql.Series(scoped, p)})");
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                where.Add($"instr(lower(c.name), lower({p.Add(search.Trim())})) > 0");
            }
            var whereSql = where.Count == 0 ? "1" : string.Join(" AND ", where);
            long total;
            using (var count = session.NewCommand($"SELECT COUNT(*) FROM collection c WHERE {whereSql}"))
            {
                p.ApplyTo(count);
                total = count.ScalarLong();
            }
            var limit = page.Unpaged ? "" : $" LIMIT {page.Size} OFFSET {(long)page.Page * page.Size}";
            var ids = new List<string>();
            using (var command = session.NewCommand($"SELECT c.id FROM collection c WHERE {whereSql} ORDER BY c.name COLLATE NOCASE, c.id{limit}"))
            {
                p.ApplyTo(command);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    ids.Add(reader.GetString(0));
                }
            }
            var content = ids.Select(id => Get(session, id, access)!).ToList();
            return page.Unpaged
                ? ResultPage.Create<Collection>(content, 0, (int)Math.Max(total, 20), total, true)
                : ResultPage.Create<Collection>(content, page.Page, page.Size, total, true);
        }, cancellationToken);
    }

    /// <summary>One collection, null when unknown or not visible</summary>
    public Task<Collection?> GetAsync(string collectionId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Get(session, collectionId, access), cancellationToken);
    }

    /// <summary>The visible collections containing a series (<c>GET /api/v1/series/{id}/collections</c>)</summary>
    public Task<List<Collection>> ListForSeriesAsync(string seriesId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT c.id FROM collection_series cs JOIN collection c ON c.id = cs.collection_id WHERE cs.series_id = $s ORDER BY c.name COLLATE NOCASE");
            command.P("$s", seriesId);
            var ids = new List<string>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    ids.Add(reader.GetString(0));
                }
            }
            return ids.Select(id => Get(session, id, access)).OfType<Collection>().ToList();
        }, cancellationToken);
    }

    /// <summary>Creates a collection; throws <see cref="DataConflictException"/> when the name exists (case-insensitive). Unknown series ids are ignored.</summary>
    public Task<Collection> CreateAsync(CollectionCreation creation, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(creation.Name))
        {
            throw new ArgumentException("name must not be blank");
        }
        return database.WriteAsync(session =>
        {
            var id = Create(session, creation.Name.Trim(), creation.Ordered);
            SetMembers(session, id, creation.SeriesIds);
            Writes.Log(session, ChangeKind.Collection, id);
            return Get(session, id, LibraryAccess.All)!;
        }, cancellationToken);
    }

    /// <summary>Applies a PATCH (null fields kept; seriesIds replaces the members); false when unknown</summary>
    public Task<bool> UpdateAsync(string collectionId, CollectionUpdate update, CancellationToken cancellationToken = default)
    {
        if (update.Name is { } n && string.IsNullOrWhiteSpace(n))
        {
            throw new ArgumentException("name must not be blank");
        }
        return database.WriteAsync(session =>
        {
            var check = session.Command("SELECT 1 FROM collection WHERE id = $id");
            check.P("$id", collectionId);
            if (check.ExecuteScalar() is null)
            {
                return false;
            }
            if (update.Name is { } name)
            {
                var duplicate = session.Command("SELECT 1 FROM collection WHERE name = $n AND id <> $id");
                duplicate.P("$n", name.Trim()).P("$id", collectionId);
                if (duplicate.ExecuteScalar() is not null)
                {
                    throw new DataConflictException("A collection with this name already exists");
                }
            }
            var command = session.Command("UPDATE collection SET name = COALESCE($n, name), ordered = COALESCE($o, ordered), last_modified_date = $now WHERE id = $id");
            command.P("$n", update.Name?.Trim()).P("$o", update.Ordered).P("$now", session.Now()).P("$id", collectionId);
            command.ExecuteNonQuery();
            if (update.SeriesIds is { } seriesIds)
            {
                SetMembers(session, collectionId, seriesIds);
            }
            Writes.Log(session, ChangeKind.Collection, collectionId);
            return true;
        }, cancellationToken);
    }

    /// <summary>Deletes a collection; returns its thumbnail file names, null when unknown</summary>
    public Task<List<string>?> DeleteAsync(string collectionId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var files = LibraryRepository.ThumbnailFiles(session, "SELECT file_name FROM thumbnail WHERE owner_kind = 'collection' AND owner_id = $id", collectionId);
            var command = session.Command("DELETE FROM collection WHERE id = $id");
            command.P("$id", collectionId);
            return command.ExecuteNonQuery() > 0 ? files : null;
        }, cancellationToken);
    }

    /// <summary>For the scanner (ComicInfo <c>SeriesGroup</c>): adds a series to the collection with this name, creating it when needed. Returns the collection id.</summary>
    public Task<string> AddSeriesByNameAsync(string name, string seriesId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var find = session.Command("SELECT id FROM collection WHERE name = $n");
            find.P("$n", name.Trim());
            var id = find.ScalarString() ?? Create(session, name.Trim(), false);
            var insert = session.Command("""
                INSERT OR IGNORE INTO collection_series (collection_id, series_id, number)
                SELECT $c, id, (SELECT COALESCE(MAX(number) + 1, 0) FROM collection_series WHERE collection_id = $c) FROM series WHERE id = $s
                """);
            insert.P("$c", id).P("$s", seriesId);
            if (insert.ExecuteNonQuery() > 0)
            {
                Touch(session, id);
            }
            return id;
        }, cancellationToken);
    }

    private static string Create(DbSession session, string name, bool ordered)
    {
        var duplicate = session.Command("SELECT 1 FROM collection WHERE name = $n");
        duplicate.P("$n", name);
        if (duplicate.ExecuteScalar() is not null)
        {
            throw new DataConflictException("A collection with this name already exists");
        }
        var id = Tsid.New();
        var now = session.Now();
        var command = session.Command("INSERT INTO collection (id, name, ordered, created_date, last_modified_date) VALUES ($id, $n, $o, $now, $now)");
        command.P("$id", id).P("$n", name).P("$o", ordered).P("$now", now);
        command.ExecuteNonQuery();
        return id;
    }

    private static void SetMembers(DbSession session, string collectionId, IReadOnlyList<string> seriesIds)
    {
        var delete = session.Command("DELETE FROM collection_series WHERE collection_id = $c");
        delete.P("$c", collectionId);
        delete.ExecuteNonQuery();
        var insert = session.Command("INSERT OR IGNORE INTO collection_series (collection_id, series_id, number) SELECT $c, id, $n FROM series WHERE id = $s");
        var number = 0;
        foreach (var seriesId in seriesIds)
        {
            insert.Parameters.Clear();
            insert.P("$c", collectionId).P("$n", number).P("$s", seriesId);
            if (insert.ExecuteNonQuery() > 0)
            {
                number++;
            }
        }
        Touch(session, collectionId);
    }

    private static void Touch(DbSession session, string collectionId)
    {
        var command = session.Command("UPDATE collection SET last_modified_date = $now WHERE id = $id");
        command.P("$now", session.Now()).P("$id", collectionId);
        command.ExecuteNonQuery();
        Writes.Log(session, ChangeKind.Collection, collectionId);
    }

    internal static Collection? Get(DbSession session, string collectionId, LibraryAccess access)
    {
        var command = session.Command("SELECT id, name, ordered, created_date, last_modified_date FROM collection WHERE id = $id");
        command.P("$id", collectionId);
        Collection dto;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
            {
                return null;
            }
            dto = new Collection
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                Ordered = reader.Bool(2),
                CreatedDate = reader.Time(3),
                LastModifiedDate = reader.Time(4),
            };
        }
        var p = new SqlParams();
        var c = p.Add(collectionId);
        using var members = session.NewCommand($"""
            SELECT cs.series_id, CASE WHEN {AccessSql.Series(access, p)} THEN 1 ELSE 0 END
            FROM collection_series cs JOIN series s ON s.id = cs.series_id JOIN series_metadata sm ON sm.series_id = s.id
            WHERE cs.collection_id = {c}{(access.IncludeIgnored ? "" : " AND s.ignored = 0")} ORDER BY cs.number
            """);
        p.ApplyTo(members);
        var ids = new List<string>();
        var total = 0;
        using (var reader = members.ExecuteReader())
        {
            while (reader.Read())
            {
                total++;
                if (reader.GetInt32(1) == 1)
                {
                    ids.Add(reader.GetString(0));
                }
            }
        }
        if (!access.IsUnrestricted && ids.Count == 0)
        {
            return null;
        }
        return dto with { SeriesIds = ids, Filtered = ids.Count < total };
    }
}
