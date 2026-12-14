using System.Text;
using StripWolf.Server.Domain.Lookup;
using StripWolf.Server.Catalogues;

namespace StripWolf.Server.Tests.Core;

/// <summary>
/// The parsers of the Bibliothèque nationale de France (UNIMARC) and the Library of Congress (MARCXML) and the catalogue lists per
/// ISBN group (docs/isbn-lookup.md). The answers are shaped after the catalogues' documented SRU formats (the test container cannot
/// reach the catalogues).
/// </summary>
public class NationalLibraryParserTests
{
    public const string FrenchIsbn = "9782302075467";
    public const string EnglishIsbn = "9781607066019";
    public const string DutchIsbn = "9789002268502";

    /// <summary>
    /// A KB SPARQL answer (application/sparql-results+json) shaped like the real one: one row per author, the record matched by its
    /// ISBN-10, imprint as "place : publisher. year"
    /// </summary>
    public static string KbAnswer() => """
        { "head": { "vars": ["book", "isbn", "title", "author", "year", "issued", "language", "publication", "description", "series", "position"] },
          "results": { "bindings": [
            { "book": { "type": "uri", "value": "http://data.bibliotheken.nl/id/nbt/p123456789" },
              "isbn": { "type": "literal", "value": "9002268505" },
              "title": { "type": "literal", "value": "De gezanten van Ghana" },
              "author": { "type": "literal", "value": "Vandersteen, Willy (1913-1990)" },
              "year": { "type": "literal", "value": "2019" },
              "language": { "type": "literal", "value": "nl" },
              "publication": { "type": "literal", "value": "Antwerpen : Standaard Uitgeverij. 2019" },
              "description": { "type": "literal", "value": "Suske en Wiske reizen naar Ghana." },
              "series": { "type": "literal", "value": "Suske en Wiske" },
              "position": { "type": "literal", "value": "350" } },
            { "book": { "type": "uri", "value": "http://data.bibliotheken.nl/id/nbt/p123456789" },
              "isbn": { "type": "literal", "value": "9002268505" },
              "title": { "type": "literal", "value": "De gezanten van Ghana" },
              "author": { "type": "literal", "value": "Geerts, Paul" },
              "publication": { "type": "literal", "value": "Antwerpen : Standaard Uitgeverij. 2019" } }
          ] } }
        """;

    /// <summary>The KB's real answer (2026-12-14) to <see cref="KbSparqlParser.Query"/> for Wunderwaffen 2 (9789088105449): the scenario writer
    /// and the translator are contributors, the artist and the colourist authors; the roles are only in the statement of responsibility</summary>
    public static string KbWunderwaffenAnswer() => """
        { "head": { "vars": ["book","isbn","title","label","author","contributor","year","issued","language","publication","description","series","position"] }, "results": {"bindings": [
        {"book":{"type":"uri","value":"http://data.bibliotheken.nl/id/nbt/p39213716X"},"isbn":{"type":"literal","value":"9789088105449"},"title":{"type":"literal","value":"Bij de poorten van de hel"},"label":{"type":"literal","value":"Bij de poorten van de hel / scenario Richard D. Nolane ; tekeningen Maza ; inkleuring Digikore Studios ; vertaling [uit het Frans]: Kris De Saeger"},"author":{"type":"literal","value":"Digikore Studios"},"issued":{"type":"literal","value":"2014"},"language":{"type":"literal","value":"nl"},"publication":{"type":"literal","value":"Genk : Uitgeverij Daedalus. 2014"},"series":{"type":"literal","value":"Wunderwaffen"}},
        {"book":{"type":"uri","value":"http://data.bibliotheken.nl/id/nbt/p39213716X"},"isbn":{"type":"literal","value":"9789088105449"},"title":{"type":"literal","value":"Bij de poorten van de hel"},"label":{"type":"literal","value":"Bij de poorten van de hel / scenario Richard D. Nolane ; tekeningen Maza ; inkleuring Digikore Studios ; vertaling [uit het Frans]: Kris De Saeger"},"author":{"type":"literal","value":"Maza"},"issued":{"type":"literal","value":"2014"},"language":{"type":"literal","value":"nl"},"publication":{"type":"literal","value":"Genk : Uitgeverij Daedalus. 2014"},"series":{"type":"literal","value":"Wunderwaffen"}},
        {"book":{"type":"uri","value":"http://data.bibliotheken.nl/id/nbt/p39213716X"},"isbn":{"type":"literal","value":"9789088105449"},"title":{"type":"literal","value":"Bij de poorten van de hel"},"label":{"type":"literal","value":"Bij de poorten van de hel / scenario Richard D. Nolane ; tekeningen Maza ; inkleuring Digikore Studios ; vertaling [uit het Frans]: Kris De Saeger"},"contributor":{"type":"literal","value":"Nolane, R.D. (1955-)"},"issued":{"type":"literal","value":"2014"},"language":{"type":"literal","value":"nl"},"publication":{"type":"literal","value":"Genk : Uitgeverij Daedalus. 2014"},"series":{"type":"literal","value":"Wunderwaffen"}},
        {"book":{"type":"uri","value":"http://data.bibliotheken.nl/id/nbt/p39213716X"},"isbn":{"type":"literal","value":"9789088105449"},"title":{"type":"literal","value":"Bij de poorten van de hel"},"label":{"type":"literal","value":"Bij de poorten van de hel / scenario Richard D. Nolane ; tekeningen Maza ; inkleuring Digikore Studios ; vertaling [uit het Frans]: Kris De Saeger"},"contributor":{"type":"literal","value":"De Saeger, Kris"},"issued":{"type":"literal","value":"2014"},"language":{"type":"literal","value":"nl"},"publication":{"type":"literal","value":"Genk : Uitgeverij Daedalus. 2014"},"series":{"type":"literal","value":"Wunderwaffen"}}
        ]}}
        """;

    /// <summary>A BnF SRU answer (UNIMARC in marcXchange) for an album catalogued with its series in 461 and 225</summary>
    public static string BnfAnswer(string isbn = FrenchIsbn) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <srw:searchRetrieveResponse xmlns:srw="http://www.loc.gov/zing/srw/">
          <srw:version>1.2</srw:version>
          <srw:numberOfRecords>1</srw:numberOfRecords>
          <srw:records>
            <srw:record>
              <srw:recordSchema>unimarcxchange</srw:recordSchema>
              <srw:recordPacking>xml</srw:recordPacking>
              <srw:recordData>
                <mxc:record format="Unimarc" type="Bibliographic" id="ark:/12148/cb45678901x" xmlns:mxc="info:lc/xmlns/marcxchange-v2">
                  <mxc:leader>     cam0 22        450 </mxc:leader>
                  <mxc:controlfield tag="001">FRBNF456789010000002</mxc:controlfield>
                  <mxc:controlfield tag="003">http://catalogue.bnf.fr/ark:/12148/cb45678901x</mxc:controlfield>
                  <mxc:datafield tag="010" ind1=" " ind2=" ">
                    <mxc:subfield code="a">{isbn[..3]}-{isbn[3]}-{isbn[4..7]}-{isbn[7..12]}-{isbn[12]}</mxc:subfield>
                    <mxc:subfield code="b">rel.</mxc:subfield><mxc:subfield code="d">14,95 EUR</mxc:subfield>
                  </mxc:datafield>
                  <mxc:datafield tag="100" ind1=" " ind2=" "><mxc:subfield code="a">20190412d2019    m  y0frey50      ba</mxc:subfield></mxc:datafield>
                  <mxc:datafield tag="101" ind1="0" ind2=" "><mxc:subfield code="a">fre</mxc:subfield></mxc:datafield>
                  <mxc:datafield tag="200" ind1="1" ind2=" ">
                    <mxc:subfield code="a">Jaïna</mxc:subfield>
                    <mxc:subfield code="f">scénario Jean-Luc Istin</mxc:subfield><mxc:subfield code="g">dessin Ange</mxc:subfield>
                  </mxc:datafield>
                  <mxc:datafield tag="214" ind1=" " ind2="0">
                    <mxc:subfield code="a">Toulon</mxc:subfield><mxc:subfield code="c">Soleil</mxc:subfield><mxc:subfield code="d">DL 2019</mxc:subfield>
                  </mxc:datafield>
                  <mxc:datafield tag="225" ind1="0" ind2=" "><mxc:subfield code="a">La légende des dragonniers</mxc:subfield><mxc:subfield code="v">1</mxc:subfield></mxc:datafield>
                  <mxc:datafield tag="330" ind1=" " ind2=" "><mxc:subfield code="a">Les dragonnières partent en chasse.</mxc:subfield></mxc:datafield>
                  <mxc:datafield tag="461" ind1=" " ind2="0">
                    <mxc:subfield code="t">La légende des dragonniers</mxc:subfield><mxc:subfield code="v">T. 01</mxc:subfield>
                  </mxc:datafield>
                  <mxc:datafield tag="700" ind1=" " ind2="|">
                    <mxc:subfield code="3">12345678</mxc:subfield><mxc:subfield code="a">Istin</mxc:subfield><mxc:subfield code="b">Jean-Luc</mxc:subfield>
                    <mxc:subfield code="f">1970-....</mxc:subfield><mxc:subfield code="4">690</mxc:subfield>
                  </mxc:datafield>
                  <mxc:datafield tag="701" ind1=" " ind2="|">
                    <mxc:subfield code="a">Ange</mxc:subfield><mxc:subfield code="4">440</mxc:subfield>
                  </mxc:datafield>
                  <mxc:datafield tag="702" ind1=" " ind2="|">
                    <mxc:subfield code="a">Dupont</mxc:subfield><mxc:subfield code="b">Marie</mxc:subfield><mxc:subfield code="4">080</mxc:subfield>
                  </mxc:datafield>
                </mxc:record>
              </srw:recordData>
              <srw:recordPosition>1</srw:recordPosition>
            </srw:record>
          </srw:records>
        </srw:searchRetrieveResponse>
        """;

    /// <summary>A Library of Congress SRU answer (MARCXML) for a collected edition: series in 490/830, English relator terms</summary>
    public static string LocAnswer(string isbn = EnglishIsbn) => $"""
        <?xml version="1.0"?>
        <zs:searchRetrieveResponse xmlns:zs="http://www.loc.gov/zing/srw/">
          <zs:version>1.1</zs:version>
          <zs:numberOfRecords>1</zs:numberOfRecords>
          <zs:records>
            <zs:record>
              <zs:recordSchema>marcxml</zs:recordSchema>
              <zs:recordPacking>xml</zs:recordPacking>
              <zs:recordData>
                <record xmlns="http://www.loc.gov/MARC21/slim">
                  <leader>01234cam a2200373 i 4500</leader>
                  <controlfield tag="001">21234567</controlfield>
                  <controlfield tag="005">20131105123456.0</controlfield>
                  <controlfield tag="008">130107s2013    cau    g      000 1 eng  </controlfield>
                  <datafield tag="010" ind1=" " ind2=" "><subfield code="a">  2012277012</subfield></datafield>
                  <datafield tag="020" ind1=" " ind2=" "><subfield code="a">{isbn}</subfield><subfield code="q">paperback</subfield></datafield>
                  <datafield tag="100" ind1="1" ind2=" "><subfield code="a">Vaughan, Brian K.,</subfield><subfield code="e">author.</subfield></datafield>
                  <datafield tag="245" ind1="1" ind2="0"><subfield code="a">Saga.</subfield><subfield code="n">Volume one /</subfield><subfield code="c">Brian K. Vaughan, writer ; Fiona Staples, artist.</subfield></datafield>
                  <datafield tag="264" ind1=" " ind2="1">
                    <subfield code="a">Berkeley, CA :</subfield><subfield code="b">Image Comics,</subfield><subfield code="c">2012.</subfield>
                  </datafield>
                  <datafield tag="490" ind1="1" ind2=" "><subfield code="a">Saga ;</subfield><subfield code="v">v. 1</subfield></datafield>
                  <datafield tag="520" ind1=" " ind2=" "><subfield code="a">Two soldiers from opposite sides of a galactic war fall in love.</subfield></datafield>
                  <datafield tag="700" ind1="1" ind2=" "><subfield code="a">Staples, Fiona,</subfield><subfield code="e">artist.</subfield></datafield>
                  <datafield tag="700" ind1="1" ind2=" "><subfield code="a">Fletcher, Fonografiks,</subfield><subfield code="e">letterer.</subfield></datafield>
                  <datafield tag="830" ind1=" " ind2="0"><subfield code="a">Saga (Image Comics) ;</subfield><subfield code="v">v. 1.</subfield></datafield>
                </record>
              </zs:recordData>
              <zs:recordPosition>1</zs:recordPosition>
            </zs:record>
          </zs:records>
        </zs:searchRetrieveResponse>
        """;

    private static Stream Utf8(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text.TrimStart()));

    [Fact]
    public void Bnf_record_gives_series_number_title_and_roles()
    {
        var record = UnimarcParser.Parse(Utf8(BnfAnswer()), FrenchIsbn)!;
        Assert.Equal(LookupSources.Bnf, record.Source);
        Assert.Equal("Jaïna", record.Title);
        Assert.Equal("La légende des dragonniers", record.Series);
        Assert.Equal("1", record.Number);
        Assert.Equal("Soleil", record.Publisher);
        Assert.Equal(new DateOnly(2019, 1, 1), record.ReleaseDate);
        Assert.Equal("fr", record.Language);
        Assert.Equal("Les dragonnières partent en chasse.", record.Summary);
        // the preface writer (080) has no Komga role and is left out
        Assert.Equal([new BookRecordAuthor("Jean-Luc Istin", "writer"), new BookRecordAuthor("Ange", "penciller")], record.Authors);
        Assert.Equal("https://catalogue.bnf.fr/ark:/12148/cb45678901x", record.Url);
    }

    [Fact]
    public void Bnf_title_with_a_part_and_the_record_that_lists_the_isbn()
    {
        const string xml = """
            <srw:searchRetrieveResponse xmlns:srw="http://www.loc.gov/zing/srw/"><srw:records>
              <srw:record><srw:recordData><mxc:record xmlns:mxc="info:lc/xmlns/marcxchange-v2">
                <mxc:datafield tag="010"><mxc:subfield code="a">978-2-302-07547-4</mxc:subfield></mxc:datafield>
                <mxc:datafield tag="200"><mxc:subfield code="a">Autre album</mxc:subfield></mxc:datafield>
              </mxc:record></srw:recordData></srw:record>
              <srw:record><srw:recordData><mxc:record xmlns:mxc="info:lc/xmlns/marcxchange-v2">
                <mxc:controlfield tag="003">http://catalogue.bnf.fr/ark:/12148/cb1</mxc:controlfield>
                <mxc:datafield tag="010"><mxc:subfield code="a">978-2-302-07546-7</mxc:subfield></mxc:datafield>
                <mxc:datafield tag="100"><mxc:subfield code="a">20200101d2020    m  y0frey50      ba</mxc:subfield></mxc:datafield>
                <mxc:datafield tag="200"><mxc:subfield code="a">Thorgal</mxc:subfield><mxc:subfield code="h">3</mxc:subfield></mxc:datafield>
                <mxc:datafield tag="210"><mxc:subfield code="c">Le Lombard</mxc:subfield></mxc:datafield>
                <mxc:datafield tag="700"><mxc:subfield code="a">Van Hamme</mxc:subfield><mxc:subfield code="b">Jean</mxc:subfield></mxc:datafield>
              </mxc:record></srw:recordData></srw:record>
            </srw:records></srw:searchRetrieveResponse>
            """;
        var record = UnimarcParser.Parse(Utf8(xml), FrenchIsbn)!;
        Assert.Equal("Thorgal 3", record.Title);
        Assert.Equal("Thorgal", record.Series);
        Assert.Equal("3", record.Number);
        Assert.Equal("Le Lombard", record.Publisher);
        Assert.Equal(new DateOnly(2020, 1, 1), record.ReleaseDate);
        Assert.Equal([new BookRecordAuthor("Jean Van Hamme", "writer")], record.Authors);
        Assert.Equal("https://catalogue.bnf.fr/ark:/12148/cb1", record.Url);
    }

    [Fact]
    public void Bnf_answer_without_records_or_with_a_dtd()
    {
        Assert.Null(UnimarcParser.Parse(Utf8("""<srw:searchRetrieveResponse xmlns:srw="http://www.loc.gov/zing/srw/"><srw:numberOfRecords>0</srw:numberOfRecords><srw:records/></srw:searchRetrieveResponse>"""), FrenchIsbn));
        Assert.Throws<System.Xml.XmlException>(() => UnimarcParser.Parse(Utf8("""<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e "boom">]><x>&e;</x>"""), FrenchIsbn));
    }

    [Fact]
    public void Loc_record_gives_series_number_roles_and_the_lccn_link()
    {
        var record = Marc21Parser.Parse(Utf8(LocAnswer()), EnglishIsbn, LookupSources.Loc)!;
        Assert.Equal(LookupSources.Loc, record.Source);
        Assert.Equal("Saga 1", record.Title);
        Assert.Equal("Saga", record.Series);
        Assert.Equal("1", record.Number);
        Assert.Equal("Image Comics", record.Publisher);
        Assert.Equal(new DateOnly(2012, 1, 1), record.ReleaseDate);
        Assert.Equal("en", record.Language);
        Assert.Equal("Two soldiers from opposite sides of a galactic war fall in love.", record.Summary);
        Assert.Equal(
            [new BookRecordAuthor("Brian K. Vaughan", "writer"), new BookRecordAuthor("Fiona Staples", "penciller"), new BookRecordAuthor("Fonografiks Fletcher", "letterer")],
            record.Authors);
        Assert.Equal("https://lccn.loc.gov/2012277012", record.Url);
    }

    [Fact]
    public void Kb_record_gives_title_series_authors_publisher_and_link()
    {
        var record = KbSparqlParser.Parse(Utf8(KbAnswer()), DutchIsbn)!;
        Assert.Equal(LookupSources.Kb, record.Source);
        Assert.Equal("De gezanten van Ghana", record.Title);
        Assert.Equal("Suske en Wiske", record.Series);
        Assert.Equal("350", record.Number);
        Assert.Equal("Standaard Uitgeverij", record.Publisher);
        Assert.Equal(new DateOnly(2019, 1, 1), record.ReleaseDate);
        Assert.Equal("nl", record.Language);
        Assert.Equal("Suske en Wiske reizen naar Ghana.", record.Summary);
        Assert.Equal([new BookRecordAuthor("Willy Vandersteen", "writer"), new BookRecordAuthor("Paul Geerts", "writer")], record.Authors);
        Assert.Equal("https://data.bibliotheken.nl/id/nbt/p123456789", record.Url);
    }

    [Fact]
    public void Kb_roles_come_from_the_statement_of_responsibility()
    {
        var record = KbSparqlParser.Parse(Utf8(KbWunderwaffenAnswer()), "9789088105449")!;
        Assert.Equal("Bij de poorten van de hel", record.Title);
        Assert.Equal("Wunderwaffen", record.Series);
        Assert.Equal("Uitgeverij Daedalus", record.Publisher);
        Assert.Equal(new DateOnly(2014, 1, 1), record.ReleaseDate);
        Assert.Equal("nl", record.Language);
        Assert.Equal("https://data.bibliotheken.nl/id/nbt/p39213716X", record.Url);
        Assert.Equal(
            [
                new BookRecordAuthor("R.D. Nolane", "writer"),
                new BookRecordAuthor("Digikore Studios", "colorist"),
                new BookRecordAuthor("Maza", "penciller"),
                new BookRecordAuthor("Kris De Saeger", "translator"),
            ],
            record.Authors);
        Assert.Equal(["writer", "penciller"], KbSparqlParser.Roles("scenario en tekeningen Willy Vandersteen", "Vandersteen, Willy"));
        // a first name is no role word ("Arthur" is not "art"), a person the statement does not name has no role
        Assert.Equal(["writer"], KbSparqlParser.Roles("scénario Arthur Qwak ; dessin Jean", "Qwak, Arthur"));
        Assert.Empty(KbSparqlParser.Roles("tekeningen Maza", "Nolane, R.D."));
        Assert.Empty(KbSparqlParser.Roles(null, "Maza"));
    }

    [Fact]
    public void Kb_query_asks_both_isbn_forms_and_a_changed_format_is_unreadable()
    {
        Assert.Equal("9002268505", KbSparqlParser.Isbn10(DutchIsbn));
        Assert.Null(KbSparqlParser.Isbn10("9791032500224"));
        var query = KbSparqlParser.Query(DutchIsbn);
        Assert.Contains("\"9789002268502\" \"9002268505\"", query);
        Assert.Null(KbSparqlParser.Parse(Utf8("""{"head": {"vars": []}, "results": {"bindings": []}}"""), DutchIsbn));
        Assert.Throws<System.Text.Json.JsonException>(() => KbSparqlParser.Parse(Utf8("""{"error": "no such endpoint"}"""), DutchIsbn));
        Assert.Equal(("Fontein", new DateOnly(1980, 1, 1)), KbSparqlParser.Imprint("Baarn : Fontein. 1980"));
        Assert.Equal(("Standaard", new DateOnly(2019, 1, 1)), KbSparqlParser.Imprint("Antwerpen : Standaard, c2019"));
        Assert.Equal(("Kluwer Inc", (DateOnly?)null), KbSparqlParser.Imprint("Deventer : Kluwer Inc"));
    }

    [Fact]
    public void An_sru_diagnostic_is_an_unreadable_answer_not_an_unknown_isbn()
    {
        const string xml = """
            <searchRetrieveResponse xmlns="http://www.loc.gov/zing/srw/"><numberOfRecords>0</numberOfRecords>
              <diagnostics><diagnostic xmlns="http://www.loc.gov/zing/srw/diagnostic/"><uri>info:srw/diagnostic/1/16</uri><message>Unsupported index</message><details>num</details></diagnostic></diagnostics>
            </searchRetrieveResponse>
            """;
        var exception = Assert.Throws<System.Xml.XmlException>(() => Marc21Parser.Parse(Utf8(xml), "9783958391017"));
        Assert.Contains("Unsupported index", exception.Message);
        Assert.Throws<System.Xml.XmlException>(() => UnimarcParser.Parse(Utf8(xml), FrenchIsbn));
    }

    [Fact]
    public void Origins_name_the_catalogue_of_each_merged_value()
    {
        var dnb = new BookRecord { Source = LookupSources.Dnb, Title = "Jaina", Authors = [new BookRecordAuthor("Ange", "penciller")], Url = "https://d-nb.info/1" };
        var google = new BookRecord { Source = LookupSources.GoogleBooks, Title = "Jaina!", Summary = "Text", Url = "https://books.google.com/x" };
        var origins = BookRecordMerge.Origins([dnb, google]);
        Assert.Equal("DNB", origins["title"]);
        Assert.Equal("DNB", origins["authors"]);
        Assert.Equal("GOOGLEBOOKS", origins["summary"]);
        Assert.Equal("DNB+GOOGLEBOOKS", origins["links"]);
        Assert.False(origins.ContainsKey("releaseDate"));
    }

    [Theory]
    [InlineData("9783958391017", "DNB,OPENLIBRARY,GOOGLEBOOKS")]
    [InlineData(FrenchIsbn, "BNF,OPENLIBRARY,GOOGLEBOOKS")]
    [InlineData("9791032500224", "BNF,OPENLIBRARY,GOOGLEBOOKS")]
    [InlineData(EnglishIsbn, "LOC,OPENLIBRARY,GOOGLEBOOKS")]
    [InlineData("9780785190219", "LOC,OPENLIBRARY,GOOGLEBOOKS")]
    [InlineData("9789024566211", "KB,OPENLIBRARY,GOOGLEBOOKS")]
    [InlineData(DutchIsbn, "KB,OPENLIBRARY,GOOGLEBOOKS")]
    [InlineData("9788804668237", "OPENLIBRARY,GOOGLEBOOKS")]
    public void Built_in_lists_by_registration_group(string isbn, string expected)
    {
        var groups = new IsbnSourceGroups(LookupSources.Default);
        Assert.Equal(expected.Split(','), groups.For(isbn));
    }

    [Fact]
    public void Configured_lists_replace_the_built_in_ones_and_the_longest_prefix_wins()
    {
        var groups = new IsbnSourceGroups([LookupSources.GoogleBooks], new Dictionary<string, IReadOnlyList<string>>
        {
            ["978-3"] = [LookupSources.Dnb],
            ["97890"] = [LookupSources.Dnb, LookupSources.OpenLibrary],
            ["9789"] = [],
            ["not a prefix"] = [LookupSources.Bnf],
        });
        Assert.Equal([LookupSources.Dnb], groups.For("9783958391017"));
        Assert.Equal([LookupSources.Dnb, LookupSources.OpenLibrary], groups.For("9789024566211"));
        Assert.Empty(groups.For("9789512345678"));
        Assert.Equal([LookupSources.GoogleBooks], groups.For("9788804668237"));
        Assert.Equal([LookupSources.Bnf, LookupSources.OpenLibrary, LookupSources.GoogleBooks], groups.For(FrenchIsbn));
        Assert.Equal(["9783", "97890"], new[] { "978-3", "97890" }.Select(IsbnSourceGroups.NormalizePrefix));
        Assert.Null(IsbnSourceGroups.NormalizePrefix("x9783"));
    }
}
