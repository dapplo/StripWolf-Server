using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>Reads shelves with their rule (<c>shelf_label</c>, <c>shelf_term</c>), libraries and users</summary>
internal static class ShelvesSql
{
    /// <summary>One shelf (by id) or all, sorted by name; a few small queries</summary>
    public static List<Shelf> Read(DbSession session, string? shelfId)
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
        return shelves.Count == 0 ? shelves : Fill(session, shelves, shelfId, null);
    }

    /// <summary>The shelves a user is limited to (empty: none), sorted by name</summary>
    public static List<Shelf> ForUser(DbSession session, string userId)
    {
        var shelves = new List<Shelf>();
        var select = session.Command("""
            SELECT s.id, s.name, s.created_date, s.last_modified_date FROM user_shelf us JOIN shelf s ON s.id = us.shelf_id
            WHERE us.user_id = $u ORDER BY s.name
            """);
        select.P("$u", userId);
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                shelves.Add(new Shelf { Id = reader.GetString(0), Name = reader.GetString(1), CreatedDate = reader.Time(2), LastModifiedDate = reader.Time(3) });
            }
        }
        return shelves.Count == 0 ? shelves : Fill(session, shelves, null, userId);
    }

    private static List<Shelf> Fill(DbSession session, List<Shelf> shelves, string? shelfId, string? userId)
    {
        // the shelves to fill: one, those of a user, or all
        const string Of = "($id IS NULL OR shelf_id = $id) AND ($u IS NULL OR shelf_id IN (SELECT shelf_id FROM user_shelf WHERE user_id = $u))";
        var labels = Group(session, $"SELECT shelf_id, kind, label FROM shelf_label WHERE {Of} ORDER BY label", shelfId, userId);
        var terms = Group(session, $"SELECT shelf_id, field || ' ' || kind, value FROM shelf_term WHERE {Of} ORDER BY value", shelfId, userId);
        var libraries = Group(session, $"SELECT shelf_id, '', library_id FROM shelf_library WHERE {Of} ORDER BY library_id", shelfId, userId);
        var users = Group(session, $"SELECT shelf_id, '', user_id FROM user_shelf WHERE {Of} ORDER BY user_id", shelfId, userId);
        IReadOnlyList<string> Get(Dictionary<(string, string), List<string>> map, string id, string key) => map.GetValueOrDefault((id, key)) ?? [];
        return shelves.Select(shelf => shelf with
        {
            LabelsAny = Get(labels, shelf.Id, "ANY"),
            LabelsNone = Get(labels, shelf.Id, "NONE"),
            GenresAny = Get(terms, shelf.Id, "GENRE ANY"),
            GenresNone = Get(terms, shelf.Id, "GENRE NONE"),
            TagsAny = Get(terms, shelf.Id, "TAG ANY"),
            TagsNone = Get(terms, shelf.Id, "TAG NONE"),
            LibraryIds = Get(libraries, shelf.Id, ""),
            UserIds = Get(users, shelf.Id, ""),
        }).ToList();
    }

    private static Dictionary<(string, string), List<string>> Group(DbSession session, string sql, string? shelfId, string? userId)
    {
        var command = session.Command(sql);
        command.P("$id", shelfId).P("$u", userId);
        var map = new Dictionary<(string, string), List<string>>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var key = (reader.GetString(0), reader.GetString(1));
            if (!map.TryGetValue(key, out var list))
            {
                map[key] = list = [];
            }
            list.Add(reader.GetString(2));
        }
        return map;
    }
}
