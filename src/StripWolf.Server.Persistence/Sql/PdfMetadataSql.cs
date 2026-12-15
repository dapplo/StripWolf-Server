using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>
/// The book fields a PDF's document information filled (table <c>book_pdf_metadata</c>, docs/architecture.md, "PDF metadata"). A field
/// that still holds the PDF's value counts as empty for a catalogue lookup and for the next analysis; any other value is never touched.
/// </summary>
internal static class PdfMetadataSql
{
    /// <summary>What the PDF filled; null fields were not filled from it. Authors and tags hold one name per line.</summary>
    internal sealed record Filled(string? Title, string? Summary, string? Authors, string? Tags);

    /// <summary>The fields of <c>book_pdf_metadata</c></summary>
    internal enum Field
    {
        Title,
        Summary,
        Authors,
        Tags,
    }

    public static Filled? Get(DbSession session, string bookId)
    {
        var command = session.Command("SELECT title, summary, authors, tags FROM book_pdf_metadata WHERE book_id = $b");
        command.P("$b", bookId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new Filled(reader.StrOrNull(0), reader.StrOrNull(1), reader.StrOrNull(2), reader.StrOrNull(3)) : null;
    }

    /// <summary>Stores what the PDF filled (the row goes when nothing is left)</summary>
    public static void Set(DbSession session, string bookId, Filled filled)
    {
        if (filled is { Title: null, Summary: null, Authors: null, Tags: null })
        {
            var delete = session.Command("DELETE FROM book_pdf_metadata WHERE book_id = $b");
            delete.P("$b", bookId);
            delete.ExecuteNonQuery();
            return;
        }
        var upsert = session.Command("""
            INSERT INTO book_pdf_metadata (book_id, title, summary, authors, tags) VALUES ($b, $t, $s, $a, $g)
            ON CONFLICT (book_id) DO UPDATE SET title = excluded.title, summary = excluded.summary, authors = excluded.authors, tags = excluded.tags
            """);
        upsert.P("$b", bookId).P("$t", filled.Title).P("$s", filled.Summary).P("$a", filled.Authors).P("$g", filled.Tags);
        upsert.ExecuteNonQuery();
    }

    /// <summary>Forgets that <paramref name="fields"/> came from the PDF (they were edited or filled from elsewhere)</summary>
    public static void Forget(DbSession session, string bookId, IReadOnlyCollection<Field> fields)
    {
        if (fields.Count == 0 || Get(session, bookId) is not { } filled)
        {
            return;
        }
        Set(session, bookId, new Filled(
            fields.Contains(Field.Title) ? null : filled.Title,
            fields.Contains(Field.Summary) ? null : filled.Summary,
            fields.Contains(Field.Authors) ? null : filled.Authors,
            fields.Contains(Field.Tags) ? null : filled.Tags));
    }

    /// <summary>The book's authors as one comparable line per author: writers by name, other roles with their role</summary>
    public static string AuthorsKey(DbSession session, string bookId)
    {
        var command = session.Command("SELECT name, role FROM book_author WHERE book_id = $b ORDER BY position");
        command.P("$b", bookId);
        var lines = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var role = reader.GetString(1);
            lines.Add(string.Equals(role, "writer", StringComparison.OrdinalIgnoreCase) ? reader.GetString(0) : role + ":" + reader.GetString(0));
        }
        return Key(lines, sort: false);
    }

    /// <summary>The book's tags as one comparable text</summary>
    public static string TagsKey(DbSession session, string bookId)
    {
        var command = session.Command("SELECT tag FROM book_tag WHERE book_id = $b");
        command.P("$b", bookId);
        var tags = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            tags.Add(reader.GetString(0));
        }
        return Key(tags, sort: true);
    }

    /// <summary>Writers stored as <see cref="Filled.Authors"/></summary>
    public static string Lines(IEnumerable<string> values) => string.Join('\n', values.Select(value => value.Trim()));

    /// <summary>Compares lists case-insensitively (tags in any order)</summary>
    public static string Key(IEnumerable<string> values, bool sort)
    {
        var lines = values.Select(value => value.Trim().ToLowerInvariant()).Where(value => value.Length > 0);
        return string.Join('\n', sort ? lines.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal) : lines);
    }

    /// <summary>Whether the book's authors are still exactly the writers the PDF filled</summary>
    public static bool AuthorsFromPdf(DbSession session, string bookId, Filled? filled) =>
        filled?.Authors is { } authors && AuthorsKey(session, bookId) == Key(authors.Split('\n'), sort: false);
}
