using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Formats.Metadata;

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
}
