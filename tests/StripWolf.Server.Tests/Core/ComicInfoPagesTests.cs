using System.Text;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Domain.Metadata;
using StripWolf.Server.Files.Metadata;

namespace StripWolf.Server.Tests.Core;

public class ComicInfoPagesTests
{
    private static ComicInfo Info(string pages) => ComicInfoParser.Parse(Encoding.UTF8.GetBytes($"<ComicInfo><Pages>{pages}</Pages></ComicInfo>"))!;

    [Theory]
    [InlineData("FrontCover", "FrontCover")]
    [InlineData("frontcover", "FrontCover")]
    [InlineData("Story Advertisement", "Story Advertisement")]
    [InlineData("  letters,EDITORIAL  letters ", "Letters Editorial")]
    [InlineData("Story Banana", "Story")]
    [InlineData("Banana", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Page_types_are_normalized(string? value, string? expected) => Assert.Equal(expected, ComicPageTypes.Normalize(value));

    [Fact]
    public void Every_type_name_matches_the_contracts_list() => Assert.Equal(PageTypeNames.All, ComicPageTypes.All);

    [Fact]
    public void A_huge_type_value_normalizes_to_a_short_one()
    {
        var value = string.Join(' ', Enumerable.Repeat("Story Deleted Bogus", 10_000));
        Assert.Equal("Story Deleted", ComicPageTypes.Normalize(value));
    }

    [Fact]
    public void Maps_images_to_pages_and_ignores_bad_indexes()
    {
        var info = Info("""
            <Page Image="1" Type="FrontCover" Bookmark=" Start " />
            <Page Image="1" Type="Deleted" Bookmark="duplicate" />
            <Page Image="3" DoublePage="True" ImageWidth="1600" ImageHeight="1200" />
            <Page Image="4" Type="Story" />
            <Page Image="-1" Type="Story" />
            <Page Type="Story" />
            <Page Image="0" Type="InnerCover Story" ImageWidth="0" ImageHeight="200000" />
            """);

        var pages = ComicInfoPages.Map(4, info);

        Assert.Equal(4, pages.Length);
        Assert.Equal(new ComicInfoPageData("InnerCover Story", false, null, null, null), pages[0]);
        Assert.Equal(new ComicInfoPageData("FrontCover", false, "Start", null, null), pages[1]);
        Assert.True(pages[2].IsEmpty);
        Assert.Equal(new ComicInfoPageData(null, true, null, 1600, 1200), pages[3]);
        Assert.Equal(2, ComicInfoPages.CoverPage(pages.Select(p => p.Type).ToList()));
    }

    [Fact]
    public void Without_info_or_front_cover_the_first_image_is_the_cover()
    {
        Assert.All(ComicInfoPages.Map(3, null), page => Assert.True(page.IsEmpty));
        Assert.Empty(ComicInfoPages.Map(0, Info("<Page Image=\"0\" Type=\"FrontCover\" />")));
        Assert.Equal(1, ComicInfoPages.CoverPage([null, "Story", "BackCover"]));
        Assert.Equal(1, ComicInfoPages.CoverPage([]));
        Assert.Equal(3, ComicInfoPages.CoverPage(["InnerCover", null, "Story FrontCover"]));
    }

    [Fact]
    public void Many_pages_map_in_linear_time()
    {
        var xml = string.Concat(Enumerable.Range(0, ComicInfoParser.MaxPages + 50).Select(i => $"<Page Image=\"{i % 500}\" Type=\"Story\" />"));
        var info = Info(xml);
        Assert.Equal(ComicInfoParser.MaxPages, info.Pages.Count);
        var pages = ComicInfoPages.Map(500, info);
        Assert.All(pages, page => Assert.Equal("Story", page.Type));
    }
}
