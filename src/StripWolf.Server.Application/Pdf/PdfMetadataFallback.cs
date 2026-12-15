using System.Text.RegularExpressions;

namespace StripWolf.Server.Application.Pdf;

/// <summary>
/// The book metadata a PDF's document information dictionary offers as fallbacks (docs/architecture.md, "PDF metadata"): the
/// <c>/Title</c>, <c>/Author</c> (writers), <c>/Subject</c> (summary) and <c>/Keywords</c> (tags), each only when it looks like real
/// metadata. PDFs often carry what a scanner, word processor or converter wrote there ("untitled", "Microsoft Word - scan.doc",
/// "Administrator", "Adobe Acrobat 9.0"): such values are dropped. The values only fill empty fields (see
/// <see cref="Persistence.IScanRepository.ApplyPdfMetadataAsync"/>).
/// </summary>
public static partial class PdfMetadataFallback
{
    private const int MaxTitle = 300;
    private const int MaxSummary = 4000;
    private const int MaxAuthor = 120;
    private const int MaxAuthors = 10;
    private const int MaxTag = 60;
    private const int MaxTags = 20;

    /// <summary>The fallbacks of <paramref name="metadata"/> for the file <paramref name="fileName"/>, or null when nothing is usable</summary>
    public static BookMetadataInput? From(PdfMetadata metadata, string fileName)
    {
        var title = Title(metadata.Title, fileName);
        var summary = Summary(metadata.Subject, title);
        var authors = Authors(metadata.Author);
        var tags = Tags(metadata.Keywords);
        if (title is null && summary is null && authors.Count == 0 && tags.Count == 0)
        {
            return null;
        }
        return new BookMetadataInput
        {
            Title = title,
            Summary = summary,
            Authors = authors.Count > 0 ? authors.Select(name => new Author(name, "writer")).ToList() : null,
            Tags = tags.Count > 0 ? tags : null,
        };
    }

    /// <summary>The PDF's title when it reads like one: not a placeholder, a file name, a tool name or a scan counter</summary>
    public static string? Title(string? value, string fileName)
    {
        var title = Clean(value);
        if (title is null || title.Length > MaxTitle || Letters(title) < 2 || IsGeneric(title) || IsTool(title) || LooksLikeFileName(title))
        {
            return null;
        }
        var name = Path.GetFileNameWithoutExtension(fileName);
        // the file name is what the book is called anyway
        return string.Equals(title, name, StringComparison.OrdinalIgnoreCase) || string.Equals(title, fileName, StringComparison.OrdinalIgnoreCase) ? null : title;
    }

    /// <summary>The PDF's subject as a summary, unless it only repeats the title or is a placeholder</summary>
    public static string? Summary(string? value, string? title)
    {
        var summary = Clean(value);
        if (summary is null || summary.Length > MaxSummary || Letters(summary) < 3 || IsGeneric(summary) || IsTool(summary) || LooksLikeFileName(summary)
            || string.Equals(summary, title, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return summary;
    }

    /// <summary>
    /// The PDF's authors, split at <c>;</c>, <c>&amp;</c>, <c>/</c> and line breaks (a comma may separate a last from a first name, so
    /// it does not split); account names, e-mail addresses and tool names are dropped
    /// </summary>
    public static List<string> Authors(string? value)
    {
        var authors = new List<string>();
        // "calibre (6.29.0) [https://calibre-ebook.com]": a tool, whatever the separators say
        if (Clean(value) is not { } text || IsTool(text))
        {
            return authors;
        }
        foreach (var part in AuthorSeparator().Split(Url().Replace(text, " ")))
        {
            var name = Clean(part);
            if (name is null || name.Length > MaxAuthor || Letters(name) < 2 || name.Contains('@', StringComparison.Ordinal) || IsAccount(name) || IsTool(name)
                || IsGeneric(name) || authors.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            authors.Add(name);
            if (authors.Count == MaxAuthors)
            {
                break;
            }
        }
        return authors;
    }

    /// <summary>The PDF's keywords as tags, split at commas, semicolons and line breaks</summary>
    public static List<string> Tags(string? value)
    {
        var tags = new List<string>();
        if (Clean(value) is not { } text)
        {
            return tags;
        }
        foreach (var part in text.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var tag = Clean(part);
            if (tag is null || tag.Length > MaxTag || Letters(tag) < 2 || tag.Contains("://", StringComparison.Ordinal) || IsTool(tag) || IsGeneric(tag) || tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            tags.Add(tag);
            if (tags.Count == MaxTags)
            {
                break;
            }
        }
        return tags;
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var text = Whitespace().Replace(value, " ").Trim().Trim('"', '\'', '\u201C', '\u201D', '\u00AB', '\u00BB').Trim();
        return text.Length == 0 ? null : text;
    }

    private static int Letters(string text) => text.Count(char.IsLetter);

    private static bool IsGeneric(string text) => Generic().IsMatch(text);

    private static bool IsTool(string text) => Tool().IsMatch(text);

    private static bool IsAccount(string text) => Account().IsMatch(text);

    private static bool LooksLikeFileName(string text) => FileName().IsMatch(text) || FilePath().IsMatch(text);

    [GeneratedRegex(@"\S*://\S*|\bwww\.\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Url();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\s*(?:;|&|/|\n|\r|\s+(?:and|und|et|en)\s+)\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthorSeparator();

    // placeholders in the languages of the collection (English, German, French, Dutch) and scan counters ("Scan 0012", "IMG_4711", "Document1")
    [GeneratedRegex("""
        ^(?:
            untitled(?:\s+document)? | no\s+title | none | null | n/?a | unknown | title | default | new\s+document |
            ohne\s+titel | unbenannt | unbekannt | titel | kein\s+titel |
            sans\s+titre | inconnu | titre | document\s+sans\s+titre |
            naamloos | zonder\s+titel | onbekend |
            (?:scanned\s+)?(?:document|dokument|doc|scan|scans|image|img|bild|page|seite|file|datei|pdf|fichier|bestand|afbeelding|pict?|dsc[nf]?|photo|foto)
                (?:[\s_.\-]*\d+)?(?:[\s_.\-]*\d+)*
        )$
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Generic();

    // what scanners, office programs and PDF libraries write into the title, author or keywords
    [GeneratedRegex("""
        \b(?:
            adobe | distiller | pdf\s*creator | pdfium | ghostscript | gpl\s+ghostscript | abbyy | finereader | omnipage | readiris |
            indesign | quarkxpress | scansnap | paperport | naps2 | vuescan | pdfsam | ilovepdf | smallpdf | pdf24 |
            calibre\s*\(?\d | microsoft\s+(?:word|office|excel|powerpoint) | libreoffice | openoffice | img2pdf | imagemagick | tcpdf | fpdf | itext |
            reportlab | quartz\s+pdfcontext | mac\s+os\s+x\s+\d | cairo\s+\d | skia/pdf | wkhtmltopdf | nitro\s+pro | foxit | pdf\s*xchange | cutepdf | primopdf |
            epson\s+scan | hp\s+scan | canon\s+(?:mf|ij)\s*scan | xerox | kyocera | ricoh | konica | brother\s+(?:mfc|scan)
        )\b
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Tool();

    // operating system and scanner accounts in /Author
    [GeneratedRegex("""
        ^(?:administrator|admin|administrateur|beheerder|user|benutzer|utilisateur|gebruiker|owner|guest|gast|root|author|auteur|autor|scanner|
            windows[\s-]*(?:user|benutzer|gebruiker)|microsoft\s+office\s+(?:user|benutzer)|preferred\s+customer|valued\s+customer|pc|home|test)$
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Account();

    [GeneratedRegex(@"\.(?:pdf|docx?|odt|rtf|txt|tiff?|jpe?g|png|bmp|gif|indd|qxd|ps|eps|ai|psd|cb[zr7t]|zip|rar|epub)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileName();

    // a path ("C:\Scans\album", "/home/user/scan") or a word processor's "Microsoft Word - name"
    [GeneratedRegex(@"^(?:[a-z]:\\|\\\\|/[^/\s]+/|file:)|\\[^\\\s]+\\| - (?:Microsoft )?Word\b|^Microsoft Word - ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FilePath();
}
