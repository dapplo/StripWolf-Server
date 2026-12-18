using System.Text;
using StripWolf.Formats.Metadata;
using StripWolf.Server.Application.Reading;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>Which details go into the ComicInfo.xml of a CBZ download (<see cref="DownloadComicInfo"/>, <see cref="ComicInfoRewriter.SetElements"/>)</summary>
public class DownloadComicInfoTests
{
    private static readonly string[] FileTitles = ["Green_Lantern_v4_002", "Green Lantern v4 002"];

    private static ComicInfo Parse(string xml) => ComicInfoParser.Parse(Encoding.UTF8.GetBytes(xml))!;

    private static Dictionary<string, string?> AsDictionary(IReadOnlyList<ComicInfoElement> changes) =>
        changes.ToDictionary(change => change.Name, change => change.Value);

    [Fact]
    public void A_converted_book_without_details_in_its_file_gets_what_a_catalogue_found()
    {
        // Robin's Green Lantern: a PDF converted before Metron answered; its CBZ holds only what the conversion knew
        var file = Parse("<ComicInfo><Series>001-050</Series><Number>2</Number><PageCount>23</PageCount></ComicInfo>");
        var book = new BookMetadata
        {
            Title = "No Fear",
            Summary = "Hal Jordan continues his mission.",
            Number = "2",
            ReleaseDate = new DateOnly(2005, 8, 1),
            Authors = [new Author("Geoff Johns", "writer"), new Author("Carlos Pacheco", "penciller"), new Author("Carlos Pacheco", "cover"),
                new Author("Jesús Merino", "cover")],
            Links = [new WebLink("Metron", "https://metron.cloud/issue/green-lantern-2005-2/")],
        };
        var series = new SeriesMetadata { Title = "001-050", Publisher = "DC Comics", Language = "en" };

        var changes = AsDictionary(DownloadComicInfo.Changes(file, book, series, FileTitles, appendVolume: true));

        Assert.Equal("No Fear", changes["Title"]);
        Assert.Equal("Hal Jordan continues his mission.", changes["Summary"]);
        Assert.Equal(("2005", "8", "1"), (changes["Year"], changes["Month"], changes["Day"]));
        Assert.Equal("Geoff Johns", changes["Writer"]);
        Assert.Equal("Carlos Pacheco", changes["Penciller"]);
        Assert.Equal("Carlos Pacheco, Jesús Merino", changes["CoverArtist"]);
        Assert.Null(changes["Inker"]);
        Assert.Equal("https://metron.cloud/issue/green-lantern-2005-2/", changes["Web"]);
        Assert.Equal("DC Comics", changes["Publisher"]);
        Assert.Equal("en", changes["LanguageISO"]);
        Assert.False(changes.ContainsKey("Number"));
        Assert.False(changes.ContainsKey("Series"));

        var xml = Encoding.UTF8.GetString(ComicInfoRewriter.SetElements(Encoding.UTF8.GetBytes(
            "<ComicInfo><Series>001-050</Series><Number>2</Number><PageCount>23</PageCount></ComicInfo>"),
            DownloadComicInfo.Changes(file, book, series, FileTitles, appendVolume: true))!);
        var written = Parse(xml);
        Assert.Equal("No Fear", written.Title);
        Assert.Equal(23, written.PageCount);
        Assert.Equal(new DateOnly(2005, 8, 1), written.GetReleaseDate());
        // read back the way a scan reads it, the download says what the server says
        Assert.Empty(DownloadComicInfo.Changes(written, book, series, FileTitles, appendVolume: true));
    }

    [Fact]
    public void Values_the_file_already_has_stay_as_written()
    {
        var file = Parse(CoreTestFiles.ComicInfoXml);
        // what a scan of that file stored: tags and genres lower case, authors deduplicated
        var book = new BookMetadata
        {
            Title = "The Wolf Strip", Summary = "A synthetic comic.", Number = "7", ReleaseDate = new DateOnly(2024, 5, 17), Isbn = "9781234567897",
            Authors = [new Author("Alice Writer", "writer"), new Author("Bob Writer", "writer"), new Author("alice writer", "writer"), new Author("Bob Penciller", "penciller")],
        };
        var series = new SeriesMetadata
        {
            Title = "StripWolf Test Series (2)", Publisher = "Dapplo Test Press", Language = "en", Genres = ["action", "comedy"], TotalBookCount = 12,
            ReadingDirection = "RIGHT_TO_LEFT",
        };
        Assert.Empty(DownloadComicInfo.Changes(file, book, series, FileTitles, appendVolume: true));

        // an unlocked value that differs from the file's (a library that does not import ComicInfo) leaves the file's
        Assert.Empty(DownloadComicInfo.Changes(file, book with { Title = "From the file name", Summary = "" }, series, FileTitles, appendVolume: true));
    }

    [Fact]
    public void Locked_values_win_and_a_locked_empty_value_removes_the_files()
    {
        var file = Parse(CoreTestFiles.ComicInfoXml);
        var book = new BookMetadata
        {
            Title = "Mine", TitleLock = true, Summary = "", SummaryLock = true, Number = "7", ReleaseDate = new DateOnly(2024, 5, 17),
            Isbn = "9781234567897", Tags = ["cosy"], TagsLock = true,
            Authors = [new Author("Alice Writer", "writer"), new Author("Bob Writer", "writer"), new Author("alice writer", "writer"), new Author("Bob Penciller", "penciller")],
        };
        var series = new SeriesMetadata { Title = "StripWolf Test Series (2)", Publisher = "Other Press", PublisherLock = true, Language = "en", Genres = ["action", "comedy"], TotalBookCount = 12 };

        var changes = AsDictionary(DownloadComicInfo.Changes(file, book, series, FileTitles, appendVolume: true));

        Assert.Equal(new Dictionary<string, string?> { ["Title"] = "Mine", ["Summary"] = null, ["Tags"] = "cosy", ["Publisher"] = "Other Press" }, changes);
    }

    [Fact]
    public void A_books_own_reading_direction_wins_over_its_series()
    {
        var file = Parse("<ComicInfo><Title>T</Title></ComicInfo>");
        var series = new SeriesMetadata { Title = "S", ReadingDirection = "RIGHT_TO_LEFT" };
        var flipped = new BookMetadata { Title = "T", ReadingDirection = "LEFT_TO_RIGHT", ReadingDirectionLock = true };
        Assert.Equal("No", AsDictionary(DownloadComicInfo.Changes(file, flipped, series, FileTitles, appendVolume: true))["Manga"]);
        // without a direction of its own the series' counts
        Assert.Equal("YesAndRightToLeft", AsDictionary(DownloadComicInfo.Changes(file, new BookMetadata { Title = "T" }, series, FileTitles, true))["Manga"]);
        // a book read from its file says what the file says: nothing to change
        var manga = Parse("<ComicInfo><Title>T</Title><Manga>YesAndRightToLeft</Manga></ComicInfo>");
        Assert.Empty(DownloadComicInfo.Changes(manga, new BookMetadata { Title = "T", ReadingDirection = "RIGHT_TO_LEFT" }, null, FileTitles, true));
    }

    [Fact]
    public void A_UPC_in_the_file_is_never_replaced_by_an_ISBN()
    {
        var file = Parse("<ComicInfo><Title>T</Title><GTIN>76194134182400211</GTIN></ComicInfo>");
        var book = new BookMetadata { Title = "T", Isbn = "9781234567897" };
        Assert.Empty(DownloadComicInfo.Changes(file, book, null, FileTitles, appendVolume: true));
        Assert.Equal("9781234567897", AsDictionary(DownloadComicInfo.Changes(Parse("<ComicInfo><Title>T</Title></ComicInfo>"), book, null, FileTitles, true))["GTIN"]);
    }

    [Fact]
    public void A_CBZ_without_ComicInfo_gets_one_only_for_more_than_its_names_say()
    {
        var book = new BookMetadata { Title = "Green Lantern v4 002", Number = "2" };
        var series = new SeriesMetadata { Title = "001-050" };
        Assert.Empty(DownloadComicInfo.Changes(null, book, series, FileTitles, appendVolume: true));

        var changes = AsDictionary(DownloadComicInfo.Changes(null, book with { Summary = "Found." }, series, FileTitles, appendVolume: true));
        Assert.Equal(new Dictionary<string, string?> { ["Summary"] = "Found.", ["Number"] = "2", ["Series"] = "001-050" }, changes);
    }

    [Fact]
    public void SetElements_keeps_everything_else_and_puts_new_elements_in_schema_order()
    {
        var source = Encoding.UTF8.GetBytes(CoreTestFiles.ComicInfoXml);
        var result = ComicInfoRewriter.SetElements(source,
        [
            new ComicInfoElement("Summary", "New & <better>"),
            new ComicInfoElement("Inker", "Ink Person"),
            new ComicInfoElement("Penciller", null),
            new ComicInfoElement("Web", "https://example.org/a"),
        ]);
        Assert.NotNull(result);
        var xml = Encoding.UTF8.GetString(result);
        var info = Parse(xml);
        Assert.Equal("New & <better>", info.Summary);
        Assert.Equal("Ink Person", info.Inker);
        Assert.Null(info.Penciller);
        Assert.Equal("https://example.org/a", info.Web);
        Assert.Equal("The Wolf Strip", info.Title);
        Assert.Equal(2, info.Pages.Count);
        Assert.Contains("<UnknownElement>", xml, StringComparison.Ordinal);
        Assert.True(xml.IndexOf("<Inker>", StringComparison.Ordinal) > xml.IndexOf("<Writer>", StringComparison.Ordinal));
        Assert.True(xml.IndexOf("<Inker>", StringComparison.Ordinal) < xml.IndexOf("<Publisher>", StringComparison.Ordinal));
        Assert.True(xml.IndexOf("<Web>", StringComparison.Ordinal) < xml.IndexOf("<PageCount>", StringComparison.Ordinal));

        var fresh = ComicInfoRewriter.SetElements([], [new ComicInfoElement("Title", "T"), new ComicInfoElement("Series", "S")]);
        Assert.Equal(("T", "S"), (Parse(Encoding.UTF8.GetString(fresh!)).Title, Parse(Encoding.UTF8.GetString(fresh!)).Series));
        Assert.True(Encoding.UTF8.GetString(fresh!).IndexOf("<Title>", StringComparison.Ordinal) < Encoding.UTF8.GetString(fresh!).IndexOf("<Series>", StringComparison.Ordinal));

        Assert.Null(ComicInfoRewriter.SetElements("<NotComicInfo/>"u8, [new ComicInfoElement("Title", "T")]));
        Assert.Null(ComicInfoRewriter.SetElements(source, [new ComicInfoElement("Pages", "x")]));
        Assert.Null(ComicInfoRewriter.SetElements(source, [new ComicInfoElement("Evil", "x")]));
    }
}
