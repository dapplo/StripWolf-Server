using System.Xml;
using System.Xml.Linq;

namespace StripWolf.Server.Catalogues;

/// <summary>
/// Reads a MARC 21 (MARCXML, "slim" schema) SRU answer into a <see cref="BookRecord"/>: the Deutsche Nationalbibliothek's
/// (<c>recordSchema=MARC21-xml</c>) and the Library of Congress' (<c>recordSchema=marcxml</c>).
/// The fields used (MARC 21 bibliographic, as the DNB catalogues comic albums), see docs/isbn-lookup.md:
/// <list type="bullet">
/// <item>245 title: <c>$a</c>, or with a part (<c>$n</c> number, <c>$p</c> name) <c>$p</c> as the title and <c>$a</c> as the series</item>
/// <item>490 / 830 / 800 <c>$a</c>/<c>$t</c> + <c>$v</c>, 773 <c>$t</c> + <c>$q</c>: series and volume number</item>
/// <item>264 (else 260) <c>$b</c> publisher, <c>$c</c> year (else 008/07-10)</item>
/// <item>041 <c>$a</c> (else 008/35-37) language; 520 <c>$a</c> summary</item>
/// <item>100 / 700 <c>$a</c> name with the relator code <c>$4</c> or term <c>$e</c> as the role</item>
/// <item>the link: DNB 001 (the record id, d-nb.info), LoC 010 <c>$a</c> (the LCCN, lccn.loc.gov)</item>
/// </list>
/// </summary>
public static class Marc21Parser
{
    private static readonly XNamespace Marc = "http://www.loc.gov/MARC21/slim";

    /// <summary>
    /// The record of <paramref name="isbn"/> (ISBN-13 digits) in an SRU answer: the first one that lists this ISBN in field 020, else
    /// the first one; null when the answer has no record. Throws <see cref="XmlException"/> on malformed XML.
    /// </summary>
    public static BookRecord? Parse(Stream xml, string isbn, string source = LookupSources.Dnb)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, MaxCharactersInDocument = 20_000_000 };
        using var reader = XmlReader.Create(xml, settings);
        var document = XDocument.Load(reader);
        SruDiagnostics.ThrowIfAny(document);
        var records = document.Descendants(Marc + "record").ToList();
        if (records.Count == 0)
        {
            return null;
        }
        var record = records.FirstOrDefault(r => Fields(r, "020").SelectMany(f => Subfields(f, 'a').Concat(Subfields(f, '9'))).Any(v => Isbn.Normalize(IsbnPart(v)) == isbn))
            ?? records[0];
        return Map(record, source);
    }

    /// <summary>
    /// Every record of a title search's answer that has an ISBN (docs/isbn-lookup.md, "Fetch details"), with the format and edition
    /// notes that tell an album from an omnibus or an audio book (250, 300, 337, 338, 655 <c>$a</c>, 245 <c>$h</c>).
    /// Throws <see cref="XmlException"/> on malformed XML.
    /// </summary>
    public static List<CatalogueHit> ParseAll(Stream xml, string source = LookupSources.Dnb)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, MaxCharactersInDocument = 20_000_000 };
        using var reader = XmlReader.Create(xml, settings);
        var document = XDocument.Load(reader);
        SruDiagnostics.ThrowIfAny(document);
        var hits = new List<CatalogueHit>();
        foreach (var record in document.Descendants(Marc + "record"))
        {
            var isbns = Fields(record, "020").SelectMany(f => Subfields(f, 'a').Concat(Subfields(f, '9'))).Select(v => Isbn.Normalize(IsbnPart(v)))
                .OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            if (isbns.Count == 0)
            {
                continue;
            }
            var notes = string.Join(" ", new[] { ("250", 'a'), ("300", 'a'), ("337", 'a'), ("338", 'a'), ("655", 'a'), ("245", 'h') }
                .SelectMany(t => Fields(record, t.Item1).SelectMany(f => Subfields(f, t.Item2))));
            hits.Add(new CatalogueHit(isbns, Map(record, source), notes));
        }
        return hits;
    }

    /// <summary>The ISBN at the start of a 020 value ("978-3-95839-223-0 Festeinband")</summary>
    private static string IsbnPart(string value)
    {
        var end = 0;
        while (end < value.Length && (char.IsAsciiDigit(value[end]) || value[end] is '-' or 'X' or 'x'))
        {
            end++;
        }
        return value[..end];
    }

    private static BookRecord Map(XElement record, string source)
    {
        var title245 = Fields(record, "245").FirstOrDefault();
        string? title = null, series = null, number = null;
        if (title245 is not null)
        {
            var main = BookRecords.TrimPeriod(BookRecords.Clean(Subfields(title245, 'a').FirstOrDefault()));
            var partNumber = Subfields(title245, 'n').LastOrDefault();
            var partName = BookRecords.TrimPeriod(BookRecords.Clean(Subfields(title245, 'p').LastOrDefault()));
            if (partName is not null || partNumber is not null)
            {
                series = main;
                number = BookRecords.VolumeNumber(partNumber);
                title = partName ?? main;
            }
            else
            {
                title = main;
            }
        }
        if (series is null || number is null)
        {
            foreach (var (tag, nameCode, numberCode) in new[] { ("490", 'a', 'v'), ("830", 'a', 'v'), ("800", 't', 'v'), ("773", 't', 'q') })
            {
                foreach (var field in Fields(record, tag))
                {
                    var name = BookRecords.TrimPeriod(BookRecords.Clean(Subfields(field, nameCode).FirstOrDefault()));
                    var volume = Subfields(field, numberCode).FirstOrDefault();
                    if (name is not null && volume is null && tag == "490")
                    {
                        // "Die Legende der Drachenritter ; 3" in $a alone
                        var semicolon = name.LastIndexOf(';');
                        if (semicolon > 0)
                        {
                            volume = name[(semicolon + 1)..];
                            name = BookRecords.TrimPeriod(BookRecords.Clean(name[..semicolon]));
                        }
                    }
                    if (name is null)
                    {
                        continue;
                    }
                    series ??= name;
                    if (string.Equals(series, name, StringComparison.OrdinalIgnoreCase))
                    {
                        number ??= BookRecords.VolumeNumber(volume);
                    }
                }
                if (series is not null && number is not null)
                {
                    break;
                }
            }
        }

        if (title is not null && number is not null && string.Equals(title, series, StringComparison.OrdinalIgnoreCase))
        {
            // a volume without a title of its own: "Series 3"
            title = series + " " + number;
        }

        var imprint = Fields(record, "264").FirstOrDefault(f => (string?)f.Attribute("ind2") == "1") ?? Fields(record, "264").FirstOrDefault()
            ?? Fields(record, "260").FirstOrDefault();
        var publisher = imprint is null ? null : BookRecords.Clean(Subfields(imprint, 'b').FirstOrDefault());
        var fixedData = ControlField(record, "008");
        var date = imprint is null ? null : BookRecords.ParseDate(Subfields(imprint, 'c').FirstOrDefault());
        if (date is null && fixedData is { Length: >= 11 })
        {
            date = BookRecords.ParseDate(fixedData.Substring(7, 4));
        }
        var language = Fields(record, "041").SelectMany(f => Subfields(f, 'a')).Select(BookRecords.Language).FirstOrDefault(l => l is not null);
        if (language is null && fixedData is { Length: >= 38 })
        {
            language = BookRecords.Language(fixedData.Substring(35, 3));
        }
        var summary = Fields(record, "520").SelectMany(f => Subfields(f, 'a')).Select(s => BookRecords.Clean(s, BookRecords.MaxSummary)).FirstOrDefault(s => s is not null);

        var authors = new List<BookRecordAuthor>();
        foreach (var field in Fields(record, "100").Concat(Fields(record, "700")))
        {
            if (BookRecords.DisplayName(Subfields(field, 'a').FirstOrDefault()) is not { } name)
            {
                continue;
            }
            var roles = Subfields(field, '4').Select(RoleOfCode).Concat(Subfields(field, 'e').Select(RoleOfTerm)).Where(r => r is not null).Distinct().ToList();
            if (roles.Count == 0 && (string)field.Attribute("tag")! == "100")
            {
                roles.Add("writer");
            }
            foreach (var role in roles)
            {
                if (authors.Count < BookRecords.MaxAuthors && !authors.Any(a => a.Role == role && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    authors.Add(new BookRecordAuthor(name, role!));
                }
            }
        }

        return new BookRecord
        {
            Source = source,
            Title = title,
            Series = series,
            Number = number,
            Publisher = publisher,
            ReleaseDate = date,
            Summary = summary,
            Language = language,
            Authors = authors,
            Url = Link(record, source),
        };
    }

    /// <summary>The record's page: DNB by its id (001), LoC by its LCCN (010 $a, "  2019012345" or "sn 85012345")</summary>
    private static string? Link(XElement record, string source)
    {
        if (source == LookupSources.Loc)
        {
            var lccn = Fields(record, "010").SelectMany(f => Subfields(f, 'a')).FirstOrDefault()?.Replace(" ", "", StringComparison.Ordinal);
            return lccn is { Length: > 0 and <= 20 } && lccn.All(char.IsAsciiLetterOrDigit) ? "https://lccn.loc.gov/" + lccn : null;
        }
        var id = ControlField(record, "001");
        return source == LookupSources.Dnb && id is { Length: > 0 and <= 40 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? "https://d-nb.info/" + id : null;
    }

    /// <summary>A MARC relator code as a Komga author role, or null for roles Komga has none for</summary>
    internal static string? RoleOfCode(string code) => code.Trim().ToLowerInvariant() switch
    {
        "aut" or "sce" or "scr" or "wst" or "cre" => "writer",
        "art" or "ill" or "drm" or "pnc" => "penciller",
        "ink" => "inker",
        "clr" or "col" => "colorist",
        "ltr" or "let" => "letterer",
        "cov" or "cvr" => "cover",
        "edt" or "edc" or "pbd" => "editor",
        "trl" => "translator",
        _ => null,
    };

    /// <summary>A relator term (the DNB writes German terms) as a Komga author role, or null</summary>
    internal static string? RoleOfTerm(string term)
    {
        var t = term.Trim().TrimEnd('.', ',').ToLowerInvariant();
        if (t.Length == 0)
        {
            return null;
        }
        if (t.StartsWith("verfasser", StringComparison.Ordinal) || t.StartsWith("autor", StringComparison.Ordinal) || t.StartsWith("szenar", StringComparison.Ordinal)
            || t.StartsWith("texter", StringComparison.Ordinal) || t is "author" or "writer" or "scenarist")
        {
            return "writer";
        }
        if (t.StartsWith("zeichner", StringComparison.Ordinal) || t.StartsWith("illustrat", StringComparison.Ordinal) || t.StartsWith("künstler", StringComparison.Ordinal)
            || t is "artist" or "penciller")
        {
            return "penciller";
        }
        if (t.StartsWith("tusch", StringComparison.Ordinal) || t is "inker")
        {
            return "inker";
        }
        if (t.StartsWith("kolorist", StringComparison.Ordinal) || t.StartsWith("kolorier", StringComparison.Ordinal) || t is "colorist" or "colourist")
        {
            return "colorist";
        }
        if (t.StartsWith("letter", StringComparison.Ordinal) || t.StartsWith("schriftsetz", StringComparison.Ordinal) || t.StartsWith("handletter", StringComparison.Ordinal))
        {
            return "letterer";
        }
        if (t.StartsWith("übersetz", StringComparison.Ordinal) || t is "translator")
        {
            return "translator";
        }
        if (t.StartsWith("herausgeber", StringComparison.Ordinal) || t.StartsWith("redakt", StringComparison.Ordinal) || t is "editor")
        {
            return "editor";
        }
        return null;
    }

    private static IEnumerable<XElement> Fields(XElement record, string tag) =>
        record.Elements(Marc + "datafield").Where(f => (string?)f.Attribute("tag") == tag);

    private static IEnumerable<string> Subfields(XElement field, char code) =>
        field.Elements(Marc + "subfield").Where(s => ((string?)s.Attribute("code"))?.Length == 1 && ((string)s.Attribute("code")!)[0] == code).Select(s => s.Value);

    private static string? ControlField(XElement record, string tag) =>
        record.Elements(Marc + "controlfield").FirstOrDefault(f => (string?)f.Attribute("tag") == tag)?.Value.Trim();
}
