using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

public class SpreadsTests
{
    private static List<PageSize> Portrait(int count) => Enumerable.Repeat(new PageSize(1200, 1800), count).ToList();

    [Fact]
    public void SinglePageModeShowsOnePageEach()
    {
        var spreads = Spreads.Build(Portrait(3), doublePage: false, coverAlone: true);
        Assert.Equal([[1], [2], [3]], spreads);
    }

    [Fact]
    public void DoublePageWithCoverAlonePairsTheRest()
    {
        var spreads = Spreads.Build(Portrait(6), doublePage: true, coverAlone: true);
        Assert.Equal([[1], [2, 3], [4, 5], [6]], spreads);
    }

    [Fact]
    public void DoublePageWithoutCoverAlonePairsFromTheStart()
    {
        var spreads = Spreads.Build(Portrait(5), doublePage: true, coverAlone: false);
        Assert.Equal([[1, 2], [3, 4], [5]], spreads);
    }

    [Fact]
    public void WidePagesStandAloneAndPairingRestartsAfterThem()
    {
        var pages = Portrait(8);
        pages[3] = new PageSize(2400, 1800); // page 4 is a spread
        var spreads = Spreads.Build(pages, doublePage: true, coverAlone: true);
        Assert.Equal([[1], [2, 3], [4], [5, 6], [7, 8]], spreads);
    }

    [Fact]
    public void UnknownSizesAreTreatedAsPortrait()
    {
        var spreads = Spreads.Build([new(0, 0), new(0, 0), new(0, 0)], doublePage: true, coverAlone: false);
        Assert.Equal([[1, 2], [3]], spreads);
    }

    [Fact]
    public void IndexOfFindsTheSpreadOfAPageAndClamps()
    {
        var spreads = Spreads.Build(Portrait(6), doublePage: true, coverAlone: true);
        Assert.Equal(1, Spreads.IndexOf(spreads, 3));
        Assert.Equal(0, Spreads.IndexOf(spreads, -5));
        Assert.Equal(3, Spreads.IndexOf(spreads, 99));
    }

    [Fact]
    public void RightToLeftReversesTheScreenOrder()
    {
        Assert.Equal([3, 2], Spreads.ScreenOrder([2, 3], ReaderDirection.RightToLeft));
        Assert.Equal([2, 3], Spreads.ScreenOrder([2, 3], ReaderDirection.LeftToRight));
    }

    [Fact]
    public void PreloadsTheNextThreePagesAndThePreviousOne()
    {
        var spreads = Spreads.Build(Portrait(10), doublePage: false, coverAlone: true);
        Assert.Equal([6, 7, 8, 4], Spreads.PreloadPages(spreads, 4, 10));
        Assert.Equal([10], Spreads.PreloadPages(spreads, 8, 10).Take(1));
        Assert.Equal([2, 3, 4], Spreads.PreloadPages(spreads, 0, 10));
    }
}

public class ReaderInputTests
{
    [Theory]
    [InlineData("right", ReaderDirection.LeftToRight, ReaderAction.Next)]
    [InlineData("left", ReaderDirection.LeftToRight, ReaderAction.Previous)]
    [InlineData("right", ReaderDirection.RightToLeft, ReaderAction.Previous)]
    [InlineData("left", ReaderDirection.RightToLeft, ReaderAction.Next)]
    [InlineData("bottom", ReaderDirection.Vertical, ReaderAction.Next)]
    [InlineData("top", ReaderDirection.Vertical, ReaderAction.Previous)]
    [InlineData("center", ReaderDirection.RightToLeft, ReaderAction.ToggleToolbar)]
    public void ZonesFollowTheReadingDirection(string zone, ReaderDirection direction, ReaderAction expected) =>
        Assert.Equal(expected, ReaderInput.Zone(zone, direction));

    [Theory]
    [InlineData("left", ReaderDirection.LeftToRight, ReaderAction.Next)]
    [InlineData("left", ReaderDirection.RightToLeft, ReaderAction.Previous)]
    [InlineData("up", ReaderDirection.Vertical, ReaderAction.Next)]
    [InlineData("up", ReaderDirection.LeftToRight, ReaderAction.None)]
    public void SwipesFollowTheReadingDirection(string movement, ReaderDirection direction, ReaderAction expected) =>
        Assert.Equal(expected, ReaderInput.Swipe(movement, direction));

    [Theory]
    [InlineData("ArrowRight", false, ReaderDirection.LeftToRight, ReaderAction.Next)]
    [InlineData("ArrowRight", false, ReaderDirection.RightToLeft, ReaderAction.Previous)]
    [InlineData(" ", false, ReaderDirection.LeftToRight, ReaderAction.Next)]
    [InlineData(" ", true, ReaderDirection.LeftToRight, ReaderAction.Previous)]
    [InlineData("End", false, ReaderDirection.LeftToRight, ReaderAction.Last)]
    [InlineData("f", false, ReaderDirection.LeftToRight, ReaderAction.Fullscreen)]
    [InlineData("Escape", false, ReaderDirection.LeftToRight, ReaderAction.Exit)]
    [InlineData("p", false, ReaderDirection.LeftToRight, ReaderAction.TogglePanels)]
    [InlineData("x", false, ReaderDirection.LeftToRight, ReaderAction.None)]
    public void Keys(string key, bool shift, ReaderDirection direction, ReaderAction expected) =>
        Assert.Equal(expected, ReaderInput.Key(key, shift, direction));
}

public class ReaderSettingsTests
{
    [Fact]
    public void SeriesReadingDirectionSetsTheDefaults()
    {
        var defaults = new ReaderSettings { Fit = ReaderFit.Height };
        Assert.Equal(ReaderDirection.RightToLeft, ReaderSettings.ForSeries(defaults, "RIGHT_TO_LEFT").Direction);
        var webtoon = ReaderSettings.ForSeries(defaults, "WEBTOON");
        Assert.Equal(ReaderMode.Continuous, webtoon.Mode);
        Assert.Equal(ReaderFit.Width, webtoon.Fit);
        Assert.Equal(ReaderDirection.LeftToRight, ReaderSettings.ForSeries(defaults, "").Direction);
        Assert.Equal(ReaderFit.Height, ReaderSettings.ForSeries(defaults, "").Fit);
    }

    [Fact]
    public void InvalidStoredValuesAreNormalized()
    {
        var broken = new ReaderSettings { Mode = (ReaderMode)42, Fit = (ReaderFit)(-1) }.Normalized();
        Assert.Equal(ReaderMode.Single, broken.Mode);
        Assert.Equal(ReaderFit.Screen, broken.Fit);
    }
}

public class PageImagesTests
{
    [Fact]
    public void ConvertsOnlyWhatTheBrowserCannotShow()
    {
        Assert.Equal("api/stripwolf/v1/books/B1/pages/3", PageImages.Url("B1", 3, "image/jpeg"));
        Assert.Equal("api/stripwolf/v1/books/B1/pages/3?convert=jpeg", PageImages.Url("B1", 3, "image/tiff"));
        Assert.Equal("api/stripwolf/v1/books/B1/pages/3?convert=jpeg&retry=2", PageImages.Url("B1", 3, "image/jxl", 2));
        Assert.Equal("api/stripwolf/v1/books/a%2Fb/pages/1", PageImages.Url("a/b", 1, ""));
    }

    [Fact]
    public void VersionedUrlsCarryTheBooksPageVersion()
    {
        var book = new StripWolf.Server.Contracts.Komga.BookDto { LastModified = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), SizeBytes = 4096 };
        var version = PageImages.Version(book);

        // the server's PageService.PageVersion: lastModified in Unix seconds and the size, in hex
        Assert.Equal($"{new DateTimeOffset(book.LastModified).ToUnixTimeSeconds():x}-1000", version);
        Assert.Equal(version, StripWolf.Server.Web.Reading.PageService.PageVersion(new StripWolf.Server.Application.Persistence.BookFileInfo(
            "B1", "S1", "L1", "Book", "/b.cbz", 4096, DateTime.UtcNow, "", "READY", "", 1, false, LastModified: book.LastModified)));
        Assert.Equal($"api/stripwolf/v1/books/B1/pages/3?v={version}", PageImages.Url("B1", 3, "image/jpeg", version: version));
        Assert.Equal($"api/stripwolf/v1/books/B1/pages/3?v={version}&convert=jpeg&retry=1", PageImages.Url("B1", 3, "image/tiff", 1, version));
        Assert.Equal($"api/stripwolf/v1/books/B1/pages/3/thumbnail?v={version}", PageImages.ThumbnailUrl("B1", 3, version));
    }
}

public class SafeLinksTests
{
    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("http://example.com", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,hi", false)]
    [InlineData("//evil.example", false)]
    [InlineData("/relative", false)]
    [InlineData("", false)]
    public void OnlyHttpAndHttps(string url, bool ok) => Assert.Equal(ok, SafeLinks.TryGet(url, out _));
}

public class AlphabetTests
{
    [Fact]
    public void OffsetsSumTheGroupsBefore()
    {
        var groups = new List<(string, int)> { ("1", 2), ("a", 10), ("b", 5), ("é", 1), ("m", 7) };
        Assert.Equal(0, Alphabet.OffsetOf(groups, '#'));
        Assert.Equal(2, Alphabet.OffsetOf(groups, 'A'));
        Assert.Equal(18, Alphabet.OffsetOf(groups, 'M'));
        Assert.Equal('#', Alphabet.LetterOf("é"));
        Assert.Equal('Q', Alphabet.LetterOf("q"));
    }
}

public class PasswordStrengthTests
{
    [Theory]
    [InlineData("", 0)]
    [InlineData("short", 0)]
    [InlineData("aaaaaaaa", 1)]
    [InlineData("abcdefgh", 1)]
    [InlineData("Abcdefg1", 2)]
    [InlineData("Correct-Horse-Battery-42", 4)]
    public void Scores(string password, int expected) => Assert.Equal(expected, PasswordStrength.Score(password));

    [Theory]
    [InlineData("me@example.com", true)]
    [InlineData("me@", false)]
    [InlineData("@example.com", false)]
    [InlineData("no at", false)]
    public void Emails(string email, bool ok) => Assert.Equal(ok, PasswordStrength.LooksLikeEmail(email));
}

public class EditFieldTests
{
    [Fact]
    public void EditingLocksAndReportsTheChange()
    {
        var field = new EditField("Old", false);
        Assert.False(field.Changed);
        Assert.Null(field.LockPatch);
        field.Value = "New";
        Assert.True(field.Changed);
        Assert.True(field.Lock);
        Assert.True(field.LockPatch);
    }

    [Fact]
    public void WhitespaceOnlyDifferencesAreNoChange()
    {
        var field = new EditField("a\nb", true) { Value = "a  \r\nb\n" };
        Assert.False(field.Changed);
    }

    [Fact]
    public void PairsSplitOnTheFirstBar()
    {
        var field = new EditField("", false) { Value = "Site | https://x.example/a|b\nhttps://y.example\n\n" };
        Assert.Equal([("Site", "https://x.example/a|b"), ("", "https://y.example")], field.Pairs);
    }

}

/// <summary>ComicInfo in the reader: declared double pages, skipped pages, bookmarks, thumbnail labels</summary>
public class ComicInfoReaderTests
{
    private static List<PageSize> Portrait(int count) => Enumerable.Repeat(new PageSize(1200, 1800), count).ToList();

    private static List<PageSize> Typed(params (int W, int H, bool Double, string? Type)[] pages) => ReaderPages.Layout(pages.ToList(), skipAds: false);

    [Fact]
    public void Declared_double_pages_are_spreads_before_the_size_guess()
    {
        // page 3 is portrait but declared a double page; page 6 is landscape without a declaration (the guess still applies)
        var pages = Typed((1200, 1800, false, null), (1200, 1800, false, null), (1200, 1800, true, null), (1200, 1800, false, null),
            (1200, 1800, false, null), (2400, 1800, false, null), (1200, 1800, false, null));
        Assert.True(pages[2].IsSpread);
        Assert.False(pages[2].IsWide);
        Assert.True(pages[5].IsSpread);
        var spreads = Spreads.Build(pages, doublePage: true, coverAlone: true);
        Assert.Equal([[1], [2], [3], [4, 5], [6], [7]], spreads);
        // single mode is unaffected
        Assert.Equal(7, Spreads.Build(pages, doublePage: false, coverAlone: true).Count);
    }

    [Fact]
    public void Deleted_pages_are_always_skipped_and_ads_on_request()
    {
        (int, int, bool, string?)[] input =
        [
            (1, 1, false, "FrontCover"), (1, 1, false, "Story"), (1, 1, false, "Deleted"), (1, 1, false, "Story Advertisement"),
            (1, 1, false, "advertisement"), (1, 1, false, "Story"), (1, 1, false, "BackCover"),
        ];
        var withAds = ReaderPages.Layout(input, skipAds: false);
        Assert.Equal([1, 2, 4, 5, 6, 7], Spreads.Build(withAds, false, true).Select(s => s[0]));
        var noAds = ReaderPages.Layout(input, skipAds: true);
        Assert.Equal([1, 2, 6, 7], Spreads.Build(noAds, false, true).Select(s => s[0]));
        // double mode pairs across skipped pages, the first shown page alone
        Assert.Equal([[1], [2, 6], [7]], Spreads.Build(noAds, doublePage: true, coverAlone: true));

        // a skipped page maps to the next shown one; past the end to the last spread
        var spreads = Spreads.Build(noAds, false, true);
        Assert.Equal(2, Spreads.IndexOf(spreads, 3));
        Assert.Equal(2, Spreads.IndexOf(spreads, 5));
        Assert.Equal(3, Spreads.IndexOf(spreads, 99));
        Assert.Equal([6, 7, 1], Spreads.PreloadPages(spreads, 1, 7));
    }

    [Fact]
    public void Pages_the_server_says_to_skip_are_skipped_but_never_all()
    {
        (int, int, bool, string?, bool)[] input = [(1, 1, false, null, true), (1, 1, false, "Story", false), (1, 1, false, null, false), (1, 1, false, null, true)];
        Assert.Equal([2, 3], Spreads.Build(ReaderPages.Layout(input, skipAds: false), false, true).Select(s => s[0]));

        (int, int, bool, string?, bool)[] all = [(1, 1, false, null, true), (1, 1, false, "Deleted", true)];
        Assert.Equal([1, 2], Spreads.Build(ReaderPages.Layout(all, skipAds: false), false, true).Select(s => s[0]));
    }

    [Fact]
    public void A_book_of_only_skipped_pages_stays_readable()
    {
        var pages = ReaderPages.Layout([(1, 1, false, "Deleted"), (1, 1, false, "Deleted")], skipAds: true);
        Assert.All(pages, page => Assert.False(page.Hidden));
        Assert.Equal(2, Spreads.Build(pages, false, true).Count);
    }

    [Fact]
    public void Bookmarks_are_listed_in_page_order_and_lead_to_their_page()
    {
        var bookmarks = ReaderPages.Bookmarks([(9, "Chapter Two "), (1, null), (3, "Chapter One"), (5, "  ")]);
        Assert.Equal([new ReaderBookmark(3, "Chapter One"), new ReaderBookmark(9, "Chapter Two")], bookmarks);

        var spreads = Spreads.Build(Portrait(10), doublePage: true, coverAlone: true);
        Assert.Equal([2, 3], spreads[Spreads.IndexOf(spreads, bookmarks[0].Page)]);
        Assert.Equal([8, 9], spreads[Spreads.IndexOf(spreads, bookmarks[1].Page)]);

        Assert.Equal(0, ReaderPages.SliderPosition(1, 10));
        Assert.Equal(1, ReaderPages.SliderPosition(10, 10));
        Assert.Equal(0.5, ReaderPages.SliderPosition(6, 11));
        Assert.Equal(0, ReaderPages.SliderPosition(1, 1));
        Assert.Equal(ReaderAction.Bookmarks, ReaderInput.Key("b", false, ReaderDirection.LeftToRight));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Story", null)]
    [InlineData("Story Advertisement", "Advertisement")]
    [InlineData("FrontCover", "FrontCover")]
    [InlineData("Letters Editorial", "Letters")]
    public void Thumbnails_are_labelled_with_the_first_non_story_type(string? types, string? label) => Assert.Equal(label, ReaderPages.LabelType(types));

    [Fact]
    public void Skip_ads_is_off_by_default_and_kept_by_normalization()
    {
        Assert.False(new ReaderSettings().SkipAds);
        Assert.True((new ReaderSettings { SkipAds = true }).Normalized().SkipAds);
    }
}

public class ReaderPanelsTests
{
    [Fact]
    public void Only_reviewed_pages_with_usable_panels_are_read_panel_by_panel()
    {
        var book = new StripWolf.Server.Contracts.StripWolf.BookPanelsDto("b",
        [
            new(1, "ACBF", true, [new(0, 0, 1, 0.5, null), new(0, 0.5, 1, 0.5, null)]),
            new(2, "DETECTED", false, [new(0, 0, 1, 1, null)]),
            new(3, "EDITED", true, [new(0, 0, 0, 1, null)]),
        ]);
        var usable = ReaderPanels.Usable(book);
        Assert.Equal([1], usable.Keys);
        Assert.Equal(2, usable[1].Count);
        Assert.Empty(ReaderPanels.Usable(null));
    }

    [Theory]
    [InlineData(0, 3, 1)]
    [InlineData(1, 3, 2)]
    [InlineData(2, 3, null)]
    [InlineData(0, 0, null)]
    public void Next_panel_or_the_next_page(int index, int count, int? expected) => Assert.Equal(expected, ReaderPanels.Next(index, count));

    [Theory]
    [InlineData(2, 3, 1)]
    [InlineData(0, 3, null)]
    [InlineData(5, 3, 2)]
    [InlineData(1, 0, null)]
    public void Previous_panel_or_the_previous_page(int index, int count, int? expected) => Assert.Equal(expected, ReaderPanels.Previous(index, count));
}
