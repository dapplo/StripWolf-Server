using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Tests.Client;

/// <summary>The wording of a library's "Statistics" page</summary>
public class LibraryDetailsViewTests
{
    private static readonly NumberSummaryDto None = new(0, 0, 0, 0, 0, 0);

    private static FormatStatsDto Format(string extension, params (string Name, long Count)[] contents) =>
        new(extension, None, None, contents.Select(c => new NamedCountDto(c.Name, c.Count)).ToList());

    [Fact]
    public void Files_whose_content_differs_from_their_extension_are_named()
    {
        Assert.Null(LibraryDetailsView.Really(Format("cbz", ("CBZ", 10))));
        // .zip and .rar are comic archives under another name
        Assert.Null(LibraryDetailsView.Really(Format("zip", ("CBZ", 2))));
        Assert.Null(LibraryDetailsView.Really(Format("rar", ("CBR", 2))));
        // not analyzed yet: the extension itself
        Assert.Null(LibraryDetailsView.Really(Format("cbr", ("CBR", 3))));
        Assert.Equal("4 really CBZ, 1 really PDF", LibraryDetailsView.Really(Format("cbr", ("CBR", 30), ("CBZ", 4), ("PDF", 1))));
    }

    [Fact]
    public void Ranges_are_said_in_words()
    {
        Assert.Equal("under 10 MB", LibraryDetailsView.SizeRange(new RangeCountDto(0, 10L * 1024 * 1024, 3)));
        Assert.Equal("10 MB to 25 MB", LibraryDetailsView.SizeRange(new RangeCountDto(10L * 1024 * 1024, 25L * 1024 * 1024, 3)));
        Assert.Equal("500 MB and more", LibraryDetailsView.SizeRange(new RangeCountDto(500L * 1024 * 1024, null, 3)));
        // a page range names its last count included
        Assert.Equal("1 to 24", LibraryDetailsView.CountRange(new RangeCountDto(1, 25, 3)));
        Assert.Equal("500 and more", LibraryDetailsView.CountRange(new RangeCountDto(500, null, 3)));
    }

    [Fact]
    public void Shares_and_bars_show_small_parts()
    {
        Assert.Equal("0 %", LibraryDetailsView.Share(0, 10));
        Assert.Equal("< 1 %", LibraryDetailsView.Share(1, 1000));
        Assert.Equal("25 %", LibraryDetailsView.Share(1, 4));
        Assert.Equal(0, LibraryDetailsView.BarValue(0, 10));
        Assert.Equal(15, LibraryDetailsView.BarValue(1, 1000));
        Assert.Equal(10, LibraryDetailsView.BarValue(10, 10));
    }

    [Fact]
    public void Summaries_name_smallest_median_average_and_largest()
    {
        var pages = new NumberSummaryDto(4, 130, 1, 80, 32.5, 24.5);
        Assert.Equal("Smallest 1 · median 24.5 · average 32.5 · largest 80", LibraryDetailsView.CountSummary(pages));
        var sizes = new NumberSummaryDto(2, 3 * 1024 * 1024, 1024 * 1024, 2 * 1024 * 1024, 1.5 * 1024 * 1024, 1.5 * 1024 * 1024);
        Assert.Equal("Smallest 1 MB · median 1.5 MB · average 1.5 MB · largest 2 MB", LibraryDetailsView.SizeSummary(sizes));
        Assert.Equal("JPEG", LibraryDetailsView.ImageType("image/jpeg"));
        Assert.Equal("1,988 × 3,057", LibraryDetailsView.Dimensions(1988.2, 3056.6));
        Assert.Equal("(no extension)", LibraryDetailsView.Extension(""));
        Assert.Equal(".cbz", LibraryDetailsView.Extension("cbz"));
        Assert.Equal("3 pages", LibraryDetailsView.Pages(3));
    }
}
