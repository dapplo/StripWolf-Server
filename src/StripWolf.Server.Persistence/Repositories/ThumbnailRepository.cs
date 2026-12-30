using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Formats.Images;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>Thumbnail rows of books, series, read lists and collections (the images are files managed by the host)</summary>
public sealed class ThumbnailRepository(Database database) : IThumbnailRepository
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
                if (select)
                {
                    // a poster chosen for a series replaces the book a person chose for its cover
                    ForgetSeriesCoverBook(session, owner, ownerId);
                }
            }
            var id = Tsid.New();
            var now = session.Now();
            var insert = session.Command("""
                INSERT INTO thumbnail (id, owner_kind, owner_id, type, selected, file_name, media_type, file_size, width, height, page, created_date, last_modified_date)
                VALUES ($id, $k, $o, $t, $s, $f, $m, $size, $w, $h, $page, $now, $now)
                """);
            insert.P("$id", id).P("$k", kind).P("$o", ownerId).P("$t", thumbnail.Type).P("$s", selected).P("$f", thumbnail.FileName)
                .P("$m", thumbnail.MediaType).P("$size", thumbnail.FileSize).P("$w", thumbnail.Width).P("$h", thumbnail.Height).P("$page", thumbnail.Page)
                .P("$now", now);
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
            // a series whose cover is a book a person chose keeps it: its artwork files are only offered
            var bookChosen = owner == ThumbnailOwner.Series && HasSeriesCoverBook(session, ownerId);
            if (!selected && selectIfNoneOrGenerated && !bookChosen)
            {
                var current = session.Command("SELECT type FROM thumbnail WHERE owner_kind = $k AND owner_id = $o AND selected = 1 LIMIT 1");
                current.P("$k", kind).P("$o", ownerId);
                selected = current.ScalarString() is null or ThumbnailType.Generated;
            }
            if (!selected && !bookChosen)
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
            ForgetSeriesCoverBook(session, owner, ownerId);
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

    /// <summary>
    /// The cover choice of a book: the crop a person chose (<see cref="BookCoverSetting.Chosen"/>; a null crop is the whole page) and
    /// whether its series reads from right to left (for the automatic crop). Null when the book does not exist.
    /// </summary>
    public Task<BookCoverSetting?> GetBookCoverSettingAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT bc.book_id IS NOT NULL, bc.crop_left, bc.crop_top, bc.crop_width, bc.crop_height, sm.reading_direction,
                    bf.page, bf.crop_left, bf.crop_top, bf.crop_width, bf.crop_height
                FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id
                LEFT JOIN book_cover bc ON bc.book_id = b.id
                LEFT JOIN book_cover_fold bf ON bf.book_id = b.id
                WHERE b.id = $b
                """);
            command.P("$b", bookId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }
            CoverCrop? crop = reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3) || reader.IsDBNull(4)
                ? null
                : new CoverCrop(reader.GetDouble(1), reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4));
            CoverCrop? fold = reader.IsDBNull(6)
                ? null
                : new CoverCrop(reader.GetDouble(7), reader.GetDouble(8), reader.GetDouble(9), reader.GetDouble(10));
            return new BookCoverSetting(reader.Bool(0), crop is { IsValid: true } ? crop : null,
                string.Equals(reader.StrOrNull(5), "RIGHT_TO_LEFT", StringComparison.Ordinal),
                fold is { IsValid: true } ? reader.GetInt32(6) : null, fold is { IsValid: true } ? fold : null);
        }, cancellationToken);
    }

    /// <summary>
    /// Stores the crop a person chose for a book's cover (<paramref name="crop"/> null: the whole page), or with
    /// <paramref name="chosen"/> false goes back to the automatic choice. False when the book does not exist.
    /// </summary>
    public Task<bool> SetBookCoverSettingAsync(string bookId, bool chosen, CoverCrop? crop, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var exists = session.Command("SELECT 1 FROM book WHERE id = $b");
            exists.P("$b", bookId);
            if (exists.ExecuteScalar() is null)
            {
                return false;
            }
            if (!chosen)
            {
                var delete = session.Command("DELETE FROM book_cover WHERE book_id = $b");
                delete.P("$b", bookId);
                delete.ExecuteNonQuery();
                return true;
            }
            var put = session.Command("""
                INSERT INTO book_cover (book_id, crop_left, crop_top, crop_width, crop_height, chosen_date) VALUES ($b, $l, $t, $w, $h, $now)
                ON CONFLICT (book_id) DO UPDATE SET crop_left = excluded.crop_left, crop_top = excluded.crop_top, crop_width = excluded.crop_width,
                    crop_height = excluded.crop_height, chosen_date = excluded.chosen_date
                """);
            put.P("$b", bookId).P("$l", crop?.Left).P("$t", crop?.Top).P("$w", crop?.Width).P("$h", crop?.Height).P("$now", session.Now());
            put.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Stores the automatic crop of a book's cover moved to the spine's fold found on cover page <paramref name="page"/>
    /// (<see cref="BookCoverSetting.Fold"/>); null forgets it
    /// </summary>
    public Task SetBookCoverFoldAsync(string bookId, int page, CoverCrop? fold, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            if (fold is not { IsValid: true })
            {
                var delete = session.Command("DELETE FROM book_cover_fold WHERE book_id = $b");
                delete.P("$b", bookId);
                delete.ExecuteNonQuery();
                return true;
            }
            var put = session.Command("""
                INSERT INTO book_cover_fold (book_id, page, crop_left, crop_top, crop_width, crop_height)
                SELECT id, $p, $l, $t, $w, $h FROM book WHERE id = $b
                ON CONFLICT (book_id) DO UPDATE SET page = excluded.page, crop_left = excluded.crop_left, crop_top = excluded.crop_top,
                    crop_width = excluded.crop_width, crop_height = excluded.crop_height
                """);
            put.P("$b", bookId).P("$p", page).P("$l", fold.Left).P("$t", fold.Top).P("$w", fold.Width).P("$h", fold.Height);
            put.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Books of a library (ids after <paramref name="afterBookId"/>, in id order, at most <paramref name="limit"/>) whose cover may still
    /// show a whole wrap-around scan: no crop chosen, the cover page (<see cref="CoverPageSql.CoverPage"/>) at least
    /// <see cref="CoverCrop.WideRatio"/> times wider than high and the generated cover wider than high too, or cropped before the crop
    /// moved to the spine's fold (no <c>book_cover_fold</c> row yet); without the covers already looked at
    /// (<see cref="SetWideCoverCheckedAsync"/>)
    /// </summary>
    public Task<List<string>> ListWideCoversAsync(string libraryId, string? afterBookId, int limit, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT b.id " + WideCovers + " ORDER BY b.id LIMIT $limit");
            command.P("$l", libraryId).P("$after", afterBookId ?? "").P("$ratio", CoverCrop.WideRatio).P("$limit", limit);
            var list = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(reader.GetString(0));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>How many books <see cref="ListWideCoversAsync"/> would list after <paramref name="afterBookId"/> (without a limit)</summary>
    public Task<int> CountWideCoversAsync(string libraryId, string? afterBookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT COUNT(*) " + WideCovers);
            command.P("$l", libraryId).P("$after", afterBookId ?? "").P("$ratio", CoverCrop.WideRatio);
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }, cancellationToken);
    }

    /// <summary>
    /// Remembers that the crop of wide covers looked at the generated cover a book has now, made from cover page <paramref name="page"/>:
    /// <see cref="ListWideCoversAsync"/> leaves the book out until its cover is made again or another page is its cover page
    /// </summary>
    public Task SetWideCoverCheckedAsync(string bookId, int page, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var put = session.Command("""
                INSERT INTO book_cover_checked (book_id, thumbnail_id, page)
                SELECT b.id, t.id, $p FROM book b
                JOIN thumbnail t ON t.owner_kind = 'book' AND t.owner_id = b.id AND t.type = 'GENERATED'
                WHERE b.id = $b
                ON CONFLICT (book_id) DO UPDATE SET thumbnail_id = excluded.thumbnail_id, page = excluded.page
                """);
            put.P("$b", bookId).P("$p", page);
            put.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    /// <summary>The books of <see cref="ListWideCoversAsync"/> (parameters <c>$l</c>, <c>$after</c>, <c>$ratio</c>)</summary>
    private static readonly string WideCovers = $"""
        FROM book b
        CROSS JOIN thumbnail t ON t.owner_kind = 'book' AND t.owner_id = b.id AND t.type = 'GENERATED'
        CROSS JOIN media_page p ON p.book_key = b.book_key AND p.number = {CoverPageSql.CoverPage("b.book_key")}
        WHERE b.library_id = $l AND b.id > $after AND b.deleted_date IS NULL
          AND p.width >= p.height * $ratio
          AND NOT EXISTS (SELECT 1 FROM book_cover bc WHERE bc.book_id = b.id)
          -- a wide cover made before the automatic crop, or a cropped one made before the crop moved to the spine's fold
          AND (t.width > t.height OR NOT EXISTS (SELECT 1 FROM book_cover_fold f WHERE f.book_id = b.id))
          -- not looked at yet as it is now: a landscape album stays wide, it would be found again at every start
          AND NOT EXISTS (SELECT 1 FROM book_cover_checked c WHERE c.book_id = b.id AND c.thumbnail_id = t.id AND c.page = p.number)
        """;

    /// <summary>
    /// Books of a library (ids after <paramref name="afterBookId"/>, in id order, at most <paramref name="limit"/>) whose generated cover
    /// was made from another page than their cover page of now (<see cref="CoverPageSql.CoverPage"/>), without those whose cover a person
    /// chose
    /// </summary>
    public Task<List<string>> ListOutdatedCoversAsync(string libraryId, string? afterBookId, int limit, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT b.id " + OutdatedCovers + " ORDER BY b.id LIMIT $limit");
            command.P("$l", libraryId).P("$after", afterBookId ?? "").P("$limit", limit);
            var list = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(reader.GetString(0));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>How many books <see cref="ListOutdatedCoversAsync"/> would list after <paramref name="afterBookId"/> (without a limit)</summary>
    public Task<int> CountOutdatedCoversAsync(string libraryId, string? afterBookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT COUNT(*) " + OutdatedCovers);
            command.P("$l", libraryId).P("$after", afterBookId ?? "");
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }, cancellationToken);
    }

    /// <summary>
    /// The books of <see cref="ListOutdatedCoversAsync"/> (parameters <c>$l</c>, <c>$after</c>). A cover without a page was made before
    /// the page was kept: from the first page typed FrontCover, else page 1.
    /// </summary>
    private static readonly string OutdatedCovers = $"""
        FROM book b
        CROSS JOIN thumbnail t ON t.owner_kind = 'book' AND t.owner_id = b.id AND t.type = 'GENERATED'
        WHERE b.library_id = $l AND b.id > $after AND b.deleted_date IS NULL
          AND NOT EXISTS (SELECT 1 FROM book_cover bc WHERE bc.book_id = b.id)
          AND COALESCE(t.page, {CoverPageSql.TypedFrontCover("b.book_key")}, 1) <> {CoverPageSql.CoverPage("b.book_key")}
        """;

    /// <summary>The book a person chose for a series' cover (null: none)</summary>
    public Task<string?> GetSeriesCoverBookAsync(string seriesId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT book_id FROM series_cover_book WHERE series_id = $s");
            command.P("$s", seriesId);
            return command.ScalarString();
        }, cancellationToken);
    }

    /// <summary>
    /// Makes the cover of <paramref name="bookId"/> the series' cover (its own posters and artwork files are unselected, they stay
    /// offered), or with null goes back to the automatic choice: uploaded posters are unselected (they stay offered), the series' first
    /// artwork file (cover.jpg) shows if it has one, else the book the library's rule picks.
    /// False when the series does not exist or the book is not one of its live books.
    /// </summary>
    public Task<bool> SetSeriesCoverBookAsync(string seriesId, string? bookId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var series = session.Command("SELECT 1 FROM series WHERE id = $s");
            series.P("$s", seriesId);
            if (series.ExecuteScalar() is null)
            {
                return false;
            }
            if (bookId is null)
            {
                var delete = session.Command("DELETE FROM series_cover_book WHERE series_id = $s");
                delete.P("$s", seriesId);
                delete.ExecuteNonQuery();
                // an uploaded poster is put aside too (it stays offered): the automatic choice again
                var uploads = session.Command("UPDATE thumbnail SET selected = 0 WHERE owner_kind = 'series' AND owner_id = $s AND type = 'USER_UPLOADED'");
                uploads.P("$s", seriesId);
                uploads.ExecuteNonQuery();
                var anySelected = session.Command("SELECT 1 FROM thumbnail WHERE owner_kind = 'series' AND owner_id = $s AND selected = 1");
                anySelected.P("$s", seriesId);
                if (anySelected.ExecuteScalar() is null)
                {
                    // the artwork file (cover.jpg) the choice had put aside comes back, as after a scan
                    var artwork = session.Command("""
                        UPDATE thumbnail SET selected = 1 WHERE id = (SELECT id FROM thumbnail WHERE owner_kind = 'series' AND owner_id = $s
                            AND type = 'SIDECAR' ORDER BY source_path LIMIT 1)
                        """);
                    artwork.P("$s", seriesId);
                    artwork.ExecuteNonQuery();
                }
                LogOwner(session, ThumbnailOwner.Series, seriesId);
                return true;
            }
            var book = session.Command("SELECT 1 FROM book WHERE id = $b AND series_id = $s AND deleted_date IS NULL AND ignored_reason IS NULL");
            book.P("$b", bookId).P("$s", seriesId);
            if (book.ExecuteScalar() is null)
            {
                return false;
            }
            var unselect = session.Command("UPDATE thumbnail SET selected = 0 WHERE owner_kind = 'series' AND owner_id = $s");
            unselect.P("$s", seriesId);
            unselect.ExecuteNonQuery();
            var put = session.Command("""
                INSERT INTO series_cover_book (series_id, book_id, chosen_date) VALUES ($s, $b, $now)
                ON CONFLICT (series_id) DO UPDATE SET book_id = excluded.book_id, chosen_date = excluded.chosen_date
                """);
            put.P("$s", seriesId).P("$b", bookId).P("$now", session.Now());
            put.ExecuteNonQuery();
            LogOwner(session, ThumbnailOwner.Series, seriesId);
            return true;
        }, cancellationToken);
    }

    private static bool HasSeriesCoverBook(DbSession session, string seriesId)
    {
        var command = session.Command("SELECT 1 FROM series_cover_book WHERE series_id = $s");
        command.P("$s", seriesId);
        return command.ExecuteScalar() is not null;
    }

    private static void ForgetSeriesCoverBook(DbSession session, ThumbnailOwner owner, string ownerId)
    {
        if (owner == ThumbnailOwner.Series)
        {
            var delete = session.Command("DELETE FROM series_cover_book WHERE series_id = $s");
            delete.P("$s", ownerId);
            delete.ExecuteNonQuery();
        }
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
