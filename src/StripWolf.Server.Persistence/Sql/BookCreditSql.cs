namespace StripWolf.Server.Persistence.Sql;

/// <summary>
/// The people of the books: the stored ones, and for a book without a writer the person its author folder is named after
/// (<c>series.folder_author</c>, docs/folder-structure.md). That one is never stored with the book, so a catalogue still fills the
/// writer in and the name goes when the folder is described differently. Authors an admin locked stay as they are.
/// </summary>
internal static class BookCreditSql
{
    /// <summary>A subquery to use in place of the table <c>book_author</c> when searching for people</summary>
    public static readonly string All = Select("", "");

    /// <summary>
    /// The same for some books: <paramref name="books"/> is an id or a select of ids. SQLite does not carry a join into both halves, so
    /// it would read the people of every book.
    /// </summary>
    public static string Of(string books) => Select($"WHERE book_id IN ({books})", $"AND fb.id IN ({books})");

    private static string Select(string stored, string named) => $"""
        (SELECT book_id, position, name, role FROM book_author {stored}
         UNION ALL
         SELECT fb.id, -1, fs.folder_author COLLATE NOCASE, 'writer' COLLATE NOCASE
         FROM series fs JOIN book fb ON fb.series_id = fs.id JOIN book_metadata fm ON fm.book_id = fb.id
         WHERE fs.folder_author IS NOT NULL AND fm.authors_lock = 0
           AND NOT EXISTS (SELECT 1 FROM book_author fa WHERE fa.book_id = fb.id AND fa.role = 'writer') {named})
        """;
}
