using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

/// <summary>The sign-in page's return path must never lead to another site (open redirect)</summary>
public class ReturnPathTests
{
    [Theory]
    [InlineData("series/0ABC123", "series/0ABC123")]
    [InlineData("books/0X1/read?page=3#top", "books/0X1/read?page=3#top")]
    [InlineData("search?q=Kuifje%20de%20Kraaien&sort=title,asc", "search?q=Kuifje%20de%20Kraaien&sort=title,asc")]
    [InlineData("search?q=Asterix:%20deel(1)!&by=a@b", "search?q=Asterix:%20deel(1)!&by=a@b")]
    [InlineData("series/1:2", "series/1:2")]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("login", "")]
    [InlineData("login?returnUrl=series", "")]
    [InlineData("/series/1", "")]
    [InlineData("//evil.example/", "")]
    [InlineData("\\\\evil.example", "")]
    [InlineData("/\\evil.example", "")]
    [InlineData("\t//evil.example/x", "")]
    [InlineData(" //evil.example", "")]
    [InlineData("\n//evil.example", "")]
    [InlineData("https://evil.example", "")]
    [InlineData("javascript:alert(1)", "")]
    [InlineData("JavaScript:alert(1)", "")]
    [InlineData("data:text/html,x", "")]
    [InlineData("user:pw@evil.example", "")]
    [InlineData("../../etc", "")]
    [InlineData("séries", "")]
    public void Only_relative_paths_of_the_app_are_kept(string? input, string expected) =>
        Assert.Equal(expected, ReturnPath.Safe(input));

    [Fact]
    public void Overlong_paths_are_dropped() => Assert.Equal("", ReturnPath.Safe("series/" + new string('a', 3000)));
}
