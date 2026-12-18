using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Read lists of books (Komga's <c>/api/v1/readlists</c>). Members keep their order. A caller with restricted access sees only
/// read lists with at least one visible book, and only those books (<c>filtered</c> = true when some were hidden).
/// </summary>
public sealed class ReadListRepository(Database database) : IReadListRepository
{
    /// <summary>Visible read lists sorted by name, optionally only those with books of <paramref name="libraryIds"/> or whose name contains <paramref name="search"/></summary>
    public Task<ResultPage<ReadList>> ListAsync(LibraryAccess access, PageRequest page, string? search = null, IReadOnlyCollection<string>? libraryIds = null, Shelf? shelf = null, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            // the filters pick the lists (one of their series in these libraries / on this shelf); the lists keep showing all the caller may see
            var scoped = shelf is null ? access.Narrow(libraryIds) : access.Narrow(libraryIds).Within(shelf);
            var p = new SqlParams();
            var where = new List<string>();
            if (!scoped.IsUnrestricted)
            {
                where.Add($"rl.id IN (SELECT rb.readlist_id FROM readlist_book rb JOIN book b ON b.id = rb.book_id JOIN series_metadata sm ON sm.series_id = b.series_id WHERE {AccessSql.Books(scoped, p)})");
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                where.Add($"instr(lower(rl.name), lower({p.Add(search.Trim())})) > 0");
            }
            var whereSql = where.Count == 0 ? "1" : string.Join(" AND ", where);
            long total;
            using (var count = session.NewCommand($"SELECT COUNT(*) FROM readlist rl WHERE {whereSql}"))
            {
                p.ApplyTo(count);
                total = count.ScalarLong();
            }
            var limit = page.Unpaged ? "" : $" LIMIT {page.Size} OFFSET {(long)page.Page * page.Size}";
            var ids = new List<string>();
            using (var command = session.NewCommand($"SELECT rl.id FROM readlist rl WHERE {whereSql} ORDER BY rl.name COLLATE NOCASE, rl.id{limit}"))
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
                ? ResultPage.Create<ReadList>(content, 0, (int)Math.Max(total, 20), total, true)
                : ResultPage.Create<ReadList>(content, page.Page, page.Size, total, true);
        }, cancellationToken);
    }

    /// <summary>One read list, null when unknown or not visible</summary>
    public Task<ReadList?> GetAsync(string readListId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Get(session, readListId, access), cancellationToken);
    }

    /// <summary>The visible read lists containing a book (<c>GET /api/v1/books/{id}/readlists</c>)</summary>
    public Task<List<ReadList>> ListForBookAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT rl.id FROM readlist_book rb JOIN readlist rl ON rl.id = rb.readlist_id WHERE rb.book_id = $b ORDER BY rl.name COLLATE NOCASE");
            command.P("$b", bookId);
            var ids = new List<string>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    ids.Add(reader.GetString(0));
                }
            }
            return ids.Select(id => Get(session, id, access)).OfType<ReadList>().ToList();
        }, cancellationToken);
    }

    /// <summary>Creates a read list; throws <see cref="DataConflictException"/> when the name exists (case-insensitive). Unknown book ids are ignored.</summary>
    public Task<ReadList> CreateAsync(ReadListCreation creation, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(creation.Name))
        {
            throw new ArgumentException("name must not be blank");
        }
        return database.WriteAsync(session =>
        {
            var id = Create(session, creation.Name.Trim(), creation.Summary, creation.Ordered);
            SetMembers(session, id, creation.BookIds);
            return Get(session, id, LibraryAccess.All)!;
        }, cancellationToken);
    }

    /// <summary>Applies a PATCH (null fields kept; bookIds replaces the members); false when unknown</summary>
    public Task<bool> UpdateAsync(string readListId, ReadListUpdate update, CancellationToken cancellationToken = default)
    {
        if (update.Name is { } n && string.IsNullOrWhiteSpace(n))
        {
            throw new ArgumentException("name must not be blank");
        }
        return database.WriteAsync(session =>
        {
            var check = session.Command("SELECT 1 FROM readlist WHERE id = $id");
            check.P("$id", readListId);
            if (check.ExecuteScalar() is null)
            {
                return false;
            }
            if (update.Name is { } name)
            {
                var duplicate = session.Command("SELECT 1 FROM readlist WHERE name = $n AND id <> $id");
                duplicate.P("$n", name.Trim()).P("$id", readListId);
                if (duplicate.ExecuteScalar() is not null)
                {
                    throw new DataConflictException("A read list with this name already exists");
                }
            }
            var command = session.Command("""
                UPDATE readlist SET name = COALESCE($n, name), summary = COALESCE($s, summary), ordered = COALESCE($o, ordered), last_modified_date = $now WHERE id = $id
                """);
            command.P("$n", update.Name?.Trim()).P("$s", update.Summary).P("$o", update.Ordered).P("$now", session.Now()).P("$id", readListId);
            command.ExecuteNonQuery();
            if (update.BookIds is { } bookIds)
            {
                SetMembers(session, readListId, bookIds);
            }
            Writes.Log(session, ChangeKind.ReadList, readListId);
            return true;
        }, cancellationToken);
    }

    /// <summary>Deletes a read list; returns its thumbnail file names, null when unknown</summary>
    public Task<List<string>?> DeleteAsync(string readListId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var files = LibraryRepository.ThumbnailFiles(session, "SELECT file_name FROM thumbnail WHERE owner_kind = 'readlist' AND owner_id = $id", readListId);
            var command = session.Command("DELETE FROM readlist WHERE id = $id");
            command.P("$id", readListId);
            return command.ExecuteNonQuery() > 0 ? files : null;
        }, cancellationToken);
    }

    /// <summary>
    /// For the scanner (ComicInfo <c>StoryArc</c>/<c>StoryArcNumber</c>, <c>AlternateSeries</c>/<c>AlternateNumber</c>): adds a book to the
    /// read list with this name, creating it when needed. With <paramref name="number"/> the book takes that position when it is free,
    /// otherwise it goes to the end. Returns the read list id.
    /// </summary>
    public Task<string> AddBookByNameAsync(string name, string bookId, int? number = null, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var find = session.Command("SELECT id FROM readlist WHERE name = $n");
            find.P("$n", name.Trim());
            var id = find.ScalarString() ?? Create(session, name.Trim(), "", true);
            var insert = session.Command("""
                INSERT INTO readlist_book (readlist_id, book_id, number)
                SELECT $r, b.id, CASE WHEN $num IS NOT NULL AND NOT EXISTS (SELECT 1 FROM readlist_book WHERE readlist_id = $r AND number = $num) THEN $num
                    ELSE (SELECT COALESCE(MAX(number) + 1, 0) FROM readlist_book WHERE readlist_id = $r) END
                FROM book b WHERE b.id = $b
                ON CONFLICT (readlist_id, book_id) DO UPDATE SET number = CASE
                    WHEN $num IS NOT NULL AND NOT EXISTS (SELECT 1 FROM readlist_book WHERE readlist_id = $r AND number = $num) THEN $num ELSE number END
                """);
            insert.P("$r", id).P("$b", bookId).P("$num", number);
            if (insert.ExecuteNonQuery() > 0)
            {
                Touch(session, id);
            }
            return id;
        }, cancellationToken);
    }

    private static string Create(DbSession session, string name, string summary, bool ordered)
    {
        var duplicate = session.Command("SELECT 1 FROM readlist WHERE name = $n");
        duplicate.P("$n", name);
        if (duplicate.ExecuteScalar() is not null)
        {
            throw new DataConflictException("A read list with this name already exists");
        }
        var id = Tsid.New();
        var now = session.Now();
        var command = session.Command("INSERT INTO readlist (id, name, summary, ordered, created_date, last_modified_date) VALUES ($id, $n, $s, $o, $now, $now)");
        command.P("$id", id).P("$n", name).P("$s", summary).P("$o", ordered).P("$now", now);
        command.ExecuteNonQuery();
        Writes.Log(session, ChangeKind.ReadList, id);
        return id;
    }

    private static void SetMembers(DbSession session, string readListId, IReadOnlyList<string> bookIds)
    {
        var delete = session.Command("DELETE FROM readlist_book WHERE readlist_id = $r");
        delete.P("$r", readListId);
        delete.ExecuteNonQuery();
        var insert = session.Command("INSERT OR IGNORE INTO readlist_book (readlist_id, book_id, number) SELECT $r, id, $n FROM book WHERE id = $b");
        var number = 0;
        foreach (var bookId in bookIds)
        {
            insert.Parameters.Clear();
            insert.P("$r", readListId).P("$n", number).P("$b", bookId);
            if (insert.ExecuteNonQuery() > 0)
            {
                number++;
            }
        }
        Touch(session, readListId);
    }

    private static void Touch(DbSession session, string readListId)
    {
        var command = session.Command("UPDATE readlist SET last_modified_date = $now WHERE id = $id");
        command.P("$now", session.Now()).P("$id", readListId);
        command.ExecuteNonQuery();
        Writes.Log(session, ChangeKind.ReadList, readListId);
    }

    internal static ReadList? Get(DbSession session, string readListId, LibraryAccess access)
    {
        var command = session.Command("SELECT id, name, summary, ordered, created_date, last_modified_date FROM readlist WHERE id = $id");
        command.P("$id", readListId);
        ReadList dto;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
            {
                return null;
            }
            dto = new ReadList
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                Summary = reader.GetString(2),
                Ordered = reader.Bool(3),
                CreatedDate = reader.Time(4),
                LastModifiedDate = reader.Time(5),
            };
        }
        var p = new SqlParams();
        var r = p.Add(readListId);
        using var members = session.NewCommand($"""
            SELECT rb.book_id, CASE WHEN {AccessSql.Books(access, p)} THEN 1 ELSE 0 END
            FROM readlist_book rb JOIN book b ON b.id = rb.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE rb.readlist_id = {r}{(access.IncludeIgnored ? "" : " AND b.ignored_reason IS NULL")} ORDER BY rb.number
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
        return dto with { BookIds = ids, Filtered = ids.Count < total };
    }
}
