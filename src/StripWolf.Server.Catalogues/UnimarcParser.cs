using System.Xml;
using System.Xml.Linq;

namespace StripWolf.Server.Catalogues;

/// <summary>
/// Reads the answer of the Bibliothèque nationale de France's SRU interface (<c>recordSchema=unimarcxchange</c>: UNIMARC in
/// marcXchange) into a <see cref="BookRecord"/>. The fields used (UNIMARC bibliographic, as the BnF catalogues albums), see
/// docs/isbn-lookup.md:
/// <list type="bullet">
/// <item>200 title: <c>$a</c>, or with a part (<c>$h</c> number, <c>$i</c> name) <c>$i</c> as the title and <c>$a</c> as the series</item>
/// <item>461 <c>$t</c> + <c>$v</c>, 225 <c>$a</c> + <c>$v</c>: series and volume number</item>
/// <item>214 (else 210) <c>$c</c> publisher, <c>$d</c> year (else 100 <c>$a</c>/9-12)</item>
/// <item>101 <c>$a</c> language; 330 <c>$a</c> summary</item>
/// <item>700 / 701 / 702 <c>$a</c> surname and <c>$b</c> forename with the UNIMARC relator code <c>$4</c> as the role</item>
/// <item>the record's ARK (the <c>id</c> attribute or 003) as the link to catalogue.bnf.fr</item>
/// </list>
/// Elements are matched by local name, so the marcXchange namespace version does not matter.
/// </summary>
public static class UnimarcParser
{
    /// <summary>
    /// The record of <paramref name="isbn"/> (ISBN-13 digits) in an SRU answer: the first one that lists this ISBN in field 010, else
    /// the first one; null when the answer has no record. Throws <see cref="XmlException"/> on malformed XML.
    /// </summary>
    public static BookRecord? Parse(Stream xml, string isbn)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, MaxCharactersInDocument = 20_000_000 };
        using var reader = XmlReader.Create(xml, settings);
        var document = XDocument.Load(reader);
        SruDiagnostics.ThrowIfAny(document);
        // the SRU envelope has <record> elements too: a bibliographic record is one with datafields
        var records = document.Descendants().Where(e => e.Name.LocalName == "record" && e.Elements().Any(c => c.Name.LocalName == "datafield")).ToList();
        if (records.Count == 0)
        {
            return null;
        }
        var record = records.FirstOrDefault(r => Fields(r, "010").SelectMany(f => Subfields(f, 'a')).Any(v => Isbn.Normalize(IsbnPart(v)) == isbn))
            ?? records[0];
        return Map(record);
    }

    /// <summary>
    /// Every record of a title search's answer that has an ISBN (docs/isbn-lookup.md, "Fetch details"), with the format and edition
    /// notes that tell an album from an omnibus (205, 215 <c>$a</c>, 200 <c>$b</c>). Throws <see cref="XmlException"/> on malformed XML.
    /// </summary>
    public static List<CatalogueHit> ParseAll(Stream xml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, MaxCharactersInDocument = 20_000_000 };
        using var reader = XmlReader.Create(xml, settings);
        var document = XDocument.Load(reader);
        SruDiagnostics.ThrowIfAny(document);
        var hits = new List<CatalogueHit>();
        foreach (var record in document.Descendants().Where(e => e.Name.LocalName == "record" && e.Elements().Any(c => c.Name.LocalName == "datafield")))
        {
            var isbns = Fields(record, "010").SelectMany(f => Subfields(f, 'a')).Select(v => Isbn.Normalize(IsbnPart(v)))
                .OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            if (isbns.Count == 0)
            {
                continue;
            }
            var notes = string.Join(" ", new[] { ("205", 'a'), ("215", 'a'), ("200", 'b') }.SelectMany(t => Fields(record, t.Item1).SelectMany(f => Subfields(f, t.Item2))));
            hits.Add(new CatalogueHit(isbns, Map(record), notes));
        }
        return hits;
    }

    private static string IsbnPart(string value)
    {
        var end = 0;
        while (end < value.Length && (char.IsAsciiDigit(value[end]) || value[end] is '-' or 'X' or 'x'))
        {
            end++;
        }
        return value[..end];
    }

    private static BookRecord Map(XElement record)
    {
        string? title = null, series = null, number = null;
        if (Fields(record, "200").FirstOrDefault() is { } title200)
        {
            var main = BookRecords.Clean(Subfields(title200, 'a').FirstOrDefault());
            var partNumber = Subfields(title200, 'h').LastOrDefault();
            var partName = BookRecords.Clean(Subfields(title200, 'i').LastOrDefault());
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
            foreach (var (tag, nameCode) in new[] { ("461", 't'), ("225", 'a') })
            {
                foreach (var field in Fields(record, tag))
                {
                    if (BookRecords.Clean(Subfields(field, nameCode).FirstOrDefault()) is not { } name)
                    {
                        continue;
                    }
                    series ??= name;
                    if (string.Equals(series, name, StringComparison.OrdinalIgnoreCase))
                    {
                        number ??= BookRecords.VolumeNumber(Subfields(field, 'v').FirstOrDefault());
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
            title = series + " " + number;
        }

        var imprint = Fields(record, "214").FirstOrDefault(f => (string?)f.Attribute("ind2") == "1") ?? Fields(record, "214").FirstOrDefault()
            ?? Fields(record, "210").FirstOrDefault();
        var publisher = imprint is null ? null : BookRecords.Clean(Subfields(imprint, 'c').FirstOrDefault());
        var date = imprint is null ? null : BookRecords.ParseDate(Subfields(imprint, 'd').FirstOrDefault());
        if (date is null && Fields(record, "100").SelectMany(f => Subfields(f, 'a')).FirstOrDefault() is { Length: >= 13 } general)
        {
            date = BookRecords.ParseDate(general.Substring(9, 4));
        }
        var language = Fields(record, "101").SelectMany(f => Subfields(f, 'a')).Select(BookRecords.Language).FirstOrDefault(l => l is not null);
        var summary = Fields(record, "330").SelectMany(f => Subfields(f, 'a')).Select(s => BookRecords.Clean(s, BookRecords.MaxSummary)).FirstOrDefault(s => s is not null);

        var authors = new List<BookRecordAuthor>();
        foreach (var field in Fields(record, "700").Concat(Fields(record, "701")).Concat(Fields(record, "702")))
        {
            var surname = BookRecords.Clean(Subfields(field, 'a').FirstOrDefault());
            var forename = BookRecords.Clean(Subfields(field, 'b').FirstOrDefault());
            if (surname is null)
            {
                continue;
            }
            var name = forename is null ? surname : forename + " " + surname;
            var roles = Subfields(field, '4').Select(RoleOfCode).Where(r => r is not null).Distinct().ToList();
            if (roles.Count == 0 && (string)field.Attribute("tag")! == "700")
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
            Source = LookupSources.Bnf,
            Title = title,
            Series = series,
            Number = number,
            Publisher = publisher,
            ReleaseDate = date,
            Summary = summary,
            Language = language,
            Authors = authors,
            Url = Link(record),
        };
    }

    /// <summary>A UNIMARC relator code (three digits) as a Komga author role, or null for roles Komga has none for</summary>
    internal static string? RoleOfCode(string code) => code.Trim() switch
    {
        "070" or "690" => "writer", // author, scenarist
        "440" => "penciller", // illustrator (the BnF's "dessinateur")
        "730" => "translator",
        "340" => "editor",
        _ => null,
    };

    /// <summary>https://catalogue.bnf.fr/ark:/12148/cb… from the record's ARK (id attribute "ark:/12148/cb…" or 003 "http://catalogue.bnf.fr/ark:/…")</summary>
    private static string? Link(XElement record)
    {
        var ark = (string?)record.Attribute("id") ?? ControlField(record, "003");
        var start = ark?.IndexOf("ark:/", StringComparison.Ordinal) ?? -1;
        if (start < 0)
        {
            return null;
        }
        var id = ark![start..].Trim();
        return id.Length <= 60 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '/') ? "https://catalogue.bnf.fr/" + id : null;
    }

    private static IEnumerable<XElement> Fields(XElement record, string tag) =>
        record.Elements().Where(f => f.Name.LocalName == "datafield" && (string?)f.Attribute("tag") == tag);

    private static IEnumerable<string> Subfields(XElement field, char code) =>
        field.Elements().Where(s => s.Name.LocalName == "subfield" && ((string?)s.Attribute("code"))?.Length == 1 && ((string)s.Attribute("code")!)[0] == code).Select(s => s.Value);

    private static string? ControlField(XElement record, string tag) =>
        record.Elements().FirstOrDefault(f => f.Name.LocalName == "controlfield" && (string?)f.Attribute("tag") == tag)?.Value.Trim();
}
