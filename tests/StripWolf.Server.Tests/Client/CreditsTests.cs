using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Tests.Client;

public class CreditsTests
{
    private static readonly AuthorDto[] Authors = [new("Ann", "colorist"), new("L\u00e9o", "penciller"), new("Bob", "narrator"), new("L\u00e9o", "writer"), new("Rodolphe", "writer")];

    [Fact]
    public void Credits_are_grouped_by_role_story_first()
    {
        var groups = Credits.ByRole(Authors);
        Assert.Equal(["writer", "penciller", "colorist", "narrator"], groups.Select(g => g.Role));
        Assert.Equal(["L\u00e9o", "Rodolphe"], groups[0].Names);
    }

    [Fact]
    public void A_persons_roles_ignore_case_and_accents() => Assert.Equal(["writer", "penciller"], Credits.RolesOf(Authors, "leo"));

    [Fact]
    public void Links_search_the_whole_name_and_publisher()
    {
        var query = BookSearchQuery.Parse(Credits.PersonHref("Mark & Bob").Split('?')[1]);
        Assert.Equal("Mark & Bob", query["person"]);
        Assert.Contains("""{"authorName":{"operator":"is","value":"Mark \u0026 Bob"}}""", query.ToJson());
        Assert.Equal("Oog & Blik", BookSearchQuery.Parse(Credits.PublisherHref("Oog & Blik").Split('?')[1])["publisher"]);
    }

    [Theory]
    [InlineData("", false, "Oberon", false, "Oberon", true)]
    [InlineData("DLC", false, "Oberon", false, "DLC", false)]
    [InlineData("DLC", false, "Oberon", true, "Oberon", true)]
    [InlineData("DLC", true, "Oberon", true, "DLC", false)]
    [InlineData("DLC", false, "", true, "DLC", false)]
    public void The_publisher_follows_the_servers_rule(string book, bool bookLock, string series, bool seriesLock, string expected, bool fromSeries)
    {
        Assert.Equal((expected, fromSeries), Credits.PublisherOf(new BookMetadataDto { Publisher = book, PublisherLock = bookLock }, new SeriesMetadataDto { Publisher = series, PublisherLock = seriesLock }));
        Assert.Equal(expected, StripWolf.Server.Domain.BookPublisher.Of(new() { Publisher = book, PublisherLock = bookLock }, new() { Publisher = series, PublisherLock = seriesLock }).Publisher);
    }
}
