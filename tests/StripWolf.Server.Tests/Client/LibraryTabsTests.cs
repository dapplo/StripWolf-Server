using System.Text.RegularExpressions;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Tests.Client;

/// <summary>The Libraries page gathers the pages about the libraries in a few tabs, and their earlier addresses still lead to them</summary>
public class LibraryTabsTests
{
    private static readonly LibraryAttentionDto Counts = new(1, 2, 4, 8, 16, 32, 64, 128, 256, 512);

    [Theory]
    [InlineData(null, LibraryTabs.Overview)]
    [InlineData("", LibraryTabs.Overview)]
    [InlineData("Loose-Books", LibraryTabs.LooseBooks)]
    [InlineData("cleanup", LibraryTabs.Overview)]
    [InlineData("<script>", LibraryTabs.Overview)]
    public void The_address_names_the_view(string? view, string expected) => Assert.Equal(expected, LibraryTabs.Parse(view));

    [Fact]
    public void Every_view_is_in_one_tab_and_its_link_opens_it()
    {
        var views = LibraryTabs.OfLibrary.SelectMany(tab => tab.Views).ToList();
        Assert.Equal(views.Distinct(), views);
        foreach (var view in views)
        {
            Assert.Contains(view, LibraryTabs.Of(view).Views);
            var link = LibraryTabs.Link(view, "a");
            Assert.StartsWith("admin/libraries/a", link, StringComparison.Ordinal);
            Assert.Equal(view, LibraryTabs.Parse(Regex.Match(link, "tab=([^&]*)").Groups[1].Value));
        }
    }

    [Theory]
    [InlineData(LibraryTabs.Overview, "", "admin/libraries")]
    [InlineData(LibraryTabs.Overview, "a b", "admin/libraries/a%20b")]
    [InlineData(LibraryTabs.Duplicates, "", "admin/libraries?tab=duplicates")]
    [InlineData(LibraryTabs.Duplicates, "0SG/1", "admin/libraries/0SG%2F1?tab=duplicates")]
    [InlineData(LibraryTabs.Sync, "0SG", "admin/libraries?tab=sync")]
    [InlineData(LibraryTabs.RemoteServers, "", "admin/libraries?tab=remote-servers")]
    public void Links_name_the_view_and_the_library(string view, string library, string expected) => Assert.Equal(expected, LibraryTabs.Link(view, library));

    [Fact]
    public void Tabs_add_up_what_waits_in_their_views()
    {
        Assert.Equal([0, 519, 24, 32, 192], LibraryTabs.OfLibrary.Select(tab => LibraryTabs.Attention(tab, Counts)));
        Assert.Equal(4, LibraryTabs.Attention(LibraryTabs.RepeatedPages, Counts));
        Assert.Equal(0, LibraryTabs.Attention(LibraryTabs.RepeatedPages, null));
        Assert.Equal([(LibraryTabs.Ignored, 1), (LibraryTabs.Import, 64)], LibraryTabs.Waiting(new LibraryAttentionDto(1, 0, 0, 0, 0, 0, 64, 0, 0)));
        Assert.Empty(LibraryTabs.Waiting(null));
    }

    [Fact]
    public void Every_earlier_address_leads_to_its_view()
    {
        // the overview kept its address, and the import from a remote server and the files on disk were never pages of their own
        var page = typeof(StripWolf.Server.Client.Pages.Admin.LibraryPageMoved);
        var moved = page.GetCustomAttributes(typeof(Microsoft.AspNetCore.Components.RouteAttribute), false)
            .Select(route => ((Microsoft.AspNetCore.Components.RouteAttribute)route).Template.Split('/')[^1]).ToList();
        Assert.Equal(LibraryTabs.OfLibrary.SelectMany(tab => tab.Views).Concat(LibraryTabs.OfServer).Distinct().Where(view => view is not (LibraryTabs.Overview or LibraryTabs.RemoteImport or LibraryTabs.Files)).Order(), moved.Order());
        Assert.All(moved, view => Assert.Equal(view, LibraryTabs.Parse(view)));
    }
}
