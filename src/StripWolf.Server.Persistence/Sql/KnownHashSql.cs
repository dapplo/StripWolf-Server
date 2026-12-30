namespace StripWolf.Server.Persistence.Sql;

/// <summary>
/// The checksums a book is known by (docs/data-layer.md, "Checksums of a book"): <c>book.file_hash</c>, which stays through the server's own
/// writes, and the others in <c>book_known_hash</c>
/// </summary>
internal static class KnownHashSql
{
    /// <summary>The ids of the books known by the checksum <paramref name="hash"/> (an SQL parameter), possibly twice, for <c>IN (...)</c></summary>
    public static string BookIds(string hash) =>
        $"SELECT id FROM book WHERE file_hash = {hash} AND file_hash <> '' UNION ALL SELECT book_id FROM book_known_hash WHERE file_hash = {hash}";

    /// <summary>The checksum of the file as it is now ("" when not known) of book <c>b</c> with its <c>book_file_write</c> row <c>w</c> (LEFT JOIN)</summary>
    public const string OfFile = "CASE WHEN b.file_hash <> '' AND w.written_hash <> '' THEN w.written_hash ELSE b.file_hash END";

    /// <summary>Adds checksums a book is known by; does nothing for a book that is gone, and for "" and the ones it has</summary>
    public static void Add(DbSession session, string bookId, IEnumerable<string> hashes)
    {
        var insert = session.Command("""
            INSERT OR IGNORE INTO book_known_hash (book_id, file_hash)
            SELECT b.id, h.value FROM book b, json_each($hashes) h WHERE b.id = $b AND h.value <> '' AND h.value <> b.file_hash
            """);
        insert.P("$b", bookId).P("$hashes", Db.JsonArray(hashes));
        insert.ExecuteNonQuery();
    }

    /// <summary>
    /// The book's file has the checksum <paramref name="hash"/> now, but the book keeps its own (<c>book.file_hash</c>): an earlier version
    /// of the file is back
    /// </summary>
    public static void SetOfFile(DbSession session, string bookId, string hash)
    {
        var write = session.Command("""
            INSERT INTO book_file_write (book_id, content_hash, written_hash) SELECT id, file_hash, $h FROM book WHERE id = $b AND file_hash <> ''
            ON CONFLICT (book_id) DO UPDATE SET content_hash = CASE WHEN content_hash = '' THEN excluded.content_hash ELSE content_hash END,
                written_hash = excluded.written_hash
            """);
        write.P("$b", bookId).P("$h", hash);
        write.ExecuteNonQuery();
    }
}
