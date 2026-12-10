using Microsoft.Data.Sqlite;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Data.Sql;

/// <summary>Reads <see cref="BookDto"/>s: one row query plus one query for all authors, tags and links of the page</summary>
internal static class BookSql
{
    /// <summary>Columns in the order <see cref="Map"/> reads them</summary>
    public const string Columns = """
        b.id, b.series_id, sm.title, b.library_id, b.name, b.url, b.number, b.created_date, b.last_modified_date, b.file_last_modified,
        b.file_size, b.deleted_date, b.file_hash, b.oneshot,
        md.status, md.media_type, md.page_count, md.comment, md.epub_divina_compatible, md.epub_is_kepub,
        bm.title, bm.title_lock, bm.summary, bm.summary_lock, bm.number, bm.number_lock, bm.number_sort, bm.number_sort_lock,
        bm.release_date, bm.release_date_lock, bm.authors_lock, bm.tags_lock, bm.isbn, bm.isbn_lock, bm.links_lock,
        bm.created_date, bm.last_modified_date,
        r.page, r.completed, r.read_date, r.created_date, r.last_modified_date, r.device_id, r.device_name
        """;

    /// <summary>FROM clause; <paramref name="userParam"/> is the parameter holding the user id</summary>
    public static string From(string userParam) => $"""
        FROM book b
        JOIN book_metadata bm ON bm.book_id = b.id
        JOIN media md ON md.book_id = b.id
        JOIN series_metadata sm ON sm.series_id = b.series_id
        LEFT JOIN read_progress r ON r.book_id = b.id AND r.user_id = {userParam}
        """;

    public static BookDto Map(SqliteDataReader r)
    {
        var mediaType = r.GetString(15);
        var size = r.Long(10);
        return new BookDto
        {
            Id = r.GetString(0),
            SeriesId = r.GetString(1),
            SeriesTitle = r.GetString(2),
            LibraryId = r.GetString(3),
            Name = r.GetString(4),
            Url = r.GetString(5),
            Number = r.Int(6),
            Created = r.Time(7),
            LastModified = r.Time(8),
            FileLastModified = r.Time(9),
            SizeBytes = size,
            Size = ByteSize.Format(size),
            Deleted = !r.IsDBNull(11),
            FileHash = r.GetString(12),
            Oneshot = r.Bool(13),
            Media = new MediaDto
            {
                Status = r.GetString(14),
                MediaType = mediaType,
                PagesCount = r.Int(16),
                Comment = r.GetString(17),
                EpubDivinaCompatible = r.Bool(18),
                EpubIsKepub = r.Bool(19),
                MediaProfile = MediaProfiles.FromMediaType(mediaType),
            },
            Metadata = new BookMetadataDto
            {
                Title = r.GetString(20),
                TitleLock = r.Bool(21),
                Summary = r.GetString(22),
                SummaryLock = r.Bool(23),
                Number = r.GetString(24),
                NumberLock = r.Bool(25),
                NumberSort = r.Float(26),
                NumberSortLock = r.Bool(27),
                ReleaseDate = r.DateOrNull(28),
                ReleaseDateLock = r.Bool(29),
                AuthorsLock = r.Bool(30),
                TagsLock = r.Bool(31),
                Isbn = r.GetString(32),
                IsbnLock = r.Bool(33),
                LinksLock = r.Bool(34),
                Created = r.Time(35),
                LastModified = r.Time(36),
            },
            ReadProgress = r.IsDBNull(37) ? null : new ReadProgressDto
            {
                Page = r.GetInt32(37),
                Completed = r.Bool(38),
                ReadDate = r.Time(39),
                Created = r.Time(40),
                LastModified = r.Time(41),
                DeviceId = r.GetString(42),
                DeviceName = r.GetString(43),
            },
        };
    }

    private const string ChildrenSql = """
        WITH ids(id) AS (SELECT value FROM json_each($ids))
        SELECT 0, book_id, name, role, position FROM book_author WHERE book_id IN ids
        UNION ALL SELECT 1, book_id, tag, NULL, NULL FROM book_tag WHERE book_id IN ids
        UNION ALL SELECT 2, book_id, label, url, position FROM book_link WHERE book_id IN ids
        ORDER BY 1, 2, 5, 3
        """;

    public static List<BookDto> ReadAll(DbSession session, SqliteCommand command)
    {
        var list = new List<BookDto>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                list.Add(Map(reader));
            }
        }
        return FillChildren(session, list);
    }

    public static List<BookDto> FillChildren(DbSession session, List<BookDto> list)
    {
        if (list.Count == 0)
        {
            return list;
        }
        var authors = new Dictionary<string, List<AuthorDto>>(StringComparer.Ordinal);
        var tags = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var links = new Dictionary<string, List<WebLinkDto>>(StringComparer.Ordinal);
        var command = session.Command(ChildrenSql);
        command.P("$ids", Db.JsonArray(list.Select(b => b.Id)));
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetString(1);
                switch (reader.GetInt32(0))
                {
                    case 0: Get(authors, id).Add(new AuthorDto(reader.GetString(2), reader.GetString(3))); break;
                    case 1: Get(tags, id).Add(reader.GetString(2)); break;
                    case 2: Get(links, id).Add(new WebLinkDto(reader.GetString(2), reader.GetString(3))); break;
                }
            }
        }
        for (var i = 0; i < list.Count; i++)
        {
            var b = list[i];
            var hasAuthors = authors.TryGetValue(b.Id, out var a);
            var hasTags = tags.TryGetValue(b.Id, out var t);
            var hasLinks = links.TryGetValue(b.Id, out var l);
            if (hasAuthors || hasTags || hasLinks)
            {
                list[i] = b with
                {
                    Metadata = b.Metadata with
                    {
                        Authors = a ?? [],
                        Tags = t ?? [],
                        Links = l ?? [],
                    },
                };
            }
        }
        return list;
    }

    private static List<T> Get<T>(Dictionary<string, List<T>> map, string id)
    {
        if (!map.TryGetValue(id, out var list))
        {
            map[id] = list = [];
        }
        return list;
    }
}
