using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>SQL for repeated pages (docs/architecture.md, "Repeated pages")</summary>
internal static class PageHashSql
{
    /// <summary>The actions that make readers skip a page, as an SQL list</summary>
    public const string SkipActions = $"('{PageHashActions.DeleteAuto}', '{PageHashActions.DeleteManual}')";

    /// <summary>
    /// 1 when readers skip the <c>media_page</c> row <paramref name="alias"/>: its image has a skipping decision and its book is in a
    /// library with <c>hash_pages</c>; else 0. Uses <c>ix_media_page_hash</c>'s column and the page_hash primary key only.
    /// </summary>
    public static string Skipped(string alias) => $"""
        (CASE WHEN {alias}.file_hash <> ''
            AND EXISTS (SELECT 1 FROM page_hash ph WHERE ph.hash = {alias}.file_hash AND ph.action IN {SkipActions})
            AND EXISTS (SELECT 1 FROM book sb JOIN library sl ON sl.id = sb.library_id WHERE sb.book_key = {alias}.book_key AND sl.hash_pages = 1)
         THEN 1 ELSE 0 END)
        """;

    /// <summary>The pages of the books that count (not in the trash, in a library with <c>hash_pages</c>): joins <c>b</c> and <c>l</c></summary>
    public const string CountedPages = """
        media_page mp JOIN book b ON b.book_key = mp.book_key JOIN library l ON l.id = b.library_id
        """;

    public const string Counted = "b.deleted_date IS NULL AND l.hash_pages = 1";

    /// <summary>One file per book, identical files once: copies of one book must not make its pages look repeated</summary>
    public const string FileKey = "CASE WHEN b.file_hash <> '' THEN b.file_hash ELSE b.id END";
}
