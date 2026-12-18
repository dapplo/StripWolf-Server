
namespace StripWolf.Server.Tests.Core.Naming;

public class BookNameParserTests
{
    /// <summary>Robin's folder "Comic  die.schiffbruechigen.von.ythaq" on the NAS, file names without ".cbr"</summary>
    public static readonly string[] Ythaq =
    [
        "Die Schiffbrüchigen von Ythaq 12 - Die Schlüssel des Nichts (Splitter 2015-02) (2560-600) (T_Cecc)",
        "die.schiffbruechigen.von.ythaq.01--terra.incognita.(splitter.2006)",
        "die.schiffbruechigen.von.ythaq.02--die.falsche.ophyde.(splitter.2006)",
        "die.schiffbruechigen.von.ythaq.03--seufzer.der.sterne.(splitter.2007)",
        "die.schiffbruechigen.von.ythaq.04--khengis.rache.(splitter.2007)",
        "die.schiffbruechigen.von.ythaq.05--das.letzte.geheimnis.(splitter.2008)",
        "die.schiffbruechigen.von.ythaq.06--aufstand.der.spielfiguren.(splitter.2009)",
        "die.schiffbruechigen.von.ythaq.07--das.zeichen.der.ythen.(splitter.2010)",
        "die.schiffbruechigen.von.ythaq.08--der.spiegel.der.luegen.(splitter.2010)",
        "die.schiffbruechigen.von.ythaq.09--die.unfassbare.wahrheit.(splitter.2011)",
        "die.schiffbruechigen.von.ythaq.10--nehorf-capitol.transit.(splitter.2013-01).(das)",
        "die.schiffbruechigen.von.ythaq.11--der.atem.des.ogers-(splitter.2013-12.das.panini)",
    ];

    [Theory]
    [InlineData(0, "Die Schiffbrüchigen von Ythaq", "12", 12f, "Die Schlüssel des Nichts", "Splitter", 2015, 2)]
    [InlineData(1, "Die schiffbruechigen von ythaq", "1", 1f, "Terra incognita", "Splitter", 2006, null)]
    [InlineData(2, "Die schiffbruechigen von ythaq", "2", 2f, "Die falsche ophyde", "Splitter", 2006, null)]
    [InlineData(4, "Die schiffbruechigen von ythaq", "4", 4f, "Khengis rache", "Splitter", 2007, null)]
    [InlineData(8, "Die schiffbruechigen von ythaq", "8", 8f, "Der spiegel der luegen", "Splitter", 2010, null)]
    [InlineData(10, "Die schiffbruechigen von ythaq", "10", 10f, "Nehorf-capitol transit", "Splitter", 2013, 1)]
    [InlineData(11, "Die schiffbruechigen von ythaq", "11", 11f, "Der atem des ogers", "Splitter", 2013, 12)]
    public void Robins_Ythaq_files_are_read(int index, string series, string number, float sort, string title, string publisher, int year, int? month)
    {
        var parsed = BookNameParser.Parse(Ythaq[index]);

        Assert.Equal(series, parsed.Series);
        Assert.Equal(number, parsed.Number);
        Assert.Equal(sort, parsed.NumberSort);
        Assert.Equal(title, parsed.Title);
        Assert.Equal(publisher, parsed.Publisher);
        Assert.Equal(year, parsed.Year);
        Assert.Equal(month, parsed.Month);
    }

    [Fact]
    public void Release_and_scanner_tags_are_dropped()
    {
        var parsed = BookNameParser.Parse(Ythaq[0]);

        Assert.Equal("Die Schiffbrüchigen von Ythaq 12 - Die Schlüssel des Nichts", parsed.CleanName);
        Assert.Equal("Die Schlüssel des Nichts", parsed.DisplayTitle);
    }

    [Fact]
    public void Every_Ythaq_file_has_its_number()
    {
        var numbers = Ythaq.Select(name => BookNameParser.Parse(name).NumberSort).Order().ToList();

        Assert.Equal(Enumerable.Range(1, 12).Select(n => (float?)n), numbers);
    }

    [Theory]
    [InlineData("Asterix Band 5 - Die Tour de France", "de", "Asterix", "5", "Die Tour de France")]
    [InlineData("Blacksad Tome 3 - Âme rouge", "fr", "Blacksad", "3", "Âme rouge")]
    [InlineData("Saga Vol. 2", "en", "Saga", "2", null)]
    [InlineData("Saga #007", null, "Saga", "7", null)]
    [InlineData("100 Bullets 05 - The Counterfifth Detective", null, "100 Bullets", "5", "The Counterfifth Detective")]
    [InlineData("Spirou_und_Fantasio_042", null, "Spirou und Fantasio", "42", null)]
    [InlineData("Lucky Luke 12.5 - Sonderband", null, "Lucky Luke", "12.5", "Sonderband")]
    [InlineData("Batman 1989 - 01 - Movie Adaptation", null, "Batman 1989", "1", "Movie Adaptation")]
    [InlineData("01 - Terra Incognita", null, null, "1", "Terra Incognita")]
    [InlineData("Asterix 01 Asterix der Gallier", null, "Asterix", "1", "Asterix der Gallier")]
    [InlineData("Tintin 3a", null, "Tintin", "3a", null)]
    public void Common_naming_styles(string name, string? language, string? series, string number, string? title)
    {
        var parsed = BookNameParser.Parse(name, NamingRules.For(language is null ? [] : [language]));

        Assert.Equal(series, parsed.Series);
        Assert.Equal(number, parsed.Number);
        Assert.Equal(title, parsed.Title);
    }

    // Robin's real file names: a number in the title after "<number> - " is part of the title, even after "Nr." or "Deel"
    [Theory]
    [InlineData("LTB_177_-_Die_Jagd_auf_Karte_Nr.1_(1.Auflage_Ehapa_1992)", "de", "LTB", "177", "Die Jagd auf Karte Nr 1")]
    [InlineData("LTB_002_-_Das_Ewige_Feuer_1._Auflage", "de", "LTB", "2", "Das Ewige Feuer 1 Auflage")]
    [InlineData("Bob Morane - 45 - De Tanden Van De Tijger Deel 1", "nl", "Bob Morane", "45", "De Tanden Van De Tijger Deel 1")]
    [InlineData("Robert En Bertrand - 067 - Jacht Op Nr 17", "nl", "Robert En Bertrand", "67", "Jacht Op Nr 17")]
    [InlineData("Terug Naar Aldebaran - 01 - Episode 1", "en", "Terug Naar Aldebaran", "1", "Episode 1")]
    [InlineData("Prometheus - 09 - In Der Dunkelheit Teil 1 (Splitter 2014)", "de", "Prometheus", "9", "In Der Dunkelheit Teil 1")]
    public void A_number_in_the_title_is_not_the_books(string name, string language, string series, string number, string title)
    {
        var parsed = BookNameParser.Parse(name, NamingRules.For([language]));

        Assert.Equal(series, parsed.Series);
        Assert.Equal(number, parsed.Number);
        Assert.Equal(title, parsed.Title);
    }

    [Fact]
    public void An_issue_number_with_hash_still_counts_after_a_separator()
    {
        // Reading-order prefixes: the issue number written with '#' is the book's
        Assert.Equal("1", BookNameParser.Parse("11 - Fantastic Four - House of M #01").Number);
        Assert.Equal("58", BookNameParser.Parse("001X-men #058").Number);
    }

    [Fact]
    public void A_year_written_with_an_apostrophe_is_not_a_number()
    {
        var parsed = BookNameParser.Parse("Showcase '93 002 Catwoman Blue Devil Cyborg");

        Assert.Equal("2", parsed.Number);
        Assert.Equal("Showcase '93", parsed.Series);
        Assert.Equal("1", BookNameParser.Parse("Batman '66 - The Lost Episode 001 (2015) (digital)").Number);
    }

    [Fact]
    public void A_name_without_number_keeps_its_readable_name()
    {
        var parsed = BookNameParser.Parse("the.long.halloween.(dc.2011)");

        Assert.Null(parsed.Number);
        Assert.Null(parsed.Series);
        Assert.Equal("The long halloween", parsed.DisplayTitle);
        Assert.Equal("Dc", parsed.Publisher);
        Assert.Equal(2011, parsed.Year);
    }

    [Fact]
    public void A_year_alone_is_not_a_number()
    {
        Assert.Null(BookNameParser.Parse("Sin City 1991").Number);
    }

    [Fact]
    public void Number_words_follow_the_library_languages()
    {
        // "Tome" is French: an English library keeps it in the series name
        Assert.Equal("Blacksad", BookNameParser.Parse("Blacksad Tome 3", NamingRules.For(["fr"])).Series);
        Assert.Equal("Blacksad Tome", BookNameParser.Parse("Blacksad Tome 3", NamingRules.For(["en"])).Series);
        Assert.Equal("Blacksad", BookNameParser.Parse("Blacksad Tome 3", NamingRules.FitsMost).Series);
    }
}
