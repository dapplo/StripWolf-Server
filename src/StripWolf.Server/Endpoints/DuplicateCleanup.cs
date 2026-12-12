using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
using System.Globalization;
using System.Text;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Endpoints;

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
                row.Path, Cell(row.LibraryName), row.RelativePath, row.Size.ToString(CultureInfo.InvariantCulture), row.Format, row.Reason, row.Key,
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

    /// <summary>A name typed by an admin: a leading = + - @ would be a formula in a spreadsheet, so it gets a leading apostrophe</summary>
    private static string Cell(string value) => value.Length > 0 && value[0] is '=' or '+' or '-' or '@' ? "'" + value : value;
}
