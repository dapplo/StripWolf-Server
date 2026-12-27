using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.StripWolf;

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
    [InlineData("e", false, ReaderDirection.LeftToRight, ReaderAction.EditPage)]
    [InlineData("t", false, ReaderDirection.LeftToRight, ReaderAction.ToggleWhiteBorders)]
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
    public void ABooksOwnDirectionWinsOverItsSeries()
    {
        var defaults = new ReaderSettings();
        var seriesOwn = new ReaderSettings { Direction = ReaderDirection.RightToLeft, Fit = ReaderFit.Width };
        // no direction of its own: the series' settings, else the series' direction
        Assert.Equal(seriesOwn, ReaderSettings.ForBook(seriesOwn, defaults, "RIGHT_TO_LEFT", "", null, true));
        Assert.Equal(ReaderDirection.RightToLeft, ReaderSettings.ForBook(null, defaults, "RIGHT_TO_LEFT", "", null, true).Direction);
        // its own direction, keeping the series' other settings
        var own = ReaderSettings.ForBook(seriesOwn, defaults, "RIGHT_TO_LEFT", "LEFT_TO_RIGHT", null, true);
        Assert.Equal((ReaderDirection.LeftToRight, ReaderFit.Width), (own.Direction, own.Fit));
        // a direction picked in the reader for this book wins
        Assert.Equal(ReaderDirection.Vertical, ReaderSettings.ForBook(seriesOwn, defaults, "RIGHT_TO_LEFT", "LEFT_TO_RIGHT", ReaderDirection.Vertical, true).Direction);
        // the user's option also flips a book that is right to left
        Assert.Equal(ReaderDirection.LeftToRight, ReaderSettings.ForBook(null, defaults, "", "RIGHT_TO_LEFT", null, false).Direction);
    }

    [Fact]
    public void RightToLeftSeriesOpenLeftToRightWhenTheUserTurnedItOff()
    {
        var defaults = new ReaderSettings { Mode = ReaderMode.Double };
        var settings = ReaderSettings.ForSeries(defaults, "RIGHT_TO_LEFT", followRightToLeft: false);
        Assert.Equal(ReaderDirection.LeftToRight, settings.Direction);
        Assert.Equal(ReaderMode.Double, settings.Mode);
        Assert.Equal(ReaderDirection.Vertical, ReaderSettings.ForSeries(defaults, "VERTICAL", followRightToLeft: false).Direction);
    }

    [Fact]
    public void InvalidStoredValuesAreNormalized()
    {
        var broken = new ReaderSettings { Mode = (ReaderMode)42, Fit = (ReaderFit)(-1) }.Normalized();
        Assert.Equal(ReaderMode.Single, broken.Mode);
        Assert.Equal(ReaderFit.Screen, broken.Fit);
    }
}

public class ReaderLinksTests
{
    [Fact]
    public void TheReaderKeepsTheReadList()
    {
        Assert.Equal("book/B1/read?page=7", ReaderLinks.Read("B1", 7, null));
        Assert.Equal("book/B1/read?page=7&readlist=R%2F1", ReaderLinks.Read("B1", 7, "R/1"));
    }

    [Fact]
    public void TheEditorKnowsThePageToGoBackTo()
    {
        Assert.Equal("book/B1/panels?page=9", ReaderLinks.Edit("B1", 9, null, null));
        Assert.Equal("book/B1/panels?page=9&reading=7&readlist=R1", ReaderLinks.Edit("B1", 9, 7, "R1"));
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
    [Theory]
    [InlineData("q", 'Q')]
    [InlineData("é", 'E')]
    [InlineData("æ", 'A')]
    [InlineData("1", '#')]
    [InlineData("進", '#')]
    [InlineData("", '#')]
    public void LetterOfAGroup(string group, char letter) => Assert.Equal(letter, Alphabet.LetterOf(group));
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

public class LinkLinesTests
{
    [Fact]
    public void LinksSurviveTheEditorsText()
    {
        (string, string)[] links = [("Metron", "https://metron.cloud/issue/1/"), ("A | B", "https://x.example/a|b")];
        Assert.Equal(links, LinkLines.Split(LinkLines.Join(links)));
        Assert.Equal([("", "https://y.example")], LinkLines.Split("https://y.example\n\n"));
    }

    [Theory]
    [InlineData("https://www.comics.org/issue/1/", "Grand Comics Database")]
    [InlineData("https://d-nb.info/123", "Deutsche Nationalbibliothek")]
    [InlineData("https://books.google.de/books?id=1", "Google Books")]
    [InlineData("https://www.example.org/x", "example.org")]
    [InlineData("javascript:alert(1)", "")]
    [InlineData("", "")]
    public void AnAddressNamesItsService(string url, string name) => Assert.Equal(name, LinkLines.NameOf(url));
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
    public void Own_bookmarks_stay_in_page_order_one_per_page()
    {
        static PageBookmarkDto At(int page, string note = "") => new(page, note, default, default);
        var bookmarks = OwnBookmarks.With(OwnBookmarks.With(OwnBookmarks.With([], At(9)), At(3)), At(9, "x"));
        Assert.Equal([At(3), At(9, "x")], bookmarks);
        Assert.Equal(9, OwnBookmarks.OnScreen(bookmarks, [8, 9]));
        Assert.Null(OwnBookmarks.OnScreen(bookmarks, [4, 5]));
        Assert.Equal([At(3)], OwnBookmarks.Without(bookmarks, 9));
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
        Assert.Equal(ReaderAction.ToggleBookmark, ReaderInput.Key("B", true, ReaderDirection.LeftToRight));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Story", null)]
    [InlineData("Story Advertisement", "Advertisement")]
    [InlineData("FrontCover", "FrontCover")]
    [InlineData("Letters Editorial", "Letters")]
    public void Thumbnails_are_labelled_with_the_first_non_story_type(string? types, string? label) => Assert.Equal(label, ReaderPages.LabelType(types));
}

public class ReaderPanelsTests
{
    [Fact]
    public void Only_reviewed_pages_with_usable_panels_are_read_panel_by_panel()
    {
        var book = new BookPanelsDto("b",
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

public class PanelEditingTests
{
    private static PanelDto Box(double x, double y, double w, double h) => new(x, y, w, h, null);

    [Fact]
    public void Rows_are_read_top_down_and_left_to_right_or_right_to_left()
    {
        IReadOnlyList<PanelDto> panels = [Box(0.5, 0.55, 0.5, 0.45), Box(0, 0, 0.5, 0.5), Box(0, 0.5, 0.5, 0.5), Box(0.5, 0.02, 0.5, 0.45)];
        Assert.Equal([panels[1], panels[3], panels[2], panels[0]], PanelOps.SortRows(panels, rightToLeft: false));
        Assert.Equal([panels[3], panels[1], panels[0], panels[2]], PanelOps.SortRows(panels, rightToLeft: true));
    }

    [Fact]
    public void Moving_and_removing_the_selected_panel()
    {
        IReadOnlyList<PanelDto> panels = [Box(0, 0, 1, 0.3), Box(0, 0.3, 1, 0.3), Box(0, 0.6, 1, 0.4)];
        var (moved, selected) = PanelOps.Move(panels, 0, 1);
        Assert.Equal([panels[1], panels[0], panels[2]], moved);
        Assert.Equal(1, selected);
        Assert.Same(panels, PanelOps.Move(panels, 2, 1).Panels);
        Assert.Same(panels, PanelOps.Move(panels, -1, 1).Panels);
        Assert.Equal([panels[0], panels[2]], PanelOps.Remove(panels, 1));
        Assert.Same(panels, PanelOps.Remove(panels, 5));
    }

    [Fact]
    public void A_box_becomes_an_outline_of_its_corners_and_back()
    {
        IReadOnlyList<PanelDto> panels = [Box(0.1, 0.2, 0.5, 0.25), Box(0, 0, 1, 1)];
        var outlined = PanelOps.ToggleOutline(panels, 0);
        Assert.Equal([new(0.1, 0.2), new(0.6, 0.2), new(0.6, 0.45), new(0.1, 0.45)], outlined[0].Points!);
        Assert.Equal((0.1, 0.2, 0.5, 0.25), (outlined[0].X, outlined[0].Y, outlined[0].Width, outlined[0].Height));
        Assert.Same(panels[1], outlined[1]);
        Assert.Null(PanelOps.ToggleOutline(outlined, 0)[0].Points);
        Assert.Same(panels, PanelOps.ToggleOutline(panels, 2));
        Assert.Same(panels, PanelOps.ToggleOutline(panels, -1));
    }

    [Fact]
    public void Panels_from_the_browser_are_cleaned()
    {
        var cleaned = PanelOps.Clean([Box(-0.1, 0.123456, 1.5, 0.5), Box(0.2, 0.2, 0.005, 0.5), Box(double.NaN, 0, 1, 1),
            new PanelDto(0, 0, 0.5, 0.5, [new(0, 0), new(1, 1)])]);
        Assert.Equal([Box(0, 0.1235, 1, 0.5), Box(0, 0, 0.5, 0.5)], cleaned);
    }

    [Fact]
    public void A_page_tracks_its_changes_saving_and_undo()
    {
        var pages = PanelEditorPage.ForBook(3, new BookPanelsDto("b", [new PagePanelsDto(2, "ACBF", true, [Box(0, 0, 1, 1)])]));
        Assert.Equal([PanelPageState.None, PanelPageState.Reviewed, PanelPageState.None], pages.Select(page => page.State));
        var page = pages[0];
        Assert.False(page.SetPanels([]));
        Assert.True(page.SetPanels([Box(0, 0, 1, 0.5)]));
        Assert.Equal(PanelPageState.Unreviewed, page.State);
        Assert.True(page.Dirty);
        Assert.True(page.SetReviewed(true));
        page.Saved("EDITED", [Box(0, 0, 1, 0.5)], true);
        Assert.False(page.Dirty);
        Assert.Equal("EDITED", page.Source);
        Assert.True(page.Undo());
        Assert.False(page.Reviewed);
        Assert.True(page.Undo());
        Assert.Empty(page.Panels);
        Assert.False(page.Undo());
        Assert.Equal(1, PanelOps.NextUnreviewed(pages, 3));
        Assert.Equal(3, PanelOps.NextUnreviewed(pages, 2));
    }
}
