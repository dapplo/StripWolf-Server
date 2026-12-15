using StripWolf.Server.Client.Services;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Tests.Client;

public class DocumentTextTests
{
    [Theory]
    [InlineData("DIVINA", null, "Comic archive")]
    [InlineData("PDF", "COMIC", "PDF (comic)")]
    [InlineData("PDF", "TEXT", "PDF (text)")]
    [InlineData("PDF", null, "PDF")]
    [InlineData("EPUB", "COMIC", "EPUB (comic)")]
    [InlineData("EPUB", "TEXT", "Book (text)")]
    [InlineData("", null, "application/x-unknown")]
    public void Formats_name_the_content_kind(string profile, string? kind, string expected) =>
        Assert.Equal(expected, Text.FormatName(new MediaDto { MediaProfile = profile, ContentKind = kind, MediaType = "application/x-unknown" }));

    [Fact]
    public void Conversion_progress_counts_pages()
    {
        Assert.Equal("Converting to CBZ: 3 of 12 pages…", Text.Converting(3, 12));
        Assert.Equal("Converting to CBZ…", Text.Converting(0, 0));
        Assert.Equal("api/stripwolf/v1/books/a%2Fb/file?rendition=cbz", ApiClient.CbzUrl("a/b"));
    }
}
