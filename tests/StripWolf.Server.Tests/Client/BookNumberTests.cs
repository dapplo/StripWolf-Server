using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

public class BookNumberTests
{
    [Theory]
    [InlineData("12", "De mysterieuze mijn", "12")]
    [InlineData(" 3 ", "12 Monkeys", "3")]
    [InlineData("1", "10 kleine negertjes", "1")]
    [InlineData("1.5", "Special", "1.5")]
    [InlineData("12", "12", null)]
    [InlineData("12", "12 - De mysterieuze mijn", null)]
    [InlineData("12", "#12", null)]
    [InlineData("12", "# 12: Mijn", null)]
    [InlineData("", "Title", null)]
    [InlineData(null, "Title", null)]
    [InlineData("a", "Album A", "a")]
    [InlineData("a", "a", null)]
    public void NumberBeforeTitleUnlessTheTitleStartsWithIt(string? number, string? title, string? expected) =>
        Assert.Equal(expected, BookNumber.Shown(number, title));
}
