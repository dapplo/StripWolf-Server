using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>
/// The users' marks on series and books (<c>reading_mark_series</c>, <c>reading_mark_book</c>). A mark ends by reading, and that is
/// not written anywhere: it is compared with the read dates, so marking a book unread again brings the mark back too.
/// </summary>
internal static class ReadingMarkSql
{
    public static string Name(ReadingMarkKind kind) => kind == ReadingMarkKind.WantToRead ? "WANT_TO_READ" : "SET_ASIDE";

    /// <summary>The series rows <c>m</c> of <paramref name="kind"/> that count now; <c>mrs</c> is the user's progress in the series and <c>s</c> the series</summary>
    public static string ActiveSeries(ReadingMarkKind kind) =>
        $"m.mark = '{Name(kind)}' AND m.set_date IS NOT NULL AND " + (kind == ReadingMarkKind.WantToRead
            ? "NOT (mrs.series_id IS NOT NULL AND mrs.read_count >= s.book_count AND mrs.most_recent_read_date > m.set_date)"
            : "(mrs.most_recent_read_date IS NULL OR mrs.most_recent_read_date <= m.set_date)");

    /// <summary>The joins <see cref="ActiveSeries"/> needs</summary>
    public const string FromSeries = """
        FROM reading_mark_series m JOIN series s ON s.id = m.series_id JOIN series_metadata sm ON sm.series_id = s.id
        LEFT JOIN read_progress_series mrs ON mrs.user_id = m.user_id AND mrs.series_id = m.series_id
        """;

    /// <summary>The wanted books that count now, with the user's progress <c>mr</c></summary>
    public const string FromBooks = """
        FROM reading_mark_book m JOIN book b ON b.id = m.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
        LEFT JOIN read_progress mr ON mr.user_id = m.user_id AND mr.book_id = m.book_id
        """;

    /// <inheritdoc cref="FromBooks"/>
    public const string ActiveBook = "m.mark = 'WANT_TO_READ' AND m.set_date IS NOT NULL AND NOT (mr.book_id IS NOT NULL AND mr.completed = 1 AND mr.read_date > m.set_date)";

    /// <summary>The user set the series <paramref name="seriesId"/> (a column) aside</summary>
    public static string IsSetAside(string userParam, string seriesId) => $"""
        EXISTS (SELECT 1 FROM reading_mark_series m LEFT JOIN read_progress_series mrs ON mrs.user_id = m.user_id AND mrs.series_id = m.series_id
            WHERE m.user_id = {userParam} AND m.series_id = {seriesId} AND {ActiveSeries(ReadingMarkKind.SetAside)})
        """;

    /// <summary>The marks of a series go along to the one that took its books (a mark there stays)</summary>
    public static void CarrySeries(DbSession session, string fromSeriesId, string toSeriesId)
    {
        var copy = session.Command("""
            INSERT OR IGNORE INTO reading_mark_series (user_id, series_id, mark, set_date, changed_date)
            SELECT user_id, $to, mark, set_date, changed_date FROM reading_mark_series WHERE series_id = $from AND set_date IS NOT NULL
            """);
        copy.P("$from", fromSeriesId).P("$to", toSeriesId);
        copy.ExecuteNonQuery();
    }

    /// <summary>The marks and the reading history of a book go along to the one that replaces it</summary>
    public static void CarryBook(DbSession session, string fromBookId, string toBookId)
    {
        var marks = session.Command("""
            INSERT OR IGNORE INTO reading_mark_book (user_id, book_id, mark, set_date, changed_date)
            SELECT user_id, $to, mark, set_date, changed_date FROM reading_mark_book WHERE book_id = $from AND set_date IS NOT NULL
            """);
        marks.P("$from", fromBookId).P("$to", toBookId);
        marks.ExecuteNonQuery();
        var history = session.Command("UPDATE reading_history SET book_id = $to WHERE book_id = $from");
        history.P("$from", fromBookId).P("$to", toBookId);
        history.ExecuteNonQuery();
    }
}
