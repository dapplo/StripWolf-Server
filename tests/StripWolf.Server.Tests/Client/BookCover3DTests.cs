using System.Globalization;
using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

/// <summary>The thickness of the book page's 3D book (<see cref="BookCover3D"/>)</summary>
public class BookCover3DTests
{
    [Fact]
    public void More_pages_make_a_thicker_book_within_the_limits()
    {
        Assert.True(BookCover3D.Depth(48) < BookCover3D.Depth(200));
        Assert.Equal(BookCover3D.MinDepth, BookCover3D.Depth(1));
        Assert.Equal(BookCover3D.MaxDepth, BookCover3D.Depth(5000));
    }

    [Fact]
    public void A_book_without_a_page_count_is_as_thick_as_an_album()
    {
        Assert.Equal(BookCover3D.Depth(BookCover3D.UnknownPages), BookCover3D.Depth(0));
    }

    [Fact]
    public void Every_depth_class_is_in_the_stylesheet()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "StripWolf.Server.slnx")))
        {
            folder = folder.Parent;
        }
        Assert.NotNull(folder);
        var css = File.ReadAllText(Path.Combine(folder.FullName, "src", "StripWolf.Server.Client", "wwwroot", "css", "app.css"));
        foreach (var pages in new[] { 0, 1, 10, 48, 100, 200, 333, 400, 5000 })
        {
            var name = BookCover3D.DepthClass(pages);
            var thousandths = int.Parse(name["book-depth-".Length..], CultureInfo.InvariantCulture);
            Assert.Contains($".{name} {{ --book-depth: .{thousandths:000}; }}", css);
        }
        Assert.Equal("book-depth-25", BookCover3D.DepthClass(48));
    }
}
