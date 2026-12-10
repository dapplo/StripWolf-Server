using System.Text;

namespace StripWolf.Server.Data.Sql;

/// <summary>
/// Turns user text into a safe FTS5 query: every word becomes a quoted string with a prefix star (<c>"wolf"* "strip"*</c>),
/// so FTS syntax in the input (<c>"</c>, <c>*</c>, <c>:</c>, <c>NEAR</c>, <c>AND</c>, <c>-</c>, parentheses, column filters) is
/// treated as plain text. Words are ANDed. Returns null when nothing searchable is left (the search then matches nothing).
/// </summary>
internal static class FullText
{
    private const int MaxTerms = 12;
    private const int MaxTermLength = 64;

    public static string? ToMatchQuery(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var builder = new StringBuilder();
        var terms = 0;
        var term = new StringBuilder();
        void Flush()
        {
            if (term.Length == 0)
            {
                return;
            }
            if (terms < MaxTerms)
            {
                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }
                // only letters and digits reach FTS (the unicode61 tokenizer splits on everything else anyway); quotes cannot appear
                builder.Append('"').Append(term).Append("\"*");
                terms++;
            }
            term.Clear();
        }
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                if (term.Length < MaxTermLength)
                {
                    term.Append(c);
                }
            }
            else
            {
                Flush();
            }
        }
        Flush();
        return terms == 0 ? null : builder.ToString();
    }
}
