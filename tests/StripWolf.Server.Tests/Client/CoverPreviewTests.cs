using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Tests.Client;

/// <summary>The full-size cover on the book page (<see cref="CoverPreview"/>)</summary>
public class CoverPreviewTests
{
    private static PageDto Page(int number, string? type = null) => new() { Number = number, Type = type, MediaType = "image/jpeg" };

    private static ThumbnailBookDto Thumbnail(string id, string type, bool selected) => new(id, "b1", type, selected, "image/jpeg", 1, 300, 450);

    [Fact]
    public void The_cover_page_is_the_first_front_cover_else_page_one()
    {
        Assert.Equal(1, CoverPreview.CoverPage([Page(1), Page(2), Page(3)])!.Number);
        Assert.Equal(2, CoverPreview.CoverPage([Page(1, "InnerCover"), Page(2, "Story frontcover"), Page(3, "FrontCover")])!.Number);
        Assert.Null(CoverPreview.CoverPage([]));
    }

    [Fact]
    public void A_page_the_reader_skips_in_front_of_the_cover_is_not_the_cover()
    {
        var scanner = Page(1) with { Skip = true };
        Assert.Equal(2, CoverPreview.CoverPage([scanner, Page(2), Page(3)])!.Number);
        Assert.Equal(1, CoverPreview.CoverPage([scanner with { Type = "FrontCover" }, Page(2)])!.Number);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Story")]
    [InlineData("InnerCover FrontCover")]
    [InlineData("Story Story FrontCover Deleted")]
    public void The_cover_page_matches_the_server_choice(string? secondType)
    {
        List<PageDto> pages = [Page(1, "Advertisement"), Page(2, secondType), Page(3, "Story")];
        Assert.Equal(ComicInfoPages.CoverPage(pages.Select(page => page.Type).ToList()), CoverPreview.CoverPage(pages)!.Number);
    }

    [Fact]
    public void A_generated_cover_or_none_selected_is_shown_as_its_page()
    {
        Assert.True(CoverPreview.IsPage([]));
        Assert.True(CoverPreview.IsPage([Thumbnail("t1", "GENERATED", true), Thumbnail("t2", "USER_UPLOADED", false)]));
        Assert.Null(CoverPreview.Poster([Thumbnail("t1", "GENERATED", true)]));
    }

    [Fact]
    public void An_uploaded_or_local_poster_is_shown_itself()
    {
        Assert.Equal("t2", CoverPreview.Poster([Thumbnail("t1", "GENERATED", false), Thumbnail("t2", "USER_UPLOADED", true)])!.Id);
        Assert.Equal("t3", CoverPreview.Poster([Thumbnail("t3", "SIDECAR", true)])!.Id);
        Assert.Equal("api/stripwolf/v1/books/a%20b/thumbnails/t%2F2", CoverPreview.PosterUrl("a b", "t/2"));
    }
    [Fact]
    public void The_back_cover_is_the_last_BackCover_page_else_the_last_page_a_reader_shows()
    {
        Assert.Equal(2, CoverPreview.BackPage([Page(1), Page(2, "BackCover"), Page(3), Page(4, "Deleted")], skipAds: true)!.Number);
        Assert.Equal(3, CoverPreview.BackPage([Page(1), Page(2), Page(3), Page(4, "Deleted")], skipAds: true)!.Number);
        Assert.Equal(2, CoverPreview.BackPage([Page(1), Page(2), Page(3, "Deleted"), Page(4) with { Skip = true }], skipAds: true)!.Number);
    }

    [Fact]
    public void An_advertisement_at_the_end_is_the_back_cover_only_for_a_user_who_does_not_skip_them()
    {
        PageDto[] pages = [Page(1), Page(2), Page(3), Page(4, "Advertisement")];
        Assert.Equal(3, CoverPreview.BackPage(pages, skipAds: true)!.Number);
        Assert.Equal(4, CoverPreview.BackPage(pages, skipAds: false)!.Number);
    }

    [Fact]
    public void A_picture_a_scanner_added_is_not_the_back_cover()
    {
        // Robin's Cyann 1: page 138 is the back cover, page 139 an airship
        PageDto[] pages = [Page(1) with { Width = 2560, Height = 3573 }, Page(2) with { Width = 2560, Height = 3636 },
            Page(3) with { Width = 2560, Height = 3585 }, Page(4) with { Width = 1920, Height = 1080 }];
        Assert.Equal(3, CoverPreview.BackPage(pages, skipAds: true)!.Number);
        Assert.Equal(3, CoverPreview.BackPage(pages, skipAds: false)!.Number);
        pages[3] = pages[3] with { Type = "BackCover" };
        Assert.Equal(4, CoverPreview.BackPage(pages, skipAds: true)!.Number);
    }

    [Fact]
    public void There_is_no_back_cover_without_another_page_or_when_the_front_shows_back_and_front()
    {
        Assert.Null(CoverPreview.BackPage([], skipAds: true));
        Assert.Null(CoverPreview.BackPage([Page(1)], skipAds: true));
        Assert.Null(CoverPreview.BackPage([Page(1), Page(2, "Deleted")], skipAds: true));
        Assert.Null(CoverPreview.BackPage([Page(1) with { Width = 4573, Height = 3067 }, Page(2) with { Width = 2118, Height = 3067 }], skipAds: true));
        Assert.Equal(2, CoverPreview.BackPage([Page(1) with { Width = 1920, Height = 2524 }, Page(2)], skipAds: true)!.Number);
    }
}
