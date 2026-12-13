using System.Text;
using StripWolf.Server.Domain.Metadata;
using StripWolf.Formats.Metadata;

namespace StripWolf.Server.Tests.Core;

public class ComicInfoParserTests
{
    private static ComicInfo? Parse(string xml) => ComicInfoParser.Parse(Encoding.UTF8.GetBytes(xml));

    [Fact]
    public void Parses_all_fields_including_adjacent_elements()
    {
        var info = Parse(CoreTestFiles.ComicInfoXml);

        Assert.NotNull(info);
        Assert.Equal("The Wolf Strip", info.Title);
        Assert.Equal("StripWolf Test Series", info.Series);
        Assert.Equal("7", info.Number);
        Assert.Equal(12, info.Count);
        Assert.Equal(2, info.Volume);
        Assert.Equal("A synthetic comic.", info.Summary);
        Assert.Equal("Dapplo Test Press", info.Publisher);
        Assert.Equal(4, info.PageCount);
        Assert.Equal("en", info.LanguageISO);
        Assert.Equal(Manga.YesAndRightToLeft, info.Manga);
        Assert.Equal(4.5m, info.CommunityRating);
        Assert.Equal("9781234567897", info.GTIN);
        Assert.Equal(new DateOnly(2024, 5, 17), info.GetReleaseDate());
        Assert.Equal(ReadingDirections.RightToLeft, info.GetReadingDirection());
        Assert.Equal(15, info.GetAgeRating());
        Assert.Equal(7f, info.GetNumberSort());
        Assert.Equal(["Alice Writer", "Bob Writer"], ComicInfo.SplitList(info.Writer));
        Assert.Equal(["Action", "Comedy"], ComicInfo.SplitList(info.Genre));

        Assert.Equal(2, info.Pages.Count);
        Assert.Equal("FrontCover", info.Pages[0].Type);
        Assert.Equal(300, info.Pages[0].ImageWidth);
        Assert.Equal(2, info.Pages[1].Image);
        Assert.True(info.Pages[1].DoublePage);
        Assert.Equal(1234, info.Pages[1].ImageSize);
        Assert.Equal("Middle", info.Pages[1].Bookmark);
    }

    [Fact]
    public void Every_text_field_is_read()
    {
        string[] fields =
        [
            "Title", "Series", "Number", "AlternateSeries", "AlternateNumber", "Summary", "Notes", "Writer", "Penciller", "Inker",
            "Colorist", "Letterer", "CoverArtist", "Editor", "Translator", "Publisher", "Imprint", "Genre", "Tags", "Web",
            "LanguageISO", "Format", "PageProgressionDirection", "Characters", "Teams", "Locations", "ScanInformation", "StoryArc",
            "StoryArcNumber", "SeriesGroup", "AgeRating", "GTIN", "MainCharacterOrTeam", "Review",
        ];
        var xml = "<ComicInfo>" + string.Concat(fields.Select(f => $"<{f}>v-{f}</{f}>")) +
                  "<AlternateCount>3</AlternateCount><BlackAndWhite>Yes</BlackAndWhite></ComicInfo>";

        var info = Parse(xml)!;

        Assert.Equal("v-Inker", info.Inker);
        Assert.Equal("v-Translator", info.Translator);
        Assert.Equal("v-MainCharacterOrTeam", info.MainCharacterOrTeam);
        Assert.Equal("v-Review", info.Review);
        Assert.Equal("v-StoryArcNumber", info.StoryArcNumber);
        Assert.Equal("v-SeriesGroup", info.SeriesGroup);
        Assert.Equal("v-ScanInformation", info.ScanInformation);
        Assert.Equal("v-Web", info.Web);
        Assert.Equal("v-Locations", info.Locations);
        Assert.Equal("v-CoverArtist", info.CoverArtist);
        Assert.Equal(3, info.AlternateCount);
        Assert.Equal(YesNo.Yes, info.BlackAndWhite);
        Assert.Null(info.Manga);
    }

    [Fact]
    public void Rejects_a_document_type_definition()
    {
        const string billionLaughs = """
            <?xml version="1.0"?>
            <!DOCTYPE lolz [
              <!ENTITY lol "lol">
              <!ENTITY lol2 "&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;">
              <!ENTITY lol3 "&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;">
            ]>
            <ComicInfo><Title>&lol3;</Title></ComicInfo>
            """;
        const string externalEntity = """
            <?xml version="1.0"?>
            <!DOCTYPE ComicInfo [ <!ENTITY xxe SYSTEM "file:///etc/passwd"> ]>
            <ComicInfo><Title>&xxe;</Title></ComicInfo>
            """;

        Assert.Null(Parse(billionLaughs));
        Assert.Null(Parse(externalEntity));
    }

    [Fact]
    public void Rejects_oversized_and_broken_documents()
    {
        var big = "<ComicInfo><Summary>" + new string('x', 5000) + "</Summary></ComicInfo>";
        Assert.Null(ComicInfoParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(big)), maxBytes: 1000));
        Assert.NotNull(ComicInfoParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(big)), maxBytes: 10000));
        Assert.Null(Parse("<ComicInfo><Title>open"));
        Assert.Null(Parse("<Other/>"));
        Assert.Null(Parse(""));
    }

    [Fact]
    public void Tolerates_markup_in_text_and_legacy_encodings()
    {
        var info = Parse("<ComicInfo><Summary>A <b>bold</b> move</Summary><Title>T</Title></ComicInfo>")!;
        Assert.Equal("A bold move", info.Summary);
        Assert.Equal("T", info.Title);

        var latin1 = Encoding.Latin1.GetBytes("<?xml version=\"1.0\" encoding=\"windows-1252\"?><ComicInfo><Title>Café</Title></ComicInfo>");
        Assert.Equal("Café", ComicInfoParser.Parse(latin1)!.Title);

        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><ComicInfo><Title>Über</Title></ComicInfo>")).ToArray();
        Assert.Equal("Über", ComicInfoParser.Parse(utf16)!.Title);
    }

    [Fact]
    public void Invalid_values_are_ignored()
    {
        var info = Parse("<ComicInfo><Year>2023</Year><Month>2</Month><Day>30</Day><Count>many</Count><Manga>Perhaps</Manga><AgeRating>Rating Pending</AgeRating></ComicInfo>")!;

        Assert.Null(info.GetReleaseDate());
        Assert.Null(info.Count);
        Assert.Null(info.Manga);
        Assert.Null(info.GetAgeRating());
        Assert.Null(info.GetReadingDirection());
    }

    [Theory]
    [InlineData("Adults Only 18+", 18)]
    [InlineData("Early Childhood", 3)]
    [InlineData("everyone", 0)]
    [InlineData("Everyone 10+", 10)]
    [InlineData("G", 0)]
    [InlineData("Kids to Adults", 6)]
    [InlineData("M", 17)]
    [InlineData("MA15+", 15)]
    [InlineData("Mature 17+", 17)]
    [InlineData("PG", 8)]
    [InlineData("R18+", 18)]
    [InlineData("Teen", 13)]
    [InlineData("X18+", 18)]
    [InlineData("Unknown", null)]
    [InlineData("nonsense", null)]
    public void Maps_age_ratings_like_Komga(string value, int? age) => Assert.Equal(age, ComicInfo.MapAgeRating(value));

    [Fact]
    public void Reading_direction_from_manga()
    {
        Assert.Equal(ReadingDirections.LeftToRight, new ComicInfo { Manga = Manga.No }.GetReadingDirection());
        Assert.Null(new ComicInfo { Manga = Manga.Yes }.GetReadingDirection());
        Assert.Equal(new DateOnly(1999, 1, 1), new ComicInfo { Year = 1999 }.GetReleaseDate());
    }

    [Theory]
    [InlineData("ComicInfo.xml", true)]
    [InlineData("sub/dir/comicinfo.XML", true)]
    [InlineData("sub\\ComicInfo.xml", true)]
    [InlineData("NotComicInfo.xml", false)]
    [InlineData("ComicInfo.xml/page.jpg", false)]
    public void Recognizes_the_file_name(string name, bool expected) => Assert.Equal(expected, ComicInfoParser.IsComicInfoFileName(name));

    [Fact]
    public void Reads_every_v21_element()
    {
        // the element names of the ComicInfo v2.1 schema (anansi-project/comicinfo, drafts/v2.1/ComicInfo.xsd)
        var xml = """
            <ComicInfo>
              <Title>T</Title><Series>S</Series><Number>1</Number><Count>5</Count><Volume>2</Volume>
              <AlternateSeries>AS</AlternateSeries><AlternateNumber>3</AlternateNumber><AlternateCount>7</AlternateCount>
              <Summary>Sum</Summary><Notes>N</Notes><Year>2020</Year><Month>2</Month><Day>3</Day>
              <Writer>W</Writer><Penciller>P</Penciller><Inker>I</Inker><Colorist>C</Colorist><Letterer>L</Letterer>
              <CoverArtist>CA</CoverArtist><Editor>E</Editor><Translator>Tr</Translator><Publisher>Pub</Publisher><Imprint>Imp</Imprint>
              <Genre>G</Genre><Tags>Tg</Tags><Web>https://example.com</Web><PageCount>12</PageCount><LanguageISO>de</LanguageISO>
              <Format>Trade</Format><BlackAndWhite>No</BlackAndWhite><Manga>No</Manga><Characters>Ada, Bob</Characters><Teams>Crew</Teams>
              <Locations>Harbor</Locations><ScanInformation>Scan</ScanInformation><StoryArc>Arc</StoryArc><StoryArcNumber>4</StoryArcNumber>
              <SeriesGroup>Grp</SeriesGroup><AgeRating>Teen</AgeRating><CommunityRating>3.5</CommunityRating>
              <MainCharacterOrTeam>Ada</MainCharacterOrTeam><Review>Great</Review><GTIN>9780306406157</GTIN>
              <Pages><Page Image="0" Type="FrontCover" /></Pages>
            </ComicInfo>
            """;
        var info = Parse(xml)!;
        Assert.Equal("Imp", info.Imprint);
        Assert.Equal("Trade", info.Format);
        Assert.Equal(YesNo.No, info.BlackAndWhite);
        Assert.Equal(["Ada", "Bob"], ComicInfo.SplitList(info.Characters));
        Assert.Equal("Crew", info.Teams);
        Assert.Equal("Harbor", info.Locations);
        Assert.Equal("Scan", info.ScanInformation);
        Assert.Equal("N", info.Notes);
        Assert.Equal(7, info.AlternateCount);
        Assert.Equal("4", info.StoryArcNumber);
        Assert.Equal("Grp", info.SeriesGroup);
        Assert.Equal(3.5m, info.CommunityRating);
        Assert.Equal("Ada", info.MainCharacterOrTeam);
        Assert.Equal("Great", info.Review);
        Assert.Equal(12, info.PageCount);
        Assert.Equal(0, Assert.Single(info.Pages).Image);
    }

    [Fact]
    public void Page_attributes_are_bounded_and_a_missing_image_is_kept_as_null()
    {
        var huge = new string('x', 100_000);
        var xml = $"""
            <ComicInfo><Pages>
              <Page Type="{huge}" Bookmark="{huge}" Key="{huge}" />
              <Page Image="abc" ImageWidth="99999999999" />
              <Page Image="-1" />
            </Pages></ComicInfo>
            """;
        var info = Parse(xml)!;
        Assert.Equal(3, info.Pages.Count);
        Assert.Null(info.Pages[0].Image);
        Assert.Equal(ComicInfoParser.MaxAttributeLength, info.Pages[0].Type!.Length);
        Assert.Equal(ComicInfoParser.MaxAttributeLength, info.Pages[0].Bookmark!.Length);
        Assert.Equal(ComicInfoParser.MaxAttributeLength, info.Pages[0].Key!.Length);
        Assert.Null(info.Pages[1].Image);
        Assert.Null(info.Pages[1].ImageWidth);
        Assert.Equal(-1, info.Pages[2].Image);
    }

    [Fact]
    public void Every_value_the_parser_reads_survives_writing_and_reading_again()
    {
        var info = new ComicInfo
        {
            Count = 3, Volume = 2, AlternateCount = 4, Year = 2024, Month = 5, Day = 6, PageCount = 1,
            BlackAndWhite = YesNo.No, Manga = Manga.YesAndRightToLeft, AgeRating = "MA15+", CommunityRating = 4.5m,
            Pages = [new ComicInfoPage { Image = 0, Type = "FrontCover", DoublePage = true, ImageWidth = 10, ImageHeight = 20, ImageSize = 30, Bookmark = "b", Key = "k" }],
        };
        // every text property gets its own name as value, so a property the writer forgets fails here
        var texts = typeof(ComicInfo).GetProperties().Where(property => property.PropertyType == typeof(string) && property.CanWrite && property.Name != nameof(ComicInfo.AgeRating)).ToList();
        foreach (var property in texts)
        {
            property.SetValue(info, "v-" + property.Name);
        }

        var read = ComicInfoParser.Parse(ComicInfoWriter.Write(info))!;

        foreach (var property in texts)
        {
            Assert.Equal("v-" + property.Name, property.GetValue(read));
        }
        Assert.Equal((3, 2, 4, 2024, 5, 6, 1), (read.Count, read.Volume, read.AlternateCount, read.Year, read.Month, read.Day, read.PageCount));
        Assert.Equal((YesNo.No, Manga.YesAndRightToLeft, "MA15+", 4.5m), (read.BlackAndWhite, read.Manga, read.AgeRating, read.CommunityRating));
        var page = Assert.Single(read.Pages);
        Assert.Equal((0, "FrontCover", true, 10, 20, 30L, "b", "k"), (page.Image, page.Type, page.DoublePage, page.ImageWidth, page.ImageHeight, page.ImageSize, page.Bookmark, page.Key));
    }
}
