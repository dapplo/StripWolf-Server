using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

public class VisitedPagesTests
{
    private static bool IsBook12(string path) => VisitedPages.PathOf(path) is "book/12" or "book/12/read";

    [Fact]
    public void BookOpenedFromHomeGoesBackHome()
    {
        var pages = new VisitedPages();
        pages.Arrive("");
        pages.Arrive("book/12");

        Assert.Equal("", pages.Previous(IsBook12));
    }

    [Fact]
    public void ReaderAndBookItselfAreSkipped()
    {
        var pages = new VisitedPages();
        pages.Arrive("search?q=wolf");
        pages.Arrive("book/12");
        pages.Arrive("book/12/read?page=1");
        pages.Arrive("book/12/read?page=2"); // the reader replaces its URL per page
        pages.Arrive("book/12"); // the reader's exit opens the book page again

        Assert.Equal("search?q=wolf", pages.Previous(IsBook12));
    }

    [Fact]
    public void BrowserBackDropsTheCurrentPage()
    {
        var pages = new VisitedPages();
        pages.Arrive("");
        pages.Arrive("series/3");
        pages.Arrive("book/12");
        pages.Arrive("series/3"); // back

        Assert.Equal(["", "series/3"], pages.Pages);
    }

    [Fact]
    public void BookOpenedDirectlyHasNoPreviousPage()
    {
        var pages = new VisitedPages();
        pages.Arrive("book/12?readlist=4");

        Assert.Null(pages.Previous(IsBook12));
    }

    [Fact]
    public void FragmentsAndRepeatsAreNotNewPages()
    {
        var pages = new VisitedPages();
        pages.Arrive("series/3");
        pages.Arrive("series/3#top");
        pages.Arrive("series/3");

        Assert.Equal(["series/3"], pages.Pages);
    }

    [Fact]
    public void NewQueryOnTheSamePageUpdatesIt()
    {
        var pages = new VisitedPages();
        pages.Arrive("");
        pages.Arrive("books/search?q=a");
        pages.Arrive("books/search?q=ab");
        pages.Arrive("book/12");

        Assert.Equal("books/search?q=ab", pages.Previous(IsBook12));
        Assert.Equal(["", "books/search?q=ab", "book/12"], pages.Pages);
    }

    [Fact]
    public void BackToAListIsACameBack()
    {
        var pages = new VisitedPages();
        pages.Arrive("libraries/1");
        pages.Arrive("series/3");
        pages.Arrive("libraries/1"); // back

        Assert.True(pages.CameBack);
    }

    [Fact]
    public void AnotherFilterAfterComingBackIsNoLongerACameBack()
    {
        var pages = new VisitedPages();
        pages.Arrive("libraries/1");
        pages.Arrive("series/3");
        pages.Arrive("libraries/1"); // back
        pages.Arrive("libraries/1#top"); // a jump inside the page changes nothing
        Assert.True(pages.CameBack);

        pages.Arrive("libraries/1?sort=year");
        Assert.False(pages.CameBack);
    }

    [Fact]
    public void ListIsBounded()
    {
        var pages = new VisitedPages();
        for (var i = 0; i < VisitedPages.MaxEntries + 10; i++)
        {
            pages.Arrive($"book/{i}");
        }

        Assert.Equal(VisitedPages.MaxEntries, pages.Pages.Count);
        Assert.Equal("book/10", pages.Pages[0]);
    }

    [Fact]
    public void CameBackOnlyWhenReturningToThePageBefore()
    {
        var pages = new VisitedPages();
        pages.Arrive("series/3");
        Assert.False(pages.CameBack);
        pages.Arrive("book/12");
        Assert.False(pages.CameBack);
        pages.Arrive("series/3"); // the back button or the book page's back link
        Assert.True(pages.CameBack);
        pages.Arrive("series/3?tab=2"); // the same page with another query keeps it
        Assert.True(pages.CameBack);
        pages.Arrive("book/13");
        Assert.False(pages.CameBack);
    }
}
