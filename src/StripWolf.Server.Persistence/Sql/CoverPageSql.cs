namespace StripWolf.Server.Persistence.Sql;

/// <summary>
/// Which page a book's cover is made from, in SQL (docs/architecture.md, "Covers"): the same rule as
/// <c>BookPageInfo.CoverPageOf</c>, for looking at many books without reading their pages
/// </summary>
internal static class CoverPageSql
{
    /// <summary>The first page typed FrontCover of the book with the key <paramref name="bookKey"/> (an SQL expression); NULL when there is none</summary>
    public static string TypedFrontCover(string bookKey) => $"""
        (SELECT MIN(fp.number) FROM media_page fp WHERE fp.book_key = {bookKey} AND fp.page_type IS NOT NULL AND {HasType("fp", "FrontCover")})
        """;

    /// <summary>The cover page: the first page typed FrontCover, else the first page readers show, else 1</summary>
    public static string CoverPage(string bookKey) => $"""
        COALESCE({TypedFrontCover(bookKey)},
            (SELECT sp.number FROM media_page sp WHERE sp.book_key = {bookKey}
                AND (sp.page_type IS NULL OR NOT ({HasType("sp", "Deleted")} OR {HasType("sp", "Advertisement")}))
                AND {PageHashSql.Skipped("sp")} = 0
             ORDER BY sp.number LIMIT 1), 1)
        """;

    // the stored types are normalized: canonical names separated by single spaces
    private static string HasType(string alias, string type) => $"instr(' ' || {alias}.page_type || ' ', ' {type} ') > 0";
}
