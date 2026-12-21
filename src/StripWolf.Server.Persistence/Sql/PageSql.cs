using Microsoft.Data.Sqlite;
using StripWolf.Server.Application.Persistence;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>How the rows of <c>media_page</c> are kept small (docs/architecture.md, "Page rows")</summary>
internal static class PageSql
{
    /// <summary>
    /// The media types stored as their index in this list (SQLite keeps 0 and 1 without any bytes, so the most common come first).
    /// Append only: the index is what the database holds. Any other media type is stored as its text.
    /// </summary>
    public static readonly string[] MediaTypes =
    [
        "image/jpeg", "image/webp", "image/png", "image/gif", "image/avif", "image/jxl", "image/bmp", "image/tiff", "image/qoi",
    ];

    /// <summary>The key of the book with the id in the parameter <paramref name="idParameter"/> (<c>media_page.book_key</c>)</summary>
    public static string BookKey(string idParameter) => $"(SELECT book_key FROM book WHERE id = {idParameter})";

    /// <summary>The stored value of a media type: its code, else the text</summary>
    public static object MediaTypeValue(string mediaType) => Array.IndexOf(MediaTypes, mediaType) is >= 0 and var code ? code : mediaType;

    /// <summary><see cref="MediaTypeValue"/> of a text column in SQL</summary>
    public static string MediaTypeCode(string column) =>
        $"CASE {column} {string.Join(' ', MediaTypes.Select((type, code) => $"WHEN '{type}' THEN {code}"))} ELSE {column} END";

    /// <summary>The media type of a stored value</summary>
    public static string PageMediaType(this SqliteDataReader reader, int i) => reader.GetValue(i) switch
    {
        long code when code >= 0 && code < MediaTypes.Length => MediaTypes[code],
        string text => text,
        _ => "",
    };

    /// <summary>
    /// The pages whose CRC-32 and size alone say which archive entry they are, so their entry name is not stored: both are known and no
    /// other page of the book has the same
    /// </summary>
    public static HashSet<MediaPageInput> IdentifiedPages(IReadOnlyList<MediaPageInput> pages) =>
        pages.Where(page => page is { Crc32: not null, FileSize: not null }).GroupBy(page => (page.Crc32, page.FileSize))
            .Where(group => group.Count() == 1).Select(group => group.First()).ToHashSet((IEqualityComparer<MediaPageInput>)ReferenceEqualityComparer.Instance);
}
