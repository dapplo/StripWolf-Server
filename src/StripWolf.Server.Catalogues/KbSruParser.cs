using System.Xml;
using System.Xml.Linq;

namespace StripWolf.Server.Catalogues;

/// <summary>
/// Searches and reads the KB's SRU interface (<c>https://jsru.kb.nl/sru/sru</c>, collection GGC, <c>recordSchema=dcx</c>: Dublin Core
/// with the KB's extensions), for "Fetch details" (docs/isbn-lookup.md). It knows the album numbers the KB's linked data lacks
/// (<c>dcterms:isPartOf</c> "Suske en Wiske ; 145") and marks comics (<c>dc:subject</c> "Stripverhaal"), but misses many newer albums,
/// so it is asked beside the linked data (<see cref="KbSparqlParser.SearchQuery"/>):
/// <list type="bullet">
/// <item><c>dc:identifier</c> of type <c>dcterms:ISBN</c>: the ISBNs; <c>dc:title</c> the title</item>
/// <item><c>dcterms:isPartOf</c> (not the collection identifier) "series ; number": series and album number</item>
/// <item><c>dc:publisher</c> "place : publisher", <c>dc:date</c> the year, <c>dc:language</c> of type ISO639-2 the language</item>
/// <item><c>dc:creator</c> authors (with a <c>dcx:role</c> relator code when given, else writers)</item>
/// <item><c>dcterms:extent</c>, <c>dc:type</c>, <c>dcx:annotation</c>: the notes that tell an album from an omnibus</item>
/// </list>
/// </summary>
public static class KbSruParser
{
    public const string Endpoint = "https://jsru.kb.nl/sru/sru";

    /// <summary>Most records a search returns</summary>
    public const int SearchLimit = 50;

    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Terms = "http://purl.org/dc/terms/";
    private static readonly XNamespace Dcx = "http://krait.kb.nl/coop/tel/handbook/telterms.html";
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    /// <summary>The search URL for the title words (<see cref="SearchText.Words"/>: letters and digits only, so safe inside the CQL string)</summary>
    public static string SearchUrl(IReadOnlyList<string> words)
    {
        var cql = $"dc.title all \"{string.Join(' ', words.Where(w => w.All(char.IsLetterOrDigit)))}\"";
        return Endpoint + "?version=1.2&operation=searchRetrieve&x-collection=GGC&recordSchema=dcx&maximumRecords="
            + SearchLimit.ToString(System.Globalization.CultureInfo.InvariantCulture) + "&query=" + Uri.EscapeDataString(cql);
    }

    /// <summary>Every record with an ISBN. Throws <see cref="XmlException"/> on malformed XML.</summary>
    public static List<CatalogueHit> ParseAll(Stream xml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, MaxCharactersInDocument = 20_000_000 };
        using var reader = XmlReader.Create(xml, settings);
        var document = XDocument.Load(reader);
        SruDiagnostics.ThrowIfAny(document);
        var hits = new List<CatalogueHit>();
        foreach (var record in document.Descendants().Where(e => e.Name.LocalName == "dc" && e.Elements(Dc + "title").Any()))
        {
            var isbns = record.Elements(Dc + "identifier").Where(e => Type(e).Contains("ISBN", StringComparison.Ordinal))
                .Select(e => Isbn.Normalize(IsbnPart(e.Value))).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            if (isbns.Count == 0)
            {
                continue;
            }
            string? series = null, number = null;
            foreach (var part in record.Elements(Terms + "isPartOf").Where(e => !Type(e).Contains("collectionIdentifier", StringComparison.Ordinal)))
            {
                var semicolon = part.Value.LastIndexOf(';');
                var name = BookRecords.TrimPeriod(BookRecords.Clean(semicolon > 0 ? part.Value[..semicolon] : part.Value));
                if (name is null)
                {
                    continue;
                }
                series ??= name;
                if (semicolon > 0 && series == name)
                {
                    number ??= BookRecords.VolumeNumber(part.Value[(semicolon + 1)..]);
                }
            }
            var title = BookRecords.TrimPeriod(BookRecords.Clean(record.Elements(Dc + "title").Select(e => e.Value).FirstOrDefault()));
            var authors = new List<BookRecordAuthor>();
            foreach (var creator in record.Elements(Dc + "creator"))
            {
                if (BookRecords.DisplayName(creator.Value) is not { } name || authors.Count >= BookRecords.MaxAuthors)
                {
                    continue;
                }
                var role = (string?)creator.Attribute(Dcx + "role") is { } code ? Marc21Parser.RoleOfCode(code) : "writer";
                if (role is not null && !authors.Any(a => a.Role == role && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    authors.Add(new BookRecordAuthor(name, role));
                }
            }
            var (publisher, _) = KbSparqlParser.Imprint(record.Elements(Dc + "publisher").Select(e => e.Value).FirstOrDefault());
            var notes = string.Join(" ", record.Elements(Terms + "extent").Concat(record.Elements(Dc + "type")).Concat(record.Elements(Dcx + "annotation"))
                .Select(e => e.Value));
            hits.Add(new CatalogueHit(isbns, new BookRecord
            {
                Source = LookupSources.Kb,
                Title = title,
                Series = series,
                Number = number,
                Publisher = publisher,
                ReleaseDate = BookRecords.ParseDate(record.Elements(Dc + "date").Select(e => e.Value).FirstOrDefault()),
                Language = BookRecords.Language(record.Elements(Dc + "language").FirstOrDefault(e => Type(e).Contains("ISO639", StringComparison.Ordinal))?.Value),
                Authors = authors,
            }, notes));
        }
        return hits;
    }

    private static string Type(XElement element) => (string?)element.Attribute(Xsi + "type") ?? "";

    private static string IsbnPart(string value)
    {
        var text = value.Trim();
        var end = 0;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] is '-' or 'X' or 'x'))
        {
            end++;
        }
        return text[..end];
    }
}
