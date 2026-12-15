using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Shelves (<c>shelf</c>, <c>shelf_label</c>, <c>shelf_term</c>, <c>shelf_library</c>, <c>user_shelf</c>). A shelf holds no series
/// itself: series are on it by their labels (<c>series_sharing_label</c>), genres and tags, so picks follow a series wherever its
/// folder goes. A user given shelves sees by those shelves' rules (<see cref="AccessSql"/>, through <c>User.Shelves</c>); their
/// <c>user_sharing</c> rows (Komga's labelsAllow/labelsExclude) are derived from the shelves' labels for Komga clients to show.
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
        var rule = new Shelf
        {
            LabelsAny = ShelfRules.Labels(creation.LabelsAny),
            LabelsNone = ShelfRules.Labels(creation.LabelsNone),
            GenresAny = ShelfRules.Labels(creation.GenresAny),
            GenresNone = ShelfRules.Labels(creation.GenresNone),
            TagsAny = ShelfRules.Labels(creation.TagsAny),
            TagsNone = ShelfRules.Labels(creation.TagsNone),
        };
        if (ShelfRules.Problem(name, rule) is { } problem)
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
            SetRule(session, id, rule);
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
            var rule = shelf with
            {
                LabelsAny = update.LabelsAny is null ? shelf.LabelsAny : ShelfRules.Labels(update.LabelsAny),
                LabelsNone = update.LabelsNone is null ? shelf.LabelsNone : ShelfRules.Labels(update.LabelsNone),
                GenresAny = update.GenresAny is null ? shelf.GenresAny : ShelfRules.Labels(update.GenresAny),
                GenresNone = update.GenresNone is null ? shelf.GenresNone : ShelfRules.Labels(update.GenresNone),
                TagsAny = update.TagsAny is null ? shelf.TagsAny : ShelfRules.Labels(update.TagsAny),
                TagsNone = update.TagsNone is null ? shelf.TagsNone : ShelfRules.Labels(update.TagsNone),
            };
            if (ShelfRules.Problem(name, rule) is { } problem)
            {
                throw new ArgumentException(problem);
            }
            NameIsFree(session, name, shelfId);
            var command = session.Command("UPDATE shelf SET name = $n, last_modified_date = $now WHERE id = $id");
            command.P("$n", name).P("$now", session.Now()).P("$id", shelfId);
            command.ExecuteNonQuery();
            SetRule(session, shelfId, rule);
            if (update.LibraryIds is { } libraryIds)
            {
                SetLibraries(session, shelfId, libraryIds);
            }
            if (!update.ChangesRule)
            {
                return [];
            }
            // the users given this shelf see by its rule: their clients must learn what changed, and their labels are derived again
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
            if (!shelf.CanPick)
            {
                throw new ArgumentException("The shelf shows series by genres or tags only; give it a label to put series on it by hand");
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
            var genres = new List<string>();
            var tags = new List<string>();
            var select = session.Command("""
                SELECT 0, label FROM series_sharing_label WHERE series_id = $s
                UNION ALL SELECT 1, genre FROM series_genre WHERE series_id = $s
                UNION ALL SELECT 2, tag FROM series_tag WHERE series_id = $s
                UNION ALL SELECT 2, tag FROM series_books_tag WHERE series_id = $s
                """);
            select.P("$s", seriesId);
            using (var reader = select.ExecuteReader())
            {
                while (reader.Read())
                {
                    (reader.GetInt32(0) switch { 0 => labels, 1 => genres, _ => tags }).Add(reader.GetString(1));
                }
            }
            return All(session).Where(shelf => shelf.Holds(labels, genres, tags, libraryId)).ToList();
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

    private static void SetRule(DbSession session, string shelfId, Shelf rule)
    {
        var delete = session.Command("DELETE FROM shelf_label WHERE shelf_id = $id; DELETE FROM shelf_term WHERE shelf_id = $id");
        delete.P("$id", shelfId);
        delete.ExecuteNonQuery();
        var insertLabel = session.Command("INSERT OR IGNORE INTO shelf_label (shelf_id, kind, label) VALUES ($id, $k, $l)");
        foreach (var (kind, labels) in new[] { ("ANY", rule.LabelsAny), ("NONE", rule.LabelsNone) })
        {
            foreach (var label in labels)
            {
                insertLabel.Parameters.Clear();
                insertLabel.P("$id", shelfId).P("$k", kind).P("$l", label);
                insertLabel.ExecuteNonQuery();
            }
        }
        var insertTerm = session.Command("INSERT OR IGNORE INTO shelf_term (shelf_id, field, kind, value) VALUES ($id, $f, $k, $v)");
        foreach (var (field, kind, values) in new[]
        {
            ("GENRE", "ANY", rule.GenresAny), ("GENRE", "NONE", rule.GenresNone), ("TAG", "ANY", rule.TagsAny), ("TAG", "NONE", rule.TagsNone),
        })
        {
            foreach (var value in values)
            {
                insertTerm.Parameters.Clear();
                insertTerm.P("$id", shelfId).P("$f", field).P("$k", kind).P("$v", value);
                insertTerm.ExecuteNonQuery();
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

    private static Shelf? Get(DbSession session, string shelfId) => ShelvesSql.Read(session, shelfId).FirstOrDefault();

    private static List<Shelf> All(DbSession session) => ShelvesSql.Read(session, null);
}
