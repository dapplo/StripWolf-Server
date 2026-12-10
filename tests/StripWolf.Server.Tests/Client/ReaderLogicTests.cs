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
        Assert.Equal("api/v1/books/B1/pages/3", PageImages.Url("B1", 3, "image/jpeg"));
        Assert.Equal("api/v1/books/B1/pages/3?convert=jpeg", PageImages.Url("B1", 3, "image/tiff"));
        Assert.Equal("api/v1/books/B1/pages/3?convert=jpeg&retry=2", PageImages.Url("B1", 3, "image/jxl", 2));
        Assert.Equal("api/v1/books/a%2Fb/pages/1", PageImages.Url("a/b", 1, ""));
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
