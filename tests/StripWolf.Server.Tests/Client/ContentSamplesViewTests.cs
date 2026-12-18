using StripWolf.Server.Client.Logic;
using StripWolf.Server.Client.Services;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Tests.Client;

/// <summary>Why a PDF needs a look, in words, on the ignored files list</summary>
public class ContentSamplesViewTests
{
    [Theory]
    [InlineData(10, 8)]
    [InlineData(5, 4)]
    [InlineData(3, 3)]
    [InlineData(1, 1)]
    public void A_comic_needs_four_of_five_comic_pages(int sampled, int needed)
    {
        Assert.Equal(needed, ContentSamplesView.ComicPagesNeeded(sampled));
    }

    [Theory]
    [InlineData(10, 5, 2)]
    [InlineData(3, 2, 0)]
    public void A_text_book_needs_half_text_pages_and_few_comic_pages(int sampled, int textPages, int mostComic)
    {
        Assert.Equal((textPages, mostComic), ContentSamplesView.TextBookNeeds(sampled));
    }

    [Fact]
    public void Each_page_says_what_kept_it_from_being_a_comic_page()
    {
        // Robin's shop-bought comics: a cover with its title as text, balloons lettered as text over the art
        var cover = new ContentSampleDto(1, "UNKNOWN", 100, false, 98);
        var page = new ContentSampleDto(3, "COMIC", 100, false, 0);
        var lettered = new ContentSampleDto(13, "TEXT", 100, false, 521);
        var spread = new ContentSampleDto(10, "UNKNOWN", 67, false, 0);
        var fitted = new ContentSampleDto(4, "COMIC", 77, true, 0);

        Assert.Equal("98 characters of text on a full-page picture", ContentSamplesView.Describe(cover));
        Assert.Equal("pictures cover 100 %", ContentSamplesView.Describe(page));
        Assert.Equal("521 characters of text on a full-page picture", ContentSamplesView.Describe(lettered));
        Assert.Equal("pictures cover only 67 %, 0 characters of text", ContentSamplesView.Describe(spread));
        Assert.Equal("pictures cover 77 %", ContentSamplesView.Describe(fitted));
        Assert.Equal((2, 1, 2), ContentSamplesView.Count([cover, page, lettered, spread, fitted]));
        Assert.True(ContentSamplesView.LetteringLikely([cover, page]));
        Assert.False(ContentSamplesView.LetteringLikely([page, spread]));
    }

    [Fact]
    public void The_summary_counts_the_pages()
    {
        Assert.Equal("Looked at 10 pages: 5 comic, 3 text, 2 unclear.", Text.SamplesSummary(10, 5, 3, 2));
        Assert.Equal("A comic needs 8 comic pages.", Text.SamplesComicNeeds(8));
    }
}
