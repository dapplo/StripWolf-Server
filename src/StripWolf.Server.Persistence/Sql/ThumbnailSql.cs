using StripWolf.Server.Application.Persistence;
namespace StripWolf.Server.Persistence.Sql;

/// <summary>SQL for choosing the thumbnail a series shows</summary>
internal static class ThumbnailSql
{
    /// <summary>
    /// Expression giving the id of the thumbnail series <c>s</c> shows (needs aliases s and l = its library):
    /// its own selected thumbnail, otherwise the selected thumbnail of the book a person chose (<c>series_cover_book</c>, while that book
    /// is still a live book of the series), otherwise the selected thumbnail of a book chosen by the library's seriesCover
    /// (FIRST, LAST, FIRST_UNREAD_OR_FIRST, FIRST_UNREAD_OR_LAST; "unread" = not completed by the user).
    /// The CROSS JOINs fix the join order (SQLite never reorders a CROSS JOIN): the series' books first, through ix_book_series.
    /// Without planner statistics (a database that was never analyzed) SQLite otherwise starts from every book thumbnail
    /// (ix_thumbnail_owner on owner_kind alone), which made each series cost a scan of all thumbnails.
    /// </summary>
    public static string SeriesCoverIdExpression(string userParam) => $"""
        COALESCE(
            (SELECT t.id FROM thumbnail t WHERE t.owner_kind = 'series' AND t.owner_id = s.id AND t.selected = 1 LIMIT 1),
            (SELECT t.id FROM series_cover_book scb
                CROSS JOIN book cb ON cb.id = scb.book_id
                CROSS JOIN thumbnail t ON t.owner_kind = 'book' AND t.owner_id = cb.id AND t.selected = 1
                WHERE scb.series_id = s.id AND cb.series_id = s.id AND cb.deleted_date IS NULL AND cb.ignored_reason IS NULL
                LIMIT 1),
            (SELECT t.id FROM book cb
                CROSS JOIN book_metadata cbm ON cbm.book_id = cb.id
                CROSS JOIN thumbnail t ON t.owner_kind = 'book' AND t.owner_id = cb.id AND t.selected = 1
                LEFT JOIN read_progress crp ON crp.book_id = cb.id AND crp.user_id = {userParam}
                WHERE cb.series_id = s.id AND cb.deleted_date IS NULL AND cb.ignored_reason IS NULL
                ORDER BY
                    CASE WHEN l.series_cover IN ('FIRST_UNREAD_OR_FIRST', 'FIRST_UNREAD_OR_LAST') THEN COALESCE(crp.completed, 0) ELSE 0 END,
                    CASE WHEN l.series_cover = 'LAST' OR (l.series_cover = 'FIRST_UNREAD_OR_LAST' AND COALESCE(crp.completed, 0) = 1)
                         THEN -cbm.number_sort ELSE cbm.number_sort END,
                    cb.number
                LIMIT 1))
        """;
}
