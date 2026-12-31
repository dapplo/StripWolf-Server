using System.Text;
using Microsoft.Data.Sqlite;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>Reads <see cref="Book"/>s: one row query plus one query for all authors, tags and links of the page</summary>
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
        r.page, r.completed, r.read_date, r.created_date, r.last_modified_date, r.device_id, r.device_name,
        bc.book_id, bc.series, bc.volume, bc.count, bc.alternate_series, bc.alternate_number, bc.alternate_count, bc.story_arc, bc.story_arc_number,
        bc.series_group, bc.imprint, bc.format, bc.notes, bc.scan_information, bc.review, bc.community_rating, bc.black_and_white, bc.manga,
        bc.age_rating, bc.language_iso, bc.gtin, bc.main_character_or_team, bc.page_count, md.content_kind, md.solid,
        (SELECT t.id FROM thumbnail t WHERE t.owner_kind = 'book' AND t.owner_id = b.id AND t.selected = 1 LIMIT 1), bm.isbn_source,
        CASE WHEN b.converted_source_stamp = b.file_size || ':' || b.file_last_modified THEN b.converted_file_size END,
        bm.reading_direction, bm.reading_direction_lock, bm.publisher, bm.publisher_lock
        """;

    /// <summary>
    /// FROM clause; <paramref name="userParam"/> is the parameter holding the user id. With <paramref name="first"/> (a source
    /// aliased <c>fts</c> with an <c>id</c> column, see <see cref="FullText.Source"/>) only its books, read in its order.
    /// </summary>
    public static string From(string userParam, string? first = null) => $"""
        {(first is null ? "FROM book b" : $"FROM {first}\nCROSS JOIN book b ON b.id = fts.id")}
        JOIN book_metadata bm ON bm.book_id = b.id
        JOIN media md ON md.book_id = b.id
        JOIN series_metadata sm ON sm.series_id = b.series_id
        LEFT JOIN read_progress r ON r.book_id = b.id AND r.user_id = {userParam}
        LEFT JOIN book_comicinfo bc ON bc.book_id = b.id
        """;

    /// <summary>
    /// <see cref="From"/> with only the tables that <paramref name="expressions"/> (the condition, the sort) mention, for counting the
    /// books of a search or sorting their ids. The result is the same, as every book has exactly one row in each joined table, but the
    /// rows of the other tables are not looked up for every book, and SQLite can read the books in the order of an index of their own.
    /// </summary>
    public static string FromFor(string userParam, string? first, params ReadOnlySpan<string> expressions)
    {
        var from = new StringBuilder(first is null ? "FROM book b" : $"FROM {first}\nCROSS JOIN book b ON b.id = fts.id");
        AppendJoin(from, "bm", "JOIN book_metadata bm ON bm.book_id = b.id", expressions);
        AppendJoin(from, "md", "JOIN media md ON md.book_id = b.id", expressions);
        AppendJoin(from, "sm", "JOIN series_metadata sm ON sm.series_id = b.series_id", expressions);
        AppendJoin(from, "r", $"LEFT JOIN read_progress r ON r.book_id = b.id AND r.user_id = {userParam}", expressions);
        AppendJoin(from, "bc", "LEFT JOIN book_comicinfo bc ON bc.book_id = b.id", expressions);
        return from.ToString();
    }

    private static void AppendJoin(StringBuilder from, string alias, string join, ReadOnlySpan<string> expressions)
    {
        foreach (var expression in expressions)
        {
            if (Db.Mentions(expression, alias))
            {
                from.Append('\n').Append(join);
                return;
            }
        }
    }

    /// <summary>
    /// The book of the row; one with a CBZ the server stored for its current file (library option <c>convertToCbz</c>) is presented as
    /// that CBZ (<see cref="Book.AsStoredCbz"/>)
    /// </summary>
    public static Book Map(SqliteDataReader r)
    {
        var book = MapOwn(r);
        return r.IsDBNull(71) ? book : book.AsStoredCbz(r.GetInt64(71));
    }

    private static Book MapOwn(SqliteDataReader r)
    {
        var mediaType = r.GetString(15);
        var size = r.Long(10);
        return new Book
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
            ThumbnailId = r.StrOrNull(69),
            Media = new Media
            {
                Status = r.GetString(14),
                MediaType = mediaType,
                PagesCount = r.Int(16),
                Comment = r.GetString(17),
                EpubDivinaCompatible = r.Bool(18),
                EpubIsKepub = r.Bool(19),
                MediaProfile = MediaProfiles.FromMediaType(mediaType),
                ContentKind = r.StrOrNull(67),
                Solid = r.Bool(68),
            },
            Metadata = new BookMetadata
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
                ComicInfo = r.IsDBNull(44) ? null : new BookComicInfo
                {
                    Series = r.StrOrNull(45),
                    Volume = r.IntOrNull(46),
                    Count = r.IntOrNull(47),
                    AlternateSeries = r.StrOrNull(48),
                    AlternateNumber = r.StrOrNull(49),
                    AlternateCount = r.IntOrNull(50),
                    StoryArc = r.StrOrNull(51),
                    StoryArcNumber = r.StrOrNull(52),
                    SeriesGroup = r.StrOrNull(53),
                    Imprint = r.StrOrNull(54),
                    Format = r.StrOrNull(55),
                    Notes = r.StrOrNull(56),
                    ScanInformation = r.StrOrNull(57),
                    Review = r.StrOrNull(58),
                    CommunityRating = r.IsDBNull(59) ? null : Math.Round((decimal)r.GetDouble(59), 2),
                    BlackAndWhite = r.StrOrNull(60),
                    Manga = r.StrOrNull(61),
                    AgeRating = r.StrOrNull(62),
                    LanguageIso = r.StrOrNull(63),
                    Gtin = r.StrOrNull(64),
                    MainCharacterOrTeam = r.StrOrNull(65),
                    PageCount = r.IntOrNull(66),
                },
                IsbnSource = r.GetString(32).Length == 0 || r.GetString(70).Length == 0 ? null : r.GetString(70),
                ReadingDirection = r.StrOrNull(72) ?? "",
                ReadingDirectionLock = r.Bool(73),
                Publisher = r.GetString(74),
                PublisherLock = r.Bool(75),
            },
            ReadProgress = r.IsDBNull(37) ? null : new ReadProgress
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

    private static readonly string ChildrenSql = $"""
        WITH ids(id) AS (SELECT value FROM json_each($ids))
        SELECT 0, book_id, name, role, position FROM {BookCreditSql.Of("SELECT id FROM ids")}
        UNION ALL SELECT 1, book_id, tag, NULL, NULL FROM book_tag WHERE book_id IN ids
        UNION ALL SELECT 2, book_id, label, url, position FROM book_link WHERE book_id IN ids
        UNION ALL SELECT 3, book_id, name, NULL, position FROM book_character WHERE book_id IN ids
        UNION ALL SELECT 4, book_id, name, NULL, position FROM book_team WHERE book_id IN ids
        UNION ALL SELECT 5, book_id, name, NULL, position FROM book_location WHERE book_id IN ids
        UNION ALL SELECT 6, book_id, isbn, NULL, position FROM book_isbn WHERE book_id IN ids
        ORDER BY 1, 2, 5, 3
        """;

    public static List<Book> ReadAll(DbSession session, SqliteCommand command)
    {
        var list = new List<Book>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                list.Add(Map(reader));
            }
        }
        return FillChildren(session, list);
    }

    public static List<Book> FillChildren(DbSession session, List<Book> list)
    {
        if (list.Count == 0)
        {
            return list;
        }
        var authors = new Dictionary<string, List<Author>>(StringComparer.Ordinal);
        var tags = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var links = new Dictionary<string, List<WebLink>>(StringComparer.Ordinal);
        var characters = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var teams = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var locations = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var isbns = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var command = session.Command(ChildrenSql);
        command.P("$ids", Db.JsonArray(list.Select(b => b.Id)));
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetString(1);
                switch (reader.GetInt32(0))
                {
                    case 0: Get(authors, id).Add(new Author(reader.GetString(2), reader.GetString(3))); break;
                    case 1: Get(tags, id).Add(reader.GetString(2)); break;
                    case 2: Get(links, id).Add(new WebLink(reader.GetString(2), reader.GetString(3))); break;
                    case 3: Get(characters, id).Add(reader.GetString(2)); break;
                    case 4: Get(teams, id).Add(reader.GetString(2)); break;
                    case 5: Get(locations, id).Add(reader.GetString(2)); break;
                    case 6: Get(isbns, id).Add(reader.GetString(2)); break;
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
                list[i] = b = b with
                {
                    Metadata = b.Metadata with
                    {
                        Authors = a ?? [],
                        Tags = t ?? [],
                        Links = l ?? [],
                    },
                };
            }
            if (isbns.TryGetValue(b.Id, out var found)
                && found.Where(isbn => isbn != b.Metadata.Isbn).Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } others)
            {
                // the ISBNs found beside the primary one (docs/isbn-lookup.md, "Several ISBNs")
                list[i] = b = b with { Metadata = b.Metadata with { OtherIsbns = others } };
            }
            if (b.Metadata.ComicInfo is { } comicInfo)
            {
                var hasCharacters = characters.TryGetValue(b.Id, out var c);
                var hasTeams = teams.TryGetValue(b.Id, out var tm);
                var hasLocations = locations.TryGetValue(b.Id, out var lc);
                if (hasCharacters || hasTeams || hasLocations)
                {
                    list[i] = b with
                    {
                        Metadata = b.Metadata with
                        {
                            ComicInfo = comicInfo with { Characters = c ?? [], Teams = tm ?? [], Locations = lc ?? [] },
                        },
                    };
                }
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
