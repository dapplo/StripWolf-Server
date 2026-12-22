using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

public class LoadedPagesTests
{
    [Fact]
    public void RemembersHowManyItemsTheListDidNotShow()
    {
        var loaded = new LoadedPages();
        loaded.Remember("browse:1?letter=W", 2, 1, 14);
        Assert.Equal(new LoadedPages.Range(2, 1, 14), loaded.Recall("browse:1?letter=W"));
    }

    [Fact]
    public void RemembersTheLatestPagesPerList()
    {
        var loaded = new LoadedPages();
        loaded.Remember("browse:1?", 0, 1);
        loaded.Remember("browse:1?", 0, 4);
        loaded.Remember("browse:1?sort=year", 2, 3);

        Assert.Equal(new LoadedPages.Range(0, 4), loaded.Recall("browse:1?"));
        Assert.Equal(new LoadedPages.Range(2, 3), loaded.Recall("browse:1?sort=year"));
        Assert.Null(loaded.Recall("browse:2?"));
    }

    [Fact]
    public void EmptyListIsForgotten()
    {
        var loaded = new LoadedPages();
        loaded.Remember("browse:1?", 0, 3);
        loaded.Remember("browse:1?", 0, 0);

        Assert.Null(loaded.Recall("browse:1?"));
    }

    [Fact]
    public void OldestListsAreForgotten()
    {
        var loaded = new LoadedPages();
        for (var i = 0; i <= LoadedPages.MaxEntries; i++)
        {
            loaded.Remember($"list{i}", 0, 2);
        }
        loaded.Remember("list1", 0, 5); // used again: now the newest

        Assert.Null(loaded.Recall("list0"));
        Assert.Equal(new LoadedPages.Range(0, 5), loaded.Recall("list1"));
        Assert.NotNull(loaded.Recall($"list{LoadedPages.MaxEntries}"));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(60, 1)]
    [InlineData(61, 2)]
    [InlineData(180, 3)]
    public void PagesForCountsAPartialLastPage(int items, int pages) => Assert.Equal(pages, LoadedPages.PagesFor(items, 60));
}
