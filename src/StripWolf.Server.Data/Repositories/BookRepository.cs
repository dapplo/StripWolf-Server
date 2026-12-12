using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.Komga.Search;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>
/// What the host needs to stream a book file or its pages. <see cref="ConvertedFile"/>: the CBZ a library conversion stored for the
/// book's current file (<c>book.converted_file</c> while its stamp matches), or null; the file itself may be gone.
/// </summary>
public sealed record BookFileInfo(
    string Id,
    string SeriesId,
    string LibraryId,
    string Name,
    string Url,
    long FileSize,
    DateTime FileLastModified,
    string FileHash,
    string MediaStatus,
    string MediaType,
    int PageCount,
    bool Deleted,
    string? ContentKind = null,
    bool Solid = false,
    DateTime LastModified = default,
    string? ConvertedFile = null);

/// <summary>One stored page of a book (1-based number), with ComicInfo's page types (space separated), double page and bookmark</summary>
public sealed record BookPageInfo(int Number, string FileName, string MediaType, int? Width, int? Height, long? FileSize,
    string? PageType = null, bool DoublePage = false, string? Bookmark = null);

/// <summary>Which superseded books (originals replaced by an upload, see docs/architecture.md) a book search returns</summary>
public enum SupersededFilter
{
    /// <summary>Leave out books with a live replacement the caller can see (the default everywhere)</summary>
    Hide,

    /// <summary>Only such books (admins: <c>GET /api/v1/books?superseded=true</c>)</summary>
    Only,

    /// <summary>Both</summary>
    Include,
}

/// <summary>Book queries returning Komga DTOs, always for one user (read progress) and within a <see cref="LibraryAccess"/></summary>
public sealed class BookRepository(Database database)
{
    /// <summary>
    /// <c>GET /api/v1/books</c>, <c>POST /api/v1/books/list</c>, <c>GET /api/v1/series/{id}/books</c>, <c>GET /api/v1/readlists/{id}/books</c>:
    /// condition, full-text search, paging and Komga sorts (<c>readList.number</c> works when the condition has a readListId <c>is</c>).
    /// With a full-text search and no sort the result is sorted by relevance (as Komga).
    /// </summary>
    public Task<KomgaPage<BookDto>> SearchAsync(SearchRequest search, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default,
        SupersededFilter superseded = SupersededFilter.Hide)
    {
        return database.ReadAsync(session => Search(session, search, userId, access, page, superseded), cancellationToken);
    }

    /// <summary><c>GET /api/v1/books/latest</c>: all books sorted by lastModifiedDate desc</summary>
    public Task<KomgaPage<BookDto>> LatestAsync(string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default)
    {
        return SearchAsync(SearchRequest.Empty, userId, access, page.WithSort(SortOrder.Desc("lastModifiedDate")), cancellationToken);
    }

    /// <summary>"Keep reading": books in progress, most recently read first</summary>
    public Task<KomgaPage<BookDto>> InProgressAsync(string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default)
    {
        var condition = new AllOfCondition([
            new StringCondition(SearchField.ReadStatus, SearchOperator.Is, "IN_PROGRESS"),
            new BooleanCondition(SearchField.Deleted, false),
        ]);
        return SearchAsync(new SearchRequest(condition, null), userId, access, page.WithSort(SortOrder.Desc("readProgress.lastModified")), cancellationToken);
    }

    /// <summary>The books of a series in reading order (metadata.numberSort unless the request has its own sort)</summary>
    public Task<KomgaPage<BookDto>> OfSeriesAsync(string seriesId, SearchCondition? filter, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default)
    {
        SearchCondition condition = new StringCondition(SearchField.SeriesId, SearchOperator.Is, seriesId);
        if (filter is not null)
        {
            condition = new AllOfCondition([condition, filter]);
        }
        return SearchAsync(new SearchRequest(condition, null), userId, access, page.WithDefaultSort(SortOrder.Asc("metadata.numberSort")), cancellationToken);
    }

    /// <summary>
    /// <c>GET /api/stripwolf/v1/series/{id}/books</c>: the books <see cref="OfSeriesAsync"/> lists (same visibility, same default order:
    /// numberSort, then id) as compact rows, one query without the per-book children. Null when the series is not accessible.
    /// </summary>
    public Task<SeriesBookListDto?> SeriesRowsAsync(string seriesId, string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var c = new SqlParams();
            using (var check = session.NewCommand($"SELECT 1 FROM series s JOIN series_metadata sm ON sm.series_id = s.id WHERE s.id = {c.Add(seriesId)} AND {AccessSql.Series(access, c)}"))
            {
                c.ApplyTo(check);
                if (check.ExecuteScalar() is null)
                {
                    return null;
                }
            }
            using var command = SeriesRowsCommand(session, seriesId, userId, access);
            var rows = new List<SeriesBookRowDto>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var hasProgress = !reader.IsDBNull(7);
                rows.Add(new SeriesBookRowDto(reader.GetString(0), reader.GetString(1), reader.Float(2), reader.GetString(3), reader.Int(4),
                    reader.GetString(5), reader.DateOrNull(6), hasProgress ? reader.GetInt32(7) : null, hasProgress && reader.Bool(8),
                    !reader.IsDBNull(9), reader.StrOrNull(10)));
            }
            return new SeriesBookListDto(seriesId, rows);
        }, cancellationToken);
    }

    /// <summary>The query of <see cref="SeriesRowsAsync"/> (internal for the query plan test: it must use <c>ix_book_series</c>)</summary>
    internal static Microsoft.Data.Sqlite.SqliteCommand SeriesRowsCommand(DbSession session, string seriesId, string userId, LibraryAccess access)
    {
        var p = new SqlParams();
        var series = p.Add(seriesId);
        var user = p.Add(userId);
        var command = session.NewCommand($"""
            SELECT b.id, bm.number, bm.number_sort, bm.title, md.page_count, md.status, bm.release_date, r.page, r.completed, b.deleted_date,
                   (SELECT t.id FROM thumbnail t WHERE t.owner_kind = 'book' AND t.owner_id = b.id AND t.selected = 1 LIMIT 1)
            FROM book b
            JOIN book_metadata bm ON bm.book_id = b.id
            JOIN media md ON md.book_id = b.id
            JOIN series_metadata sm ON sm.series_id = b.series_id
            LEFT JOIN read_progress r ON r.book_id = b.id AND r.user_id = {user}
            WHERE b.series_id = {series} AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}
            ORDER BY bm.number_sort, b.id
            """);
        p.ApplyTo(command);
        return command;
    }

    /// <summary>The books of a read list: in list order when it is ordered, else by release date (as Komga)</summary>
    public async Task<KomgaPage<BookDto>> OfReadListAsync(string readListId, SearchCondition? filter, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default)
    {
        var ordered = await database.ReadAsync(session =>
        {
            var command = session.Command("SELECT ordered FROM readlist WHERE id = $id");
            command.P("$id", readListId);
            return command.ScalarLong() != 0;
        }, cancellationToken).ConfigureAwait(false);
        SearchCondition condition = new StringCondition(SearchField.ReadListId, SearchOperator.Is, readListId);
        if (filter is not null)
        {
            condition = new AllOfCondition([condition, filter]);
        }
        var sort = ordered ? SortOrder.Asc("readList.number") : SortOrder.Asc("metadata.releaseDate");
        return await SearchAsync(new SearchRequest(condition, null), userId, access, page.WithDefaultSort(sort), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One book, null when it does not exist or is not accessible</summary>
    public Task<BookDto?> GetAsync(string bookId, string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => GetMany(session, [bookId], userId, access).FirstOrDefault(), cancellationToken);
    }

    /// <summary>Several books by id (inaccessible or unknown ids are left out), in no particular order</summary>
    public Task<List<BookDto>> GetManyAsync(IReadOnlyCollection<string> bookIds, string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => GetMany(session, bookIds, userId, access), cancellationToken);
    }

    /// <summary>
    /// <c>GET /api/v1/books/ondeck</c> (Komga's definition): for each series the user has read at least one book of, has no book in
    /// progress and has not finished, the first unread book by numberSort; most recently read series first.
    /// Deleted books and series are left out. <paramref name="libraryIds"/> narrows to some libraries.
    /// </summary>
    public Task<KomgaPage<BookDto>> OnDeckAsync(string userId, LibraryAccess access, PageRequest page, IReadOnlyCollection<string>? libraryIds = null, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var user = p.Add(userId);
            var scoped = access.Narrow(libraryIds);
            var deck = $"""
                WITH deck AS (
                    SELECT s.id AS series_id, rs.most_recent_read_date AS read_date,
                        (SELECT nb.id FROM book nb
                            JOIN book_metadata nbm ON nbm.book_id = nb.id
                            LEFT JOIN read_progress nr ON nr.book_id = nb.id AND nr.user_id = {user}
                            WHERE nb.series_id = s.id AND nb.deleted_date IS NULL AND nr.book_id IS NULL AND {SupersedeSql.ListedFor(scoped, p, "nb")}
                            ORDER BY nbm.number_sort, nb.id
                            LIMIT 1) AS book_id
                    FROM read_progress_series rs
                    JOIN series s ON s.id = rs.series_id
                    JOIN series_metadata sm ON sm.series_id = s.id
                    WHERE rs.user_id = {user} AND rs.in_progress_count = 0 AND rs.read_count < s.book_count
                      AND s.deleted_date IS NULL AND {AccessSql.Series(scoped, p)}
                )
                """;
            long total;
            using (var count = session.NewCommand(deck + " SELECT COUNT(*) FROM deck WHERE book_id IS NOT NULL"))
            {
                p.ApplyTo(count);
                total = count.ScalarLong();
            }
            var limit = page.Unpaged ? "" : $" LIMIT {page.Size} OFFSET {(long)page.Page * page.Size}";
            using var command = session.NewCommand($"{deck} SELECT {BookSql.Columns} FROM deck JOIN book b ON b.id = deck.book_id " +
                $"{BookSql.From(user)["FROM book b".Length..]} ORDER BY deck.read_date DESC, b.id{limit}");
            p.ApplyTo(command);
            var content = BookSql.ReadAll(session, command);
            return page.Unpaged
                ? KomgaPage.Create<BookDto>(content, 0, (int)Math.Max(total, 20), total, false)
                : KomgaPage.Create<BookDto>(content, page.Page, page.Size, total, false);
        }, cancellationToken);
    }

    /// <summary><c>GET /api/v1/books/{id}/previous</c> and <c>/next</c>: the neighbour in the series by numberSort (deleted books skipped)</summary>
    public Task<BookDto?> SiblingInSeriesAsync(string bookId, bool next, string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var user = p.Add(userId);
            var id = p.Add(bookId);
            var (cmp, dir) = next ? (">", "ASC") : ("<", "DESC");
            var sql = $"""
                SELECT {BookSql.Columns} {BookSql.From(user)}
                JOIN book cur ON cur.id = {id} AND cur.series_id = b.series_id
                JOIN book_metadata curm ON curm.book_id = cur.id
                WHERE b.deleted_date IS NULL AND b.id <> cur.id
                  AND (bm.number_sort {cmp} curm.number_sort OR (bm.number_sort = curm.number_sort AND b.id {cmp} cur.id))
                  AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}
                ORDER BY bm.number_sort {dir}, b.id {dir}
                LIMIT 1
                """;
            using var command = session.NewCommand(sql);
            p.ApplyTo(command);
            return BookSql.ReadAll(session, command).FirstOrDefault();
        }, cancellationToken);
    }

    /// <summary>
    /// <c>GET /api/v1/readlists/{id}/books/{bookId}/previous|next</c>: the neighbour in the read list (list order when ordered,
    /// else release date), among the books the caller can see.
    /// </summary>
    public Task<BookDto?> SiblingInReadListAsync(string readListId, string bookId, bool next, string userId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var list = p.Add(readListId);
            using var ids = session.NewCommand($"""
                SELECT b.id FROM readlist_book rb
                JOIN readlist rl ON rl.id = rb.readlist_id
                JOIN book b ON b.id = rb.book_id
                JOIN book_metadata bm ON bm.book_id = b.id
                JOIN series_metadata sm ON sm.series_id = b.series_id
                WHERE rb.readlist_id = {list} AND {AccessSql.Books(access, p)} AND {SupersedeSql.ListedFor(access, p)}
                ORDER BY CASE WHEN rl.ordered = 1 THEN rb.number END, bm.release_date, rb.number
                """);
            p.ApplyTo(ids);
            var order = new List<string>();
            using (var reader = ids.ExecuteReader())
            {
                while (reader.Read())
                {
                    order.Add(reader.GetString(0));
                }
            }
            var index = order.IndexOf(bookId);
            var sibling = index < 0 ? -1 : index + (next ? 1 : -1);
            return sibling < 0 || sibling >= order.Count ? null : GetMany(session, [order[sibling]], userId, access).FirstOrDefault();
        }, cancellationToken);
    }

    /// <summary>File details for streaming, null when not accessible</summary>
    public Task<BookFileInfo?> GetFileInfoAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            using var command = session.NewCommand($"""
                SELECT b.id, b.series_id, b.library_id, b.name, b.url, b.file_size, b.file_last_modified, b.file_hash, md.status, md.media_type, md.page_count, b.deleted_date, md.content_kind, md.solid,
                    b.last_modified_date,
                    CASE WHEN b.converted_source_stamp = b.file_size || ':' || b.file_last_modified THEN b.converted_file END
                FROM book b JOIN media md ON md.book_id = b.id JOIN series_metadata sm ON sm.series_id = b.series_id
                WHERE b.id = {p.Add(bookId)} AND {AccessSql.Books(access, p)}
                """);
            p.ApplyTo(command);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new BookFileInfo(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.Long(5),
                    reader.Time(6), reader.GetString(7), reader.GetString(8), reader.GetString(9), reader.Int(10), !reader.IsDBNull(11), reader.StrOrNull(12), reader.Bool(13),
                    reader.Time(14), reader.StrOrNull(15))
                : null;
        }, cancellationToken);
    }

    /// <summary><c>GET /api/v1/books/{id}/pages</c>: null when the book is not accessible; width/height/size are 0 when unknown</summary>
    public async Task<List<PageDto>?> GetPagesAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        var pages = await GetPageInfosAsync(bookId, access, cancellationToken).ConfigureAwait(false);
        return pages?.Select(page => new PageDto
        {
            Number = page.Number,
            FileName = page.FileName,
            MediaType = page.MediaType,
            Width = page.Width ?? 0,
            Height = page.Height ?? 0,
            SizeBytes = page.FileSize ?? 0,
            Size = ByteSize.Format(page.FileSize ?? 0),
            Type = page.PageType,
            DoublePage = page.DoublePage,
            Bookmark = page.Bookmark,
        }).ToList();
    }

    /// <summary>The stored pages (1-based), null when the book is not accessible</summary>
    public Task<List<BookPageInfo>?> GetPageInfosAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            using var check = session.NewCommand($"SELECT 1 FROM book b JOIN series_metadata sm ON sm.series_id = b.series_id WHERE b.id = {p.Add(bookId)} AND {AccessSql.Books(access, p)}");
            p.ApplyTo(check);
            if (check.ExecuteScalar() is null)
            {
                return null;
            }
            var command = session.Command("""
                SELECT number, file_name, media_type, width, height, file_size, page_type, double_page, bookmark
                FROM media_page WHERE book_id = $id ORDER BY number
                """);
            command.P("$id", bookId);
            var list = new List<BookPageInfo>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new BookPageInfo(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.IntOrNull(3), reader.IntOrNull(4), reader.LongOrNull(5),
                    reader.StrOrNull(6), reader.Bool(7), reader.StrOrNull(8)));
            }
            return list;
        }, cancellationToken);
    }

    internal static List<BookDto> GetMany(DbSession session, IReadOnlyCollection<string> bookIds, string userId, LibraryAccess access)
    {
        if (bookIds.Count == 0)
        {
            return [];
        }
        var p = new SqlParams();
        var user = p.Add(userId);
        var ids = p.Add(Db.JsonArray(bookIds));
        using var command = session.NewCommand($"SELECT {BookSql.Columns} {BookSql.From(user)} WHERE b.id IN (SELECT value FROM json_each({ids})) AND {AccessSql.Books(access, p)}");
        p.ApplyTo(command);
        return BookSql.ReadAll(session, command);
    }

    private static KomgaPage<BookDto> Search(DbSession session, SearchRequest search, string userId, LibraryAccess access, PageRequest page, SupersededFilter superseded)
    {
        var p = new SqlParams();
        var user = p.Add(userId);
        var from = BookSql.From(user);
        var conditions = new ConditionSql(SearchTarget.Book, p, session.Now());
        var where = $"({conditions.Translate(search.Condition)}) AND {AccessSql.Books(access, p)}";
        where += superseded switch
        {
            SupersededFilter.Hide => " AND " + SupersedeSql.ListedFor(access, p),
            SupersededFilter.Only => " AND " + SupersedeSql.HiddenFor(access, p),
            _ => "",
        };
        var hasFullText = false;
        if (search.FullTextSearch is not null)
        {
            var match = FullText.ToMatchQuery(search.FullTextSearch);
            if (match is null)
            {
                where += " AND 0";
            }
            else
            {
                hasFullText = true;
                from += $"\nJOIN (SELECT d.entity_id AS id, bm25(search_fts) AS rank FROM search_fts JOIN search_doc d ON d.rowid = search_fts.rowid WHERE search_fts MATCH {p.Add(match)} AND d.kind = 'book') fts ON fts.id = b.id";
            }
        }

        var sort = page.Sort.Count == 0 && hasFullText ? [SortOrder.Asc("relevance")] : page.Sort;
        var orderBy = new List<string>();
        foreach (var order in sort)
        {
            var expression = order.Property switch
            {
                "relevance" when hasFullText => "fts.rank",
                "readList.number" when conditions.ReadListId is not null =>
                    $"(SELECT number FROM readlist_book WHERE readlist_id = {p.Add(conditions.ReadListId)} AND book_id = b.id)",
                _ => SortSql.Book(order.Property),
            };
            if (expression is not null)
            {
                orderBy.Add(expression + (order.Descending ? " DESC" : " ASC"));
            }
        }
        var sorted = orderBy.Count > 0;
        orderBy.Add("b.id");

        long total;
        using (var count = session.NewCommand($"SELECT COUNT(*) {from} WHERE {where}"))
        {
            p.ApplyTo(count);
            total = count.ScalarLong();
        }
        List<BookDto> content;
        if (!page.Unpaged && (long)page.Page * page.Size >= total)
        {
            content = [];
        }
        else
        {
            var limit = page.Unpaged ? "" : $" LIMIT {page.Size} OFFSET {(long)page.Page * page.Size}";
            using var command = session.NewCommand($"SELECT {BookSql.Columns} {from} WHERE {where} ORDER BY {string.Join(", ", orderBy)}{limit}");
            p.ApplyTo(command);
            content = BookSql.ReadAll(session, command);
        }
        return page.Unpaged
            ? KomgaPage.Create<BookDto>(content, 0, (int)Math.Max(total, 20), total, sorted)
            : KomgaPage.Create<BookDto>(content, page.Page, page.Size, total, sorted);
    }
}
