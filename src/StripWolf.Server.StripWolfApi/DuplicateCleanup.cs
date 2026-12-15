using StripWolf.Server.Contracts.Komga;
using System.Globalization;
using System.Text;

namespace StripWolf.Server.StripWolfApi;

/// <summary>The download of <c>GET /api/stripwolf/v1/duplicates/cleanup</c>: the copies that are not kept, as CSV or plain text</summary>
internal static class DuplicateCleanup
{
    private static readonly string[] Columns = ["path", "library", "relativePath", "size", "format", "reason", "key", "keptPath", "libraryWritable", "bookId"];

    /// <summary>RFC 4180 CSV (comma, CRLF, every field quoted), one row per copy, with a header row</summary>
    public static string Csv(IReadOnlyList<DuplicateCleanupRow> rows)
    {
        var text = new StringBuilder();
        text.AppendJoin(',', Columns).Append("\r\n");
        foreach (var row in rows)
        {
            string[] fields =
            [
                row.Path, Cell(row.LibraryName), Cell(row.RelativePath), row.Size.ToString(CultureInfo.InvariantCulture), row.Format, row.Reason, Cell(row.Key),
                row.KeptPath, row.Writable ? "true" : "false", row.BookId,
            ];
            text.AppendJoin(',', fields.Select(Quote)).Append("\r\n");
        }
        return text.ToString();
    }

    /// <summary>
    /// One full path per line (LF), preceded by '#' comment lines. A path containing a line break is left out (a script reading the
    /// lines would otherwise see two other paths): the comment says how many, the CSV has them.
    /// </summary>
    public static string Text(IReadOnlyList<DuplicateCleanupRow> rows)
    {
        var text = new StringBuilder();
        text.Append("# StripWolf Server: copies of duplicates that are not kept, one full path per line (as the server sees it)\n");
        var unsafePaths = rows.Count(row => row.Path.AsSpan().IndexOfAny('\n', '\r') >= 0);
        if (unsafePaths > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"# {unsafePaths} path(s) with a line break are left out; the CSV download lists them\n");
        }
        foreach (var row in rows.Where(row => row.Path.AsSpan().IndexOfAny('\n', '\r') < 0))
        {
            text.Append(row.Path).Append('\n');
        }
        return text.ToString();
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>
    /// A value that does not start with a path root (a library name typed by an admin, a file name inside the library, a number read
    /// from a book): a leading = + - @, tab or carriage return would be a formula in a spreadsheet, so it gets a leading apostrophe.
    /// The full paths in <c>path</c> and <c>keptPath</c> start with the library root and stay exactly as they are, for scripts.
    /// </summary>
    private static string Cell(string value) => value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
}
