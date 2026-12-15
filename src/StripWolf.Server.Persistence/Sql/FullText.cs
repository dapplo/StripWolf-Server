using StripWolf.Server.Application.Persistence;
using System.Text;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>
/// Turns user text into a safe FTS5 query: every word becomes a quoted string with a prefix star (<c>"wolf"* "strip"*</c>),
/// so FTS syntax in the input (<c>"</c>, <c>*</c>, <c>:</c>, <c>NEAR</c>, <c>AND</c>, <c>-</c>, parentheses, column filters) is
/// treated as plain text. Words are ANDed. Returns null when nothing searchable is left (the search then matches nothing).
/// </summary>
internal static class FullText
{
    private const int MaxTerms = 12;
    private const int MaxTermLength = 64;

    /// <summary>
    /// The matches of the FTS query in <paramref name="matchParam"/> for one <paramref name="kind"/> of document, as a FROM source
    /// with the columns <c>id</c> (the entity id) and <c>rank</c> (bm25, lower is better). Callers join their entity table with
    /// <c>CROSS JOIN</c> after it, so the matches drive the query: the planner (without statistics, as after a first scan) otherwise
    /// put the index lookup inside the loop over every book and ran the match once per book (9 seconds for 10,700 books). The LIMIT
    /// keeps SQLite from flattening the subquery into the outer join, which would give it that choice back.
    /// </summary>
    public static string Source(string kind, string matchParam) => $"""
        (SELECT d.entity_id AS id, bm25(search_fts) AS rank FROM search_fts CROSS JOIN search_doc d ON d.rowid = search_fts.rowid
            WHERE search_fts MATCH {matchParam} AND d.kind = '{kind}' LIMIT -1) fts
        """;

    public static string? ToMatchQuery(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        if (IsbnTerm(text) is { } isbn)
        {
            return '"' + isbn + "\"*";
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

    /// <summary>
    /// An ISBN typed with hyphens or spaces (<c>978-3-551-71234-5</c>, <c>3-551-71234-X</c>) as the one term the index holds: the
    /// ISBN-13 digits (books store their ISBN as ISBN-13, see docs/comicinfo.md). Null for anything else (searched word by word).
    /// </summary>
    internal static string? IsbnTerm(string text)
    {
        var digits = new StringBuilder(13);
        foreach (var c in text.Trim())
        {
            if (char.IsAsciiDigit(c) || (c is 'X' or 'x' && digits.Length == 9))
            {
                digits.Append(char.ToUpperInvariant(c));
            }
            else if (c is not ('-' or ' '))
            {
                return null;
            }
        }
        if (digits.Length == 10)
        {
            var sum = 0;
            for (var i = 0; i < 10; i++)
            {
                sum += (digits[i] == 'X' ? 10 : digits[i] - '0') * (10 - i);
            }
            if (sum % 11 != 0)
            {
                return null;
            }
            digits.Remove(9, 1).Insert(0, "978");
            var check = 0;
            for (var i = 0; i < 12; i++)
            {
                check += (digits[i] - '0') * (i % 2 == 0 ? 1 : 3);
            }
            return digits.Append((char)('0' + (10 - check % 10) % 10)).ToString();
        }
        return digits.Length == 13 && digits[12] != 'X' && text.Trim().Length > 13 ? digits.ToString() : null;
    }
}
