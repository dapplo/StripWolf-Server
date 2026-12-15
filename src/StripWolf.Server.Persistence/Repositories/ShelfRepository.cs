using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Shelves (<c>shelf</c>, <c>shelf_label</c>, <c>shelf_library</c>, <c>user_shelf</c>). A shelf holds no series itself: series are on
/// it by their labels (<c>series_sharing_label</c>), so picks follow a series wherever its folder goes. A user given shelves gets
/// their <c>user_sharing</c> rows (Komga's labelsAllow/labelsExclude, enforced by <see cref="AccessSql"/>) derived from them whenever
/// the user's shelves or one of those shelves change.
/// </summary>
public sealed class ShelfRepository(Database database) : IShelfRepository
{
    public Task<List<Shelf>> ListAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session => All(session), cancellationToken);

    public Task<Shelf?> GetAsync(string shelfId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session => Get(session, shelfId), cancellationToken);

    public Task<Shelf> CreateAsync(ShelfCreation creation, CancellationToken cancellationToken = default)
    {
        var name = creation.Name.Trim();
        var labelsAny = ShelfRules.Labels(creation.LabelsAny);
        var labelsNone = ShelfRules.Labels(creation.LabelsNone);
        if (ShelfRules.Problem(name, labelsAny, labelsNone) is { } problem)
        {
            throw new ArgumentException(problem);
        }
        return database.WriteAsync(session =>
        {
            NameIsFree(session, name, null);
            var id = Tsid.New();
            var now = session.Now();
            var insert = session.Command("INSERT INTO shelf (id, name, created_date, last_modified_date) VALUES ($id, $n, $now, $now)");
            insert.P("$id", id).P("$n", name).P("$now", now);
            insert.ExecuteNonQuery();
            SetLabels(session, id, labelsAny, labelsNone);
            SetLibraries(session, id, creation.LibraryIds);
            return Get(session, id)!;
        }, cancellationToken);
    }

    public Task<List<string>?> UpdateAsync(string shelfId, ShelfUpdate update, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            if (Get(session, shelfId) is not { } shelf)
            {
                return null;
            }
            var name = update.Name?.Trim() ?? shelf.Name;
            var labelsAny = update.LabelsAny is null ? shelf.LabelsAny : ShelfRules.Labels(update.LabelsAny);
            var labelsNone = update.LabelsNone is null ? shelf.LabelsNone : ShelfRules.Labels(update.LabelsNone);
            if (ShelfRules.Problem(name, labelsAny, labelsNone) is { } problem)
            {
                throw new ArgumentException(problem);
            }
            NameIsFree(session, name, shelfId);
            var command = session.Command("UPDATE shelf SET name = $n, last_modified_date = $now WHERE id = $id");
            command.P("$n", name).P("$now", session.Now()).P("$id", shelfId);
            command.ExecuteNonQuery();
            SetLabels(session, shelfId, labelsAny, labelsNone);
            if (update.LibraryIds is { } libraryIds)
            {
                SetLibraries(session, shelfId, libraryIds);
            }
            if (update.LabelsAny is null && update.LabelsNone is null)
            {
                return [];
            }
            // the users given this shelf see by its labels: derive their labels again
            foreach (var userId in shelf.UserIds)
            {
                DeriveUserLabels(session, userId);
            }
            return shelf.UserIds.ToList();
        }, cancellationToken);
    }

    public Task<bool> DeleteAsync(string shelfId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            if (Get(session, shelfId) is not { } shelf)
            {
                return false;
            }
            if (shelf.UserIds.Count > 0)
            {
                throw new DataConflictException("The shelf is given to users; take it away from them first");
            }
            var delete = session.Command("DELETE FROM shelf WHERE id = $id");
            delete.P("$id", shelfId);
            delete.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    public Task<int?> AddSeriesAsync(string shelfId, IReadOnlyCollection<string> seriesIds, string? label, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync<int?>(session =>
        {
            if (Get(session, shelfId) is not { } shelf)
            {
                return null;
            }
            var chosen = label is null ? shelf.LabelsAny[0] : label.Trim().ToLowerInvariant();
            if (!shelf.LabelsAny.Contains(chosen, StringComparer.Ordinal))
            {
                throw new ArgumentException("The label is not one of the shelf's labels");
            }
            var changed = 0;
            foreach (var seriesId in seriesIds.Distinct(StringComparer.Ordinal))
            {
                var insert = session.Command("""
                    INSERT OR IGNORE INTO series_sharing_label (series_id, label) SELECT id, $l FROM series WHERE id = $s
                    """);
                insert.P("$s", seriesId).P("$l", chosen);
                if (insert.ExecuteNonQuery() > 0)
                {
                    SeriesChanged(session, seriesId);
                    changed++;
                }
            }
            return changed;
        }, cancellationToken);
    }

    public Task<int?> RemoveSeriesAsync(string shelfId, IReadOnlyCollection<string> seriesIds, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync<int?>(session =>
        {
            if (Get(session, shelfId) is not { } shelf)
            {
                return null;
            }
            var changed = 0;
            foreach (var seriesId in seriesIds.Distinct(StringComparer.Ordinal))
            {
                var delete = session.Command("DELETE FROM series_sharing_label WHERE series_id = $s AND label IN (SELECT value FROM json_each($labels))");
                delete.P("$s", seriesId).P("$labels", Db.JsonArray(shelf.LabelsAny));
                if (delete.ExecuteNonQuery() > 0)
                {
                    SeriesChanged(session, seriesId);
                    changed++;
                }
            }
            return changed;
        }, cancellationToken);
    }

    public Task<List<Shelf>> ListForSeriesAsync(string seriesId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var library = session.Command("SELECT library_id FROM series WHERE id = $s");
            library.P("$s", seriesId);
            if (library.ExecuteScalar() is not string libraryId)
            {
                return [];
            }
            var labels = new List<string>();
            var select = session.Command("SELECT label FROM series_sharing_label WHERE series_id = $s");
            select.P("$s", seriesId);
            using (var reader = select.ExecuteReader())
            {
                while (reader.Read())
                {
                    labels.Add(reader.GetString(0));
                }
            }
            return All(session).Where(shelf => shelf.Holds(labels, libraryId)).ToList();
        }, cancellationToken);
    }

    public Task<List<string>> ListForUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT us.shelf_id FROM user_shelf us JOIN shelf s ON s.id = us.shelf_id WHERE us.user_id = $u ORDER BY s.name");
            command.P("$u", userId);
            var ids = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
            return ids;
        }, cancellationToken);
    }

    public Task<bool> SetForUserAsync(string userId, IReadOnlyCollection<string> shelfIds, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var user = session.Command("SELECT 1 FROM \"user\" WHERE id = $u");
            user.P("$u", userId);
            if (user.ExecuteScalar() is null)
            {
                return false;
            }
            var known = All(session).Select(shelf => shelf.Id).ToHashSet(StringComparer.Ordinal);
            if (shelfIds.FirstOrDefault(id => !known.Contains(id)) is { } unknown)
            {
                throw new ArgumentException($"Unknown shelf {unknown}");
            }
            var had = session.Command("SELECT 1 FROM user_shelf WHERE user_id = $u LIMIT 1");
            had.P("$u", userId);
            if (shelfIds.Count == 0 && had.ExecuteScalar() is null)
            {
                // sees everything already: labels set through the Komga API stay as they are
                return true;
            }
            var delete = session.Command("DELETE FROM user_shelf WHERE user_id = $u");
            delete.P("$u", userId);
            delete.ExecuteNonQuery();
            var insert = session.Command("INSERT OR IGNORE INTO user_shelf (user_id, shelf_id) VALUES ($u, $s)");
            foreach (var shelfId in shelfIds)
            {
                insert.Parameters.Clear();
                insert.P("$u", userId).P("$s", shelfId);
                insert.ExecuteNonQuery();
            }
            DeriveUserLabels(session, userId);
            var touch = session.Command("UPDATE \"user\" SET last_modified_date = $now WHERE id = $u");
            touch.P("$now", session.Now()).P("$u", userId);
            touch.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// A user's labelsAllow/labelsExclude from their shelves: every wanted label of them and every left-out label. Without shelves
    /// both are cleared (everything). Komga's rule is per user, so a left-out label of one shelf applies to the user's others too.
    /// </summary>
    private static void DeriveUserLabels(DbSession session, string userId)
    {
        var delete = session.Command("DELETE FROM user_sharing WHERE user_id = $u");
        delete.P("$u", userId);
        delete.ExecuteNonQuery();
        var insert = session.Command("""
            INSERT OR IGNORE INTO user_sharing (user_id, allow, label)
            SELECT $u, CASE sl.kind WHEN 'ANY' THEN 1 ELSE 0 END, sl.label
            FROM user_shelf us JOIN shelf_label sl ON sl.shelf_id = us.shelf_id
            WHERE us.user_id = $u
            """);
        insert.P("$u", userId);
        insert.ExecuteNonQuery();
    }

    public Task<List<GoneSeries>?> ListGoneAsync(string shelfId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session => Get(session, shelfId) is { } shelf ? GoneSeriesSql.All(session).Where(g => g.WasOn(shelf)).ToList() : null,
            cancellationToken);

    public Task<bool> DismissGoneAsync(string goneId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var delete = session.Command("DELETE FROM gone_series WHERE id = $id");
            delete.P("$id", goneId);
            return delete.ExecuteNonQuery() > 0;
        }, cancellationToken);
    }

    private static void SeriesChanged(DbSession session, string seriesId)
    {
        var touch = session.Command("UPDATE series_metadata SET last_modified_date = $now WHERE series_id = $s");
        touch.P("$now", session.Now()).P("$s", seriesId);
        touch.ExecuteNonQuery();
        Writes.Log(session, ChangeKind.Series, seriesId);
        // books carry their series' visibility: clients that sync books learn about them too
        Writes.LogBooksOfSeries(session, seriesId);
    }

    private static void NameIsFree(DbSession session, string name, string? exceptId)
    {
        var duplicate = session.Command("SELECT 1 FROM shelf WHERE name = $n AND ($id IS NULL OR id <> $id)");
        duplicate.P("$n", name).P("$id", exceptId);
        if (duplicate.ExecuteScalar() is not null)
        {
            throw new DataConflictException("A shelf with this name already exists");
        }
    }

    private static void SetLabels(DbSession session, string shelfId, IReadOnlyList<string> labelsAny, IReadOnlyList<string> labelsNone)
    {
        var delete = session.Command("DELETE FROM shelf_label WHERE shelf_id = $id");
        delete.P("$id", shelfId);
        delete.ExecuteNonQuery();
        var insert = session.Command("INSERT OR IGNORE INTO shelf_label (shelf_id, kind, label) VALUES ($id, $k, $l)");
        foreach (var (kind, labels) in new[] { ("ANY", labelsAny), ("NONE", labelsNone) })
        {
            foreach (var label in labels)
            {
                insert.Parameters.Clear();
                insert.P("$id", shelfId).P("$k", kind).P("$l", label);
                insert.ExecuteNonQuery();
            }
        }
    }

    private static void SetLibraries(DbSession session, string shelfId, IReadOnlyCollection<string> libraryIds)
    {
        var delete = session.Command("DELETE FROM shelf_library WHERE shelf_id = $id");
        delete.P("$id", shelfId);
        delete.ExecuteNonQuery();
        var insert = session.Command("INSERT OR IGNORE INTO shelf_library (shelf_id, library_id) SELECT $id, id FROM library WHERE id = $l");
        foreach (var libraryId in libraryIds)
        {
            insert.Parameters.Clear();
            insert.P("$id", shelfId).P("$l", libraryId);
            insert.ExecuteNonQuery();
        }
    }

    private static Shelf? Get(DbSession session, string shelfId) => Read(session, shelfId).FirstOrDefault();

    private static List<Shelf> All(DbSession session) => Read(session, null);

    /// <summary>Shelves (one or all) with their labels, libraries and users, by name; four small queries</summary>
    private static List<Shelf> Read(DbSession session, string? shelfId)
    {
        var shelves = new List<Shelf>();
        var select = session.Command("SELECT id, name, created_date, last_modified_date FROM shelf WHERE $id IS NULL OR id = $id ORDER BY name");
        select.P("$id", shelfId);
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                shelves.Add(new Shelf { Id = reader.GetString(0), Name = reader.GetString(1), CreatedDate = reader.Time(2), LastModifiedDate = reader.Time(3) });
            }
        }
        if (shelves.Count == 0)
        {
            return shelves;
        }
        var any = Group(session, "SELECT shelf_id, label FROM shelf_label WHERE kind = 'ANY' AND ($id IS NULL OR shelf_id = $id) ORDER BY label", shelfId);
        var none = Group(session, "SELECT shelf_id, label FROM shelf_label WHERE kind = 'NONE' AND ($id IS NULL OR shelf_id = $id) ORDER BY label", shelfId);
        var libraries = Group(session, "SELECT shelf_id, library_id FROM shelf_library WHERE $id IS NULL OR shelf_id = $id ORDER BY library_id", shelfId);
        var users = Group(session, "SELECT shelf_id, user_id FROM user_shelf WHERE $id IS NULL OR shelf_id = $id ORDER BY user_id", shelfId);
        return shelves.Select(shelf => shelf with
        {
            LabelsAny = any.GetValueOrDefault(shelf.Id) ?? [],
            LabelsNone = none.GetValueOrDefault(shelf.Id) ?? [],
            LibraryIds = libraries.GetValueOrDefault(shelf.Id) ?? [],
            UserIds = users.GetValueOrDefault(shelf.Id) ?? [],
        }).ToList();
    }

    private static Dictionary<string, List<string>> Group(DbSession session, string sql, string? shelfId)
    {
        var command = session.Command(sql);
        command.P("$id", shelfId);
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var key = reader.GetString(0);
            if (!map.TryGetValue(key, out var list))
            {
                map[key] = list = [];
            }
            list.Add(reader.GetString(1));
        }
        return map;
    }
}
