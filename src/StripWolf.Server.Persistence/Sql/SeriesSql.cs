using Microsoft.Data.Sqlite;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>Reads <see cref="Series"/>s: one row query plus one query for all child lists of the page</summary>
internal static class SeriesSql
{
    /// <summary>Columns in the order <see cref="Map"/> reads them</summary>
    public const string Columns = """
        s.id, s.library_id, s.name, s.url, s.created_date, s.last_modified_date, s.file_last_modified, s.book_count, s.oneshot, s.deleted_date,
        sm.status, sm.status_lock, sm.title, sm.title_lock, sm.title_sort, sm.title_sort_lock, sm.summary, sm.summary_lock,
        sm.reading_direction, sm.reading_direction_lock, sm.publisher, sm.publisher_lock, sm.age_rating, sm.age_rating_lock,
        sm.language, sm.language_lock, sm.genres_lock, sm.tags_lock, sm.total_book_count, sm.total_book_count_lock,
        sm.sharing_labels_lock, sm.links_lock, sm.alternate_titles_lock, sm.created_date, sm.last_modified_date,
        sm.books_release_date, sm.books_summary, sm.books_summary_number, sm.books_created_date, sm.books_last_modified_date,
        rs.read_count, rs.in_progress_count
        """;

    /// <summary>
    /// The column after <see cref="Columns"/>: the id of the cover the user sees (needs <see cref="From"/>'s alias <c>l</c>);
    /// <paramref name="userParam"/> is the parameter holding the user id
    /// </summary>
    public static string CoverColumn(string userParam) => ", " + ThumbnailSql.SeriesCoverIdExpression(userParam);

    /// <summary>FROM clause; <paramref name="userParam"/> is the parameter holding the user id</summary>
    /// <summary>
    /// FROM clause; with <paramref name="first"/> (a source aliased <c>fts</c> with an <c>id</c> column, see
    /// <see cref="FullText.Source"/>) only its series, read in its order.
    /// </summary>
    public static string From(string userParam, string? first = null) => $"""
        {(first is null ? "FROM series s" : $"FROM {first}\nCROSS JOIN series s ON s.id = fts.id")}
        JOIN library l ON l.id = s.library_id
        JOIN series_metadata sm ON sm.series_id = s.id
        LEFT JOIN read_progress_series rs ON rs.series_id = s.id AND rs.user_id = {userParam}
        """;

    public static Series Map(SqliteDataReader r)
    {
        var bookCount = r.Int(7);
        var read = r.Int(40);
        var inProgress = r.Int(41);
        return new Series
        {
            Id = r.GetString(0),
            LibraryId = r.GetString(1),
            Name = r.GetString(2),
            Url = r.GetString(3),
            Created = r.Time(4),
            LastModified = r.Time(5),
            FileLastModified = r.Time(6),
            BooksCount = bookCount,
            BooksReadCount = read,
            BooksInProgressCount = inProgress,
            BooksUnreadCount = Math.Max(0, bookCount - read - inProgress),
            Oneshot = r.Bool(8),
            ThumbnailId = r.FieldCount > 42 ? r.StrOrNull(42) : null,
            Deleted = !r.IsDBNull(9),
            Metadata = new SeriesMetadata
            {
                Status = r.GetString(10),
                StatusLock = r.Bool(11),
                Title = r.GetString(12),
                TitleLock = r.Bool(13),
                TitleSort = r.GetString(14),
                TitleSortLock = r.Bool(15),
                Summary = r.GetString(16),
                SummaryLock = r.Bool(17),
                ReadingDirection = r.Str(18),
                ReadingDirectionLock = r.Bool(19),
                Publisher = r.GetString(20),
                PublisherLock = r.Bool(21),
                AgeRating = r.IntOrNull(22),
                AgeRatingLock = r.Bool(23),
                Language = r.GetString(24),
                LanguageLock = r.Bool(25),
                GenresLock = r.Bool(26),
                TagsLock = r.Bool(27),
                TotalBookCount = r.IntOrNull(28),
                TotalBookCountLock = r.Bool(29),
                SharingLabelsLock = r.Bool(30),
                LinksLock = r.Bool(31),
                AlternateTitlesLock = r.Bool(32),
                Created = r.Time(33),
                LastModified = r.Time(34),
            },
            BooksMetadata = new BookMetadataAggregation
            {
                ReleaseDate = r.DateOrNull(35),
                Summary = r.GetString(36),
                SummaryNumber = r.GetString(37),
                Created = r.Time(38),
                LastModified = r.Time(39),
            },
        };
    }

    private const string ChildrenSql = """
        WITH ids(id) AS (SELECT value FROM json_each($ids))
        SELECT 0, series_id, genre, NULL, NULL FROM series_genre WHERE series_id IN ids
        UNION ALL SELECT 1, series_id, tag, NULL, NULL FROM series_tag WHERE series_id IN ids
        UNION ALL SELECT 2, series_id, label, NULL, NULL FROM series_sharing_label WHERE series_id IN ids
        UNION ALL SELECT 3, series_id, label, url, position FROM series_link WHERE series_id IN ids
        UNION ALL SELECT 4, series_id, label, title, position FROM series_alternate_title WHERE series_id IN ids
        UNION ALL SELECT 5, series_id, name, role, position FROM series_books_author WHERE series_id IN ids
        UNION ALL SELECT 6, series_id, tag, NULL, NULL FROM series_books_tag WHERE series_id IN ids
        ORDER BY 1, 2, 5, 3
        """;

    /// <summary>Reads the rows of <paramref name="command"/> and fills in their child lists with one more query</summary>
    public static List<Series> ReadAll(DbSession session, SqliteCommand command)
    {
        var list = new List<Series>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                list.Add(Map(reader));
            }
        }
        return FillChildren(session, list);
    }

    public static List<Series> FillChildren(DbSession session, List<Series> list)
    {
        if (list.Count == 0)
        {
            return list;
        }
        var children = new Dictionary<string, Children>(list.Count, StringComparer.Ordinal);
        var command = session.Command(ChildrenSql);
        command.P("$ids", Db.JsonArray(list.Select(s => s.Id)));
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetString(1);
                if (!children.TryGetValue(id, out var c))
                {
                    children[id] = c = new Children();
                }
                switch (reader.GetInt32(0))
                {
                    case 0: c.Genres.Add(reader.GetString(2)); break;
                    case 1: c.Tags.Add(reader.GetString(2)); break;
                    case 2: c.SharingLabels.Add(reader.GetString(2)); break;
                    case 3: c.Links.Add(new WebLink(reader.GetString(2), reader.GetString(3))); break;
                    case 4: c.AlternateTitles.Add(new AlternateTitle(reader.GetString(2), reader.GetString(3))); break;
                    case 5: c.Authors.Add(new Author(reader.GetString(2), reader.GetString(3))); break;
                    case 6: c.BookTags.Add(reader.GetString(2)); break;
                }
            }
        }
        for (var i = 0; i < list.Count; i++)
        {
            if (children.TryGetValue(list[i].Id, out var c))
            {
                var s = list[i];
                list[i] = s with
                {
                    Metadata = s.Metadata with
                    {
                        Genres = c.Genres,
                        Tags = c.Tags,
                        SharingLabels = c.SharingLabels,
                        Links = c.Links,
                        AlternateTitles = c.AlternateTitles,
                    },
                    BooksMetadata = s.BooksMetadata with { Authors = c.Authors, Tags = c.BookTags },
                };
            }
        }
        return list;
    }

    private sealed class Children
    {
        public List<string> Genres { get; } = [];
        public List<string> Tags { get; } = [];
        public List<string> SharingLabels { get; } = [];
        public List<WebLink> Links { get; } = [];
        public List<AlternateTitle> AlternateTitles { get; } = [];
        public List<Author> Authors { get; } = [];
        public List<string> BookTags { get; } = [];
    }
}
