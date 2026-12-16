using Microsoft.AspNetCore.Components;
using StripWolf.Server.Client.Services;

namespace StripWolf.Server.Tests.Client;

public class NavHistoryTests
{
    private sealed class TestNav : NavigationManager
    {
        public TestNav(string path) => Initialize("http://app.test/", "http://app.test/" + path);

        protected override void NavigateToCore(string uri, bool forceLoad)
        {
            Uri = ToAbsoluteUri(uri).ToString();
            NotifyLocationChanged(false);
        }
    }

    [Fact]
    public void SeriesOpenedDirectlyHasItsLibraryAsParent()
    {
        var nav = new TestNav("series/7");
        using var history = new NavHistory(nav);
        history.SetParent("series/7", "libraries/2");

        Assert.False(history.CanGoBack);
        Assert.Equal("libraries/2", history.Parent);
    }

    [Fact]
    public void ParentHoldsOnlyOnItsOwnPage()
    {
        var nav = new TestNav("series/7");
        using var history = new NavHistory(nav);
        history.SetParent("series/7", "libraries/2");
        nav.NavigateTo("book/12");

        Assert.Null(history.Parent);
        Assert.True(history.CanGoBack);

        nav.NavigateTo("series/7?sort=number");
        Assert.Equal("libraries/2", history.Parent); // the same page with another query
    }

    [Fact]
    public void SettingParentTellsListeners()
    {
        var nav = new TestNav("book/12");
        using var history = new NavHistory(nav);
        var told = 0;
        history.ParentChanged += () => told++;

        history.SetParent("book/12", "series/7");

        Assert.Equal(1, told);
        Assert.Equal("series/7", history.Parent);
    }
}
