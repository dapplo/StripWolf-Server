using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>Whose thumbnail it is</summary>
public enum ThumbnailOwner
{
    Book,
    Series,
    ReadList,
    Collection,
}

/// <summary>Thumbnail types (Komga's names)</summary>
public static class ThumbnailType
{
    public const string Generated = "GENERATED";
    public const string Sidecar = "SIDECAR";
    public const string UserUploaded = "USER_UPLOADED";
}

/// <summary>
/// A stored thumbnail. <see cref="FileName"/> is relative to <c>DataPath/thumbnails/</c>; <see cref="Id"/> changes whenever the image
/// changes, so it doubles as the ETag.
/// </summary>
public sealed record ThumbnailRecord(
    string Id,
    ThumbnailOwner Owner,
    string OwnerId,
    string Type,
    bool Selected,
    string FileName,
    string MediaType,
    long FileSize,
    int Width,
    int Height,
    DateTime LastModified)
{
    public ThumbnailBookDto ToBookDto() => new(Id, OwnerId, Type, Selected, MediaType, FileSize, Width, Height);

    public ThumbnailSeriesDto ToSeriesDto() => new(Id, OwnerId, Type, Selected, MediaType, FileSize, Width, Height);

    public ThumbnailReadListDto ToReadListDto() => new(Id, OwnerId, Type, Selected, MediaType, FileSize, Width, Height);

    public ThumbnailSeriesCollectionDto ToCollectionDto() => new(Id, OwnerId, Type, Selected, MediaType, FileSize, Width, Height);
}

/// <summary>A thumbnail to store</summary>
public sealed record NewThumbnail(string Type, string FileName, string MediaType, long FileSize, int Width, int Height);

/// <summary>Result of adding a thumbnail: the new row and the files of rows it replaced (delete them from disk)</summary>
public sealed record ThumbnailAdded(ThumbnailRecord Thumbnail, IReadOnlyList<string> RemovedFiles);

/// <summary>The library image file a SIDECAR thumbnail was made from, with the size and time it had then</summary>
public sealed record SidecarSource(string Path, long Size, DateTime Modified);

/// <summary>A stored SIDECAR thumbnail (local artwork) of a series or book, for diffing against the files a scan found</summary>
public sealed record SidecarRow(string Id, ThumbnailOwner Owner, string OwnerId, bool Selected, string SourcePath, long SourceSize, string SourceModified)
{
    /// <summary>The file still has the size and time (to the stored millisecond) it had when the thumbnail was made</summary>
    public bool IsSameFile(long size, DateTime modified) => SourceSize == size && SourceModified == Db.Ts(modified);
}

/// <summary>Thumbnail rows of books, series, read lists and collections (the images are files managed by the host)</summary>
public sealed class ThumbnailRepository(Database database)
{
    private const string Columns = "id, owner_kind, owner_id, type, selected, file_name, media_type, file_size, width, height, last_modified_date";

    /// <summary>
    /// Adds a thumbnail. With <paramref name="select"/> it becomes the selected one (others are unselected); with
    /// <paramref name="replaceSameType"/> the owner's other thumbnails of the same type are removed (a regenerated cover replaces the old one).
    /// The first thumbnail of an owner is always selected.
    /// </summary>
    public Task<ThumbnailAdded> AddAsync(ThumbnailOwner owner, string ownerId, NewThumbnail thumbnail, bool select = true, bool replaceSameType = true, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var kind = Kind(owner);
            var removed = new List<string>();
            if (replaceSameType)
            {
                var delete = session.Command("DELETE FROM thumbnail WHERE owner_kind = $k AND owner_id = $o AND type = $t RETURNING file_name");
                delete.P("$k", kind).P("$o", ownerId).P("$t", thumbnail.Type);
                using var reader = delete.ExecuteReader();
                while (reader.Read())
                {
                    removed.Add(reader.GetString(0));
                }
            }
            var any = session.Command("SELECT COUNT(*) FROM thumbnail WHERE owner_kind = $k AND owner_id = $o AND selected = 1");
            any.P("$k", kind).P("$o", ownerId);
            var selected = select || any.ScalarLong() == 0;
            if (selected)
            {
                var unselect = session.Command("UPDATE thumbnail SET selected = 0 WHERE owner_kind = $k AND owner_id = $o");
                unselect.P("$k", kind).P("$o", ownerId);
                unselect.ExecuteNonQuery();
            }
            var id = Tsid.New();
            var now = session.Now();
            var insert = session.Command("""
                INSERT INTO thumbnail (id, owner_kind, owner_id, type, selected, file_name, media_type, file_size, width, height, created_date, last_modified_date)
                VALUES ($id, $k, $o, $t, $s, $f, $m, $size, $w, $h, $now, $now)
                """);
            insert.P("$id", id).P("$k", kind).P("$o", ownerId).P("$t", thumbnail.Type).P("$s", selected).P("$f", thumbnail.FileName)
                .P("$m", thumbnail.MediaType).P("$size", thumbnail.FileSize).P("$w", thumbnail.Width).P("$h", thumbnail.Height).P("$now", now);
            insert.ExecuteNonQuery();
            LogOwner(session, owner, ownerId);
            return new ThumbnailAdded(new ThumbnailRecord(id, owner, ownerId, thumbnail.Type, selected, thumbnail.FileName, thumbnail.MediaType,
                thumbnail.FileSize, thumbnail.Width, thumbnail.Height, now), removed);
        }, cancellationToken);
    }

    /// <summary>The SIDECAR thumbnails of the series and books of a library (one indexed query; the scan diffs them in memory)</summary>
    public Task<List<SidecarRow>> ListSidecarsAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT t.id, t.owner_kind, t.owner_id, t.selected, t.source_path, t.source_size, t.source_modified
                FROM thumbnail t
                WHERE t.type = 'SIDECAR' AND t.source_path IS NOT NULL
                  AND ((t.owner_kind = 'book' AND t.owner_id IN (SELECT id FROM book WHERE library_id = $l))
                    OR (t.owner_kind = 'series' AND t.owner_id IN (SELECT id FROM series WHERE library_id = $l)))
                """);
            command.P("$l", libraryId);
            var list = new List<SidecarRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SidecarRow(reader.GetString(0), reader.GetString(1) == "book" ? ThumbnailOwner.Book : ThumbnailOwner.Series, reader.GetString(2),
                    reader.Bool(3), reader.GetString(4), reader.Long(5), reader.Str(6)));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>
    /// Stores the thumbnail made from a local artwork file, replacing the owner's SIDECAR row of the same file (Komga: "delete existing
    /// thumbnail with the same url"). It is selected when the row it replaces was, or, with <paramref name="selectIfNoneOrGenerated"/>
    /// (the owner's first artwork file), when the owner has no selected thumbnail or a generated one (Komga's
    /// <c>MarkSelectedPreference.IF_NONE_OR_GENERATED</c>): an uploaded poster the admin chose stays selected.
    /// </summary>
    public Task<ThumbnailAdded> PutSidecarAsync(ThumbnailOwner owner, string ownerId, NewThumbnail thumbnail, SidecarSource source, bool selectIfNoneOrGenerated,
        CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var kind = Kind(owner);
            var removed = new List<string>();
            var wasSelected = false;
            var delete = session.Command("DELETE FROM thumbnail WHERE owner_kind = $k AND owner_id = $o AND type = 'SIDECAR' AND source_path = $p RETURNING file_name, selected");
            delete.P("$k", kind).P("$o", ownerId).P("$p", source.Path);
            using (var reader = delete.ExecuteReader())
            {
                while (reader.Read())
                {
                    removed.Add(reader.GetString(0));
                    wasSelected |= reader.Bool(1);
                }
            }
            var selected = wasSelected;
            if (!selected && selectIfNoneOrGenerated)
            {
                var current = session.Command("SELECT type FROM thumbnail WHERE owner_kind = $k AND owner_id = $o AND selected = 1 LIMIT 1");
                current.P("$k", kind).P("$o", ownerId);
                selected = current.ScalarString() is null or ThumbnailType.Generated;
            }
            if (!selected)
            {
                var any = session.Command("SELECT COUNT(*) FROM thumbnail WHERE owner_kind = $k AND owner_id = $o AND selected = 1");
                any.P("$k", kind).P("$o", ownerId);
                selected = any.ScalarLong() == 0;
            }
            if (selected)
            {
                var unselect = session.Command("UPDATE thumbnail SET selected = 0 WHERE owner_kind = $k AND owner_id = $o");
                unselect.P("$k", kind).P("$o", ownerId);
                unselect.ExecuteNonQuery();
            }
            var id = Tsid.New();
            var now = session.Now();
            var insert = session.Command("""
                INSERT INTO thumbnail (id, owner_kind, owner_id, type, selected, file_name, media_type, file_size, width, height,
                    source_path, source_size, source_modified, created_date, last_modified_date)
                VALUES ($id, $k, $o, 'SIDECAR', $s, $f, $m, $size, $w, $h, $sp, $ss, $sm, $now, $now)
                """);
            insert.P("$id", id).P("$k", kind).P("$o", ownerId).P("$s", selected).P("$f", thumbnail.FileName).P("$m", thumbnail.MediaType)
                .P("$size", thumbnail.FileSize).P("$w", thumbnail.Width).P("$h", thumbnail.Height)
                .P("$sp", source.Path).P("$ss", source.Size).P("$sm", source.Modified).P("$now", now);
            insert.ExecuteNonQuery();
            LogOwner(session, owner, ownerId);
            return new ThumbnailAdded(new ThumbnailRecord(id, owner, ownerId, ThumbnailType.Sidecar, selected, thumbnail.FileName, thumbnail.MediaType,
                thumbnail.FileSize, thumbnail.Width, thumbnail.Height, now), removed);
        }, cancellationToken);
    }

    /// <summary>
    /// Removes SIDECAR rows whose file is gone and returns their stored files. When a removed row was selected, the owner's next
    /// thumbnail is selected: another artwork file first, then the generated cover, then the most recent upload.
    /// </summary>
    public Task<List<string>> RemoveSidecarsAsync(IReadOnlyCollection<SidecarRow> rows, CancellationToken cancellationToken = default)
    {
        if (rows.Count == 0)
        {
            return Task.FromResult(new List<string>());
        }
        return database.WriteAsync(session =>
        {
            var files = new List<string>();
            foreach (var row in rows)
            {
                var kind = Kind(row.Owner);
                var delete = session.Command("DELETE FROM thumbnail WHERE id = $id AND type = 'SIDECAR' RETURNING file_name, selected");
                delete.P("$id", row.Id);
                var wasSelected = false;
                using (var reader = delete.ExecuteReader())
                {
                    if (!reader.Read())
                    {
                        continue;
                    }
                    files.Add(reader.GetString(0));
                    wasSelected = reader.Bool(1);
                }
                if (wasSelected)
                {
                    var select = session.Command("""
                        UPDATE thumbnail SET selected = 1 WHERE id = (SELECT id FROM thumbnail WHERE owner_kind = $k AND owner_id = $o
                            ORDER BY type = 'SIDECAR' DESC, type = 'GENERATED' DESC, created_date DESC LIMIT 1)
                        """);
                    select.P("$k", kind).P("$o", row.OwnerId);
                    select.ExecuteNonQuery();
                }
                LogOwner(session, row.Owner, row.OwnerId);
            }
            return files;
        }, cancellationToken);
    }

    /// <summary>All thumbnails of an owner, selected first</summary>
    public Task<List<ThumbnailRecord>> ListAsync(ThumbnailOwner owner, string ownerId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {Columns} FROM thumbnail WHERE owner_kind = $k AND owner_id = $o ORDER BY selected DESC, created_date");
            command.P("$k", Kind(owner)).P("$o", ownerId);
            return ReadAll(command);
        }, cancellationToken);
    }

    /// <summary>One thumbnail of an owner</summary>
    public Task<ThumbnailRecord?> GetAsync(ThumbnailOwner owner, string ownerId, string thumbnailId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {Columns} FROM thumbnail WHERE owner_kind = $k AND owner_id = $o AND id = $id");
            command.P("$k", Kind(owner)).P("$o", ownerId).P("$id", thumbnailId);
            return ReadAll(command).FirstOrDefault();
        }, cancellationToken);
    }

    /// <summary>The selected thumbnail of an owner (no fallback)</summary>
    public Task<ThumbnailRecord?> GetSelectedAsync(ThumbnailOwner owner, string ownerId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {Columns} FROM thumbnail WHERE owner_kind = $k AND owner_id = $o AND selected = 1 LIMIT 1");
            command.P("$k", Kind(owner)).P("$o", ownerId);
            return ReadAll(command).FirstOrDefault();
        }, cancellationToken);
    }

    /// <summary>The cover of a book if the caller can see the book</summary>
    public Task<ThumbnailRecord?> GetBookCoverAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Covers(session, ThumbnailOwner.Book, [bookId], "", access).GetValueOrDefault(bookId), cancellationToken);
    }

    /// <summary>
    /// The cover a series shows if the caller can see it: its own selected thumbnail, otherwise the cover of the book chosen by the
    /// library's seriesCover setting (FIRST by default; the FIRST_UNREAD variants use <paramref name="userId"/>'s progress).
    /// </summary>
    public Task<ThumbnailRecord?> GetSeriesCoverAsync(string seriesId, string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Covers(session, ThumbnailOwner.Series, [seriesId], userId, access).GetValueOrDefault(seriesId), cancellationToken);
    }

    /// <summary>Covers of several books or series at once (for the thumbnail batch endpoint); missing or invisible ids are absent</summary>
    public Task<Dictionary<string, ThumbnailRecord>> GetCoversAsync(ThumbnailOwner owner, IReadOnlyCollection<string> ids, string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        if (owner is not (ThumbnailOwner.Book or ThumbnailOwner.Series))
        {
            throw new ArgumentOutOfRangeException(nameof(owner), "Only book and series covers can be fetched in a batch");
        }
        return database.ReadAsync(session => Covers(session, owner, ids, userId, access), cancellationToken);
    }

    /// <summary>Selects one of the owner's thumbnails; false when it does not exist</summary>
    public Task<bool> SelectAsync(ThumbnailOwner owner, string ownerId, string thumbnailId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            // check first: an unknown id must not unselect the owner's current thumbnail
            var check = session.Command("SELECT 1 FROM thumbnail WHERE id = $id AND owner_kind = $k AND owner_id = $o");
            check.P("$id", thumbnailId).P("$k", Kind(owner)).P("$o", ownerId);
            if (check.ExecuteScalar() is null)
            {
                return false;
            }
            var command = session.Command("UPDATE thumbnail SET selected = (id = $id), last_modified_date = $now WHERE owner_kind = $k AND owner_id = $o");
            command.P("$id", thumbnailId).P("$now", session.Now()).P("$k", Kind(owner)).P("$o", ownerId);
            command.ExecuteNonQuery();
            LogOwner(session, owner, ownerId);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Deletes one of the owner's thumbnails and returns its file name (null when not found). When it was selected, the most recent
    /// remaining one becomes selected.
    /// </summary>
    public Task<string?> DeleteAsync(ThumbnailOwner owner, string ownerId, string thumbnailId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var kind = Kind(owner);
            var delete = session.Command("DELETE FROM thumbnail WHERE id = $id AND owner_kind = $k AND owner_id = $o RETURNING file_name, selected");
            delete.P("$id", thumbnailId).P("$k", kind).P("$o", ownerId);
            string? file = null;
            var wasSelected = false;
            using (var reader = delete.ExecuteReader())
            {
                if (reader.Read())
                {
                    file = reader.GetString(0);
                    wasSelected = reader.Bool(1);
                }
            }
            if (file is null)
            {
                return null;
            }
            if (wasSelected)
            {
                var select = session.Command("""
                    UPDATE thumbnail SET selected = 1 WHERE id = (SELECT id FROM thumbnail WHERE owner_kind = $k AND owner_id = $o ORDER BY created_date DESC LIMIT 1)
                    """);
                select.P("$k", kind).P("$o", ownerId);
                select.ExecuteNonQuery();
            }
            LogOwner(session, owner, ownerId);
            return file;
        }, cancellationToken);
    }

    private static Dictionary<string, ThumbnailRecord> Covers(DbSession session, ThumbnailOwner owner, IReadOnlyCollection<string> ids, string userId, LibraryAccess access)
    {
        var result = new Dictionary<string, ThumbnailRecord>(StringComparer.Ordinal);
        if (ids.Count == 0)
        {
            return result;
        }
        var p = new SqlParams();
        var user = p.Add(userId);
        var idList = p.Add(Db.JsonArray(ids));
        var sql = owner == ThumbnailOwner.Series
            ? $"""
                SELECT s.id AS owner, {ThumbnailSql.SeriesCoverIdExpression(user)} AS thumbnail_id
                FROM series s JOIN library l ON l.id = s.library_id JOIN series_metadata sm ON sm.series_id = s.id
                WHERE s.id IN (SELECT value FROM json_each({idList})) AND {AccessSql.Series(access, p)}
                """
            : $"""
                SELECT b.id AS owner, (SELECT t.id FROM thumbnail t WHERE t.owner_kind = 'book' AND t.owner_id = b.id AND t.selected = 1 LIMIT 1) AS thumbnail_id
                FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id
                WHERE b.id IN (SELECT value FROM json_each({idList})) AND {AccessSql.Books(access, p)}
                """;
        using var command = session.NewCommand($"""
            SELECT c.owner, {string.Join(", ", Columns.Split(", ").Select(column => "t." + column))}
            FROM ({sql}) c JOIN thumbnail t ON t.id = c.thumbnail_id
            """);
        p.ApplyTo(command);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result[reader.GetString(0)] = Map(reader, 1);
        }
        return result;
    }

    private static List<ThumbnailRecord> ReadAll(Microsoft.Data.Sqlite.SqliteCommand command)
    {
        var list = new List<ThumbnailRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(Map(reader, 0));
        }
        return list;
    }

    private static ThumbnailRecord Map(Microsoft.Data.Sqlite.SqliteDataReader r, int o) => new(
        r.GetString(o),
        r.GetString(o + 1) switch
        {
            "book" => ThumbnailOwner.Book,
            "series" => ThumbnailOwner.Series,
            "readlist" => ThumbnailOwner.ReadList,
            _ => ThumbnailOwner.Collection,
        },
        r.GetString(o + 2),
        r.GetString(o + 3),
        r.Bool(o + 4),
        r.GetString(o + 5),
        r.GetString(o + 6),
        r.Long(o + 7),
        r.Int(o + 8),
        r.Int(o + 9),
        r.Time(o + 10));

    private static string Kind(ThumbnailOwner owner) => owner switch
    {
        ThumbnailOwner.Book => "book",
        ThumbnailOwner.Series => "series",
        ThumbnailOwner.ReadList => "readlist",
        _ => "collection",
    };

    private static void LogOwner(DbSession session, ThumbnailOwner owner, string ownerId)
    {
        switch (owner)
        {
            case ThumbnailOwner.Book:
                Writes.Log(session, ChangeKind.Book, ownerId);
                // the series may show this book's cover
                if (Writes.SeriesOfBook(session, ownerId) is { } seriesId)
                {
                    Writes.Log(session, ChangeKind.Series, seriesId);
                }
                break;
            case ThumbnailOwner.Series:
                Writes.Log(session, ChangeKind.Series, ownerId);
                break;
            case ThumbnailOwner.ReadList:
                Writes.Log(session, ChangeKind.ReadList, ownerId);
                break;
            default:
                Writes.Log(session, ChangeKind.Collection, ownerId);
                break;
        }
    }
}
