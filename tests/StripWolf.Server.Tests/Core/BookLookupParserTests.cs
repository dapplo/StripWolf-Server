using System.Text;
using System.Text.Json;
using StripWolf.Formats.Catalogues;
using StripWolf.Catalogues;

namespace StripWolf.Server.Tests.Core;

/// <summary>The catalogue parsers of the ISBN lookup (docs/isbn-lookup.md) on answers shaped like the real ones</summary>
public class BookLookupParserTests
{
    public const string Isbn = "9783958391017";

    /// <summary>A DNB SRU answer for a volume catalogued with a part (245 $n/$p), German relator terms, non-sorting markers</summary>
    public static string DnbAnswer(string isbn = Isbn, string id = "1234567890") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <searchRetrieveResponse xmlns="http://www.loc.gov/zing/srw/">
          <version>1.1</version>
          <numberOfRecords>1</numberOfRecords>
          <records>
            <record>
              <recordSchema>MARC21-xml</recordSchema>
              <recordPacking>xml</recordPacking>
              <recordData>
                <record xmlns="http://www.loc.gov/MARC21/slim" type="Bibliographic">
                  <leader>00000nam a2200000 c 4500</leader>
                  <controlfield tag="001">{id}</controlfield>
                  <controlfield tag="008">190315s2019    gw ||||| |||| 00||||ger  </controlfield>
                  <datafield tag="020" ind1=" " ind2=" ">
                    <subfield code="a">{isbn[..3]}-{isbn[3]}-{isbn[4..9]}-{isbn[9..12]}-{isbn[12]}</subfield>
                    <subfield code="c">Festeinband : EUR 15.80 (DE)</subfield>
                    <subfield code="9">{isbn[..3]}-{isbn[3]}-{isbn[4..9]}-{isbn[9..12]}-{isbn[12]}</subfield>
                  </datafield>
                  <datafield tag="041" ind1=" " ind2=" "><subfield code="a">ger</subfield><subfield code="h">fre</subfield></datafield>
                  <datafield tag="100" ind1="1" ind2=" ">
                    <subfield code="a">Istin, Jean-Luc</subfield><subfield code="e">Verfasser</subfield><subfield code="4">aut</subfield>
                  </datafield>
                  <datafield tag="245" ind1="1" ind2="0">
                    <subfield code="a">&#152;Die&#156; Legende der Drachenritter</subfield>
                    <subfield code="n">Band 1</subfield>
                    <subfield code="p">Jaina</subfield>
                    <subfield code="c">Szenario: Jean-Luc Istin ; Zeichnungen: Ange</subfield>
                  </datafield>
                  <datafield tag="264" ind1=" " ind2="1">
                    <subfield code="a">Bielefeld</subfield><subfield code="b">Splitter</subfield><subfield code="c">[2019]</subfield>
                  </datafield>
                  <datafield tag="520" ind1=" " ind2=" "><subfield code="a">Die Drachenritterinnen ziehen aus.</subfield></datafield>
                  <datafield tag="700" ind1="1" ind2=" ">
                    <subfield code="a">Ange</subfield><subfield code="e">Illustrator</subfield><subfield code="4">ill</subfield>
                  </datafield>
                  <datafield tag="700" ind1="1" ind2=" ">
                    <subfield code="a">Müller, Tanja</subfield><subfield code="e">Übersetzer</subfield>
                  </datafield>
                  <datafield tag="700" ind1="1" ind2=" ">
                    <subfield code="a">Unbekannt, Jemand</subfield><subfield code="4">oth</subfield>
                  </datafield>
                </record>
              </recordData>
              <recordPosition>1</recordPosition>
            </record>
          </records>
        </searchRetrieveResponse>
        """;

    private static Stream Utf8(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text.TrimStart()));

    [Fact]
    public void Dnb_record_with_a_part_gives_series_number_and_title()
    {
        var record = Marc21Parser.Parse(Utf8(DnbAnswer()), Isbn)!;
        Assert.Equal(LookupSources.Dnb, record.Source);
        Assert.Equal("Jaina", record.Title);
        Assert.Equal("Die Legende der Drachenritter", record.Series);
        Assert.Equal("1", record.Number);
        Assert.Equal("Splitter", record.Publisher);
        Assert.Equal(new DateOnly(2019, 1, 1), record.ReleaseDate);
        Assert.Equal("de", record.Language);
        Assert.Equal("Die Drachenritterinnen ziehen aus.", record.Summary);
        Assert.Equal(
            [new BookRecordAuthor("Jean-Luc Istin", "writer"), new BookRecordAuthor("Ange", "penciller"), new BookRecordAuthor("Tanja Müller", "translator")],
            record.Authors);
        Assert.Equal("https://d-nb.info/1234567890", record.Url);
    }

    [Fact]
    public void Dnb_series_statement_gives_series_and_number()
    {
        const string xml = """
            <searchRetrieveResponse xmlns="http://www.loc.gov/zing/srw/"><numberOfRecords>2</numberOfRecords><records>
              <record><recordData><record xmlns="http://www.loc.gov/MARC21/slim">
                <controlfield tag="001">111</controlfield>
                <datafield tag="020"><subfield code="a">9783958391024</subfield></datafield>
                <datafield tag="245" ind1="1" ind2="0"><subfield code="a">Another book /</subfield></datafield>
              </record></recordData></record>
              <record><recordData><record xmlns="http://www.loc.gov/MARC21/slim">
                <controlfield tag="001">222</controlfield>
                <controlfield tag="008">200101s2020    gw ||||| |||| 00||||ger  </controlfield>
                <datafield tag="020"><subfield code="a">978-3-95839-101-7 Gb.</subfield></datafield>
                <datafield tag="245" ind1="1" ind2="0"><subfield code="a">Das Ende der Welt :</subfield><subfield code="b">ein Abenteuer</subfield></datafield>
                <datafield tag="260"><subfield code="b">Carlsen,</subfield></datafield>
                <datafield tag="490" ind1="0"><subfield code="a">Spirou und Fantasio ; Bd. 12</subfield></datafield>
              </record></recordData></record>
            </records></searchRetrieveResponse>
            """;
        var record = Marc21Parser.Parse(Utf8(xml), Isbn)!;
        Assert.Equal("Das Ende der Welt", record.Title);
        Assert.Equal("Spirou und Fantasio", record.Series);
        Assert.Equal("12", record.Number);
        Assert.Equal("Carlsen", record.Publisher);
        Assert.Equal(new DateOnly(2020, 1, 1), record.ReleaseDate);
        Assert.Equal("de", record.Language);
        Assert.Equal("https://d-nb.info/222", record.Url);
    }

    [Fact]
    public void Dnb_volume_without_own_title_is_named_after_series_and_number()
    {
        const string xml = """
            <searchRetrieveResponse xmlns="http://www.loc.gov/zing/srw/"><records><record><recordData>
              <record xmlns="http://www.loc.gov/MARC21/slim">
                <datafield tag="245"><subfield code="a">Thorgal</subfield><subfield code="n">3</subfield></datafield>
              </record>
            </recordData></record></records></searchRetrieveResponse>
            """;
        var record = Marc21Parser.Parse(Utf8(xml), Isbn)!;
        Assert.Equal("Thorgal 3", record.Title);
        Assert.Equal("Thorgal", record.Series);
        Assert.Equal("3", record.Number);
        Assert.Null(record.Url);
    }

    [Fact]
    public void Dnb_answer_without_records_or_with_a_dtd()
    {
        Assert.Null(Marc21Parser.Parse(Utf8("""<searchRetrieveResponse xmlns="http://www.loc.gov/zing/srw/"><numberOfRecords>0</numberOfRecords></searchRetrieveResponse>"""), Isbn));
        Assert.Throws<System.Xml.XmlException>(() => Marc21Parser.Parse(
            Utf8("""<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e "boom">]><x>&e;</x>"""), Isbn));
    }

    public static string OpenLibraryAnswer(string isbn = Isbn) => $$$"""
        {"ISBN:{{{isbn}}}": {
          "url": "https://openlibrary.org/books/OL1M/die-legende",
          "title": "Die Legende der Drachenritter",
          "authors": [{"url": "https://openlibrary.org/authors/OL1A", "name": "Jean-Luc Istin"}],
          "publishers": [{"name": "Splitter Verlag"}],
          "publish_date": "March 2019",
          "notes": {"type": "/type/text", "value": "Band 1 der Reihe."}
        }}
        """;

    [Fact]
    public void Open_library_record()
    {
        var record = OpenLibraryParser.Parse(Utf8(OpenLibraryAnswer()), Isbn)!;
        Assert.Equal(LookupSources.OpenLibrary, record.Source);
        Assert.Equal("Die Legende der Drachenritter", record.Title);
        Assert.Equal("Splitter Verlag", record.Publisher);
        Assert.Equal(new DateOnly(2019, 3, 1), record.ReleaseDate);
        Assert.Equal("Band 1 der Reihe.", record.Summary);
        Assert.Equal([new BookRecordAuthor("Jean-Luc Istin", "writer")], record.Authors);
        Assert.Equal("https://openlibrary.org/books/OL1M/die-legende", record.Url);
        Assert.Null(OpenLibraryParser.Parse(Utf8("{}"), Isbn));
        // an edition Open Library knows only by its ISBN-10 (asked for both)
        Assert.Equal("Die Legende der Drachenritter",
            OpenLibraryParser.Parse(Utf8(OpenLibraryAnswer().Replace("ISBN:" + Isbn, "ISBN:" + KbSparqlParser.Isbn10(Isbn))), Isbn)!.Title);
        Assert.ThrowsAny<JsonException>(() => OpenLibraryParser.Parse(Utf8("{"), Isbn));
    }

    [Theory]
    [InlineData("http://openlibrary.org/books/OL45715060M/Kaarib_Tome_3", "https://openlibrary.org/books/OL45715060M/Kaarib_Tome_3")]
    [InlineData("https://openlibrary.org.example.com/books/OL1M", null)]
    [InlineData("javascript:alert(1)", null)]
    public void Open_library_links_are_https_and_only_to_open_library(string url, string? expected) =>
        Assert.Equal(expected, OpenLibraryParser.Parse(Utf8(OpenLibraryAnswer().Replace("https://openlibrary.org/books/OL1M/die-legende", url)), Isbn)!.Url);

    [Fact]
    public void Open_library_publisher_not_known_is_none() =>
        Assert.Null(OpenLibraryParser.Parse(Utf8(OpenLibraryAnswer().Replace("Splitter Verlag", "n/a")), Isbn)!.Publisher);

    public static string GoogleBooksAnswer(string isbn = Isbn) => $$$"""
        {"kind": "books#volumes", "totalItems": 2, "items": [
          {"volumeInfo": {"title": "Something else", "industryIdentifiers": [{"type": "ISBN_13", "identifier": "9783958391048"}]}},
          {"volumeInfo": {
            "title": "Die Legende der Drachenritter 1",
            "authors": ["Jean-Luc Istin", "Ange"],
            "publisher": "Splitter",
            "publishedDate": "2019-03-27",
            "description": "<p>Die Drachen&amp;ritter<br>reiten.</p>",
            "industryIdentifiers": [{"type": "ISBN_10", "identifier": "3958391019"}, {"type": "ISBN_13", "identifier": "{{{isbn}}}"}],
            "language": "de",
            "canonicalVolumeLink": "https://books.google.com/books/about/X.html?id=abc"
          }}
        ]}
        """;

    [Fact]
    public void Google_books_record_is_the_item_with_the_isbn()
    {
        var record = GoogleBooksParser.Parse(Utf8(GoogleBooksAnswer()), Isbn)!;
        Assert.Equal(LookupSources.GoogleBooks, record.Source);
        Assert.Equal("Die Legende der Drachenritter 1", record.Title);
        Assert.Equal(new DateOnly(2019, 3, 27), record.ReleaseDate);
        Assert.Equal("Die Drachen&ritter reiten.", record.Summary);
        Assert.Equal("de", record.Language);
        Assert.Equal(2, record.Authors.Count);
        Assert.Equal("https://books.google.com/books/about/X.html?id=abc", record.Url);
        Assert.Null(GoogleBooksParser.Parse(Utf8("""{"totalItems": 0}"""), Isbn));
        Assert.Null(GoogleBooksParser.Parse(Utf8(GoogleBooksAnswer("9783958391031")), Isbn));
    }

    [Fact]
    public void Merge_takes_each_value_from_the_first_catalogue_that_has_it()
    {
        var dnb = Marc21Parser.Parse(Utf8(DnbAnswer()), Isbn)! with { Summary = null };
        var google = GoogleBooksParser.Parse(Utf8(GoogleBooksAnswer()), Isbn)!;
        var merged = BookRecordMerge.Merge([dnb, google])!;
        Assert.Equal("Jaina", merged.Title);
        Assert.Equal("Die Legende der Drachenritter", merged.Series);
        Assert.Equal("Splitter", merged.Publisher);
        Assert.Equal("Die Drachen&ritter reiten.", merged.Summary);
        Assert.Equal(3, merged.Authors.Count);
        Assert.Equal(LookupSources.Dnb, merged.Source);
        Assert.Null(BookRecordMerge.Merge([]));
    }

    [Theory]
    [InlineData("Band 3", "3")]
    [InlineData("Bd. 012", "12")]
    [InlineData("Vol. 2,5", "2.5")]
    [InlineData("0", "0")]
    [InlineData("ohne", null)]
    public void Volume_numbers(string value, string? expected) => Assert.Equal(expected, BookRecords.VolumeNumber(value));

    [Theory]
    [InlineData("2019", "2019-01-01")]
    [InlineData("c2018", "2018-01-01")]
    [InlineData("2019-03", "2019-03-01")]
    [InlineData("May 4, 2020", "2020-05-04")]
    [InlineData("ohne Jahr", null)]
    [InlineData("12345", null)]
    public void Dates(string value, string? expected) =>
        Assert.Equal(expected is null ? null : DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), BookRecords.ParseDate(value));

    [Fact]
    public void Cached_records_round_trip()
    {
        var record = Marc21Parser.Parse(Utf8(DnbAnswer()), Isbn)!;
        var json = JsonSerializer.Serialize(record, BookRecordJsonContext.Default.BookRecord);
        var back = JsonSerializer.Deserialize(json, BookRecordJsonContext.Default.BookRecord)!;
        Assert.Equal(record.Authors, back.Authors);
        Assert.Equal(record with { Authors = [] }, back with { Authors = [] });
    }
}
