using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
namespace StripWolf.Server.Persistence.Sql;

/// <summary>
/// Books of read-only libraries that an upload supersedes (<c>book.supersedes_book_id</c> of the replacement). An original is
/// <em>superseded</em> while its replacement exists and is not deleted; it is then hidden from lists, search, on-deck and sync (as if
/// it were deleted) but stays on disk and reachable by id. Deleting the replacement brings it back.
/// </summary>
internal static class SupersedeSql
{
    /// <summary>
    /// True when the book <paramref name="alias"/> has a live replacement that the caller can see (a user who cannot see the
    /// writable library keeps seeing the original).
    /// </summary>
    public static string HiddenFor(LibraryAccess access, SqlParams p, string alias = "b")
    {
        var visible = AccessSql.Predicate(access, p, "sup.library_id", "sup.series_id", "supm");
        return $"""
            EXISTS (SELECT 1 FROM book sup JOIN series_metadata supm ON supm.series_id = sup.series_id
                WHERE sup.supersedes_book_id = {alias}.id AND sup.deleted_date IS NULL AND {visible})
            """;
    }

    /// <summary>
    /// The book is listed for the caller: not hidden by a replacement (the negation of <see cref="HiddenFor"/>) and not an ignored
    /// file (for book aliases that do not go through <see cref="AccessSql.Books"/>, such as the next book of on-deck)
    /// </summary>
    public static string ListedFor(LibraryAccess access, SqlParams p, string alias = "b") =>
        (access.IncludeIgnored ? "" : $"{alias}.ignored_reason IS NULL AND ") + "NOT " + HiddenFor(access, p, alias);

    /// <summary>
    /// For the series aggregates (book count, read counters) that do not depend on the user: the book is part of the catalogue (not an
    /// ignored file) and has no live replacement at all.
    /// </summary>
    public static string Counted(string alias) =>
        $"{alias}.ignored_reason IS NULL AND NOT EXISTS (SELECT 1 FROM book sup WHERE sup.supersedes_book_id = {alias}.id AND sup.deleted_date IS NULL)";

    /// <summary>
    /// After replacements were added, deleted or restored: refreshes the series of their originals (counts, read counters) and logs
    /// the originals as changed, so sync clients drop or get them back.
    /// </summary>
    public static void RefreshOriginalsOf(DbSession session, IEnumerable<string> replacementIds)
    {
        var find = session.Command("SELECT o.id, o.series_id FROM book r JOIN book o ON o.id = r.supersedes_book_id WHERE r.id = $r");
        var series = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in replacementIds)
        {
            find.Parameters.Clear();
            find.P("$r", id);
            using var reader = find.ExecuteReader();
            if (reader.Read())
            {
                Writes.Log(session, ChangeKind.Book, reader.GetString(0));
                series.Add(reader.GetString(1));
            }
        }
        foreach (var seriesId in series)
        {
            MetadataWrites.RefreshSeriesAggregates(session, seriesId);
        }
    }
}
