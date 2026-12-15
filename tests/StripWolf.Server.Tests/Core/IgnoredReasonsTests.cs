namespace StripWolf.Server.Tests.Core;

public class IgnoredReasonsTests
{
    [Theory]
    [InlineData("ERR_1005", null, "Unknown error while analyzing the file")]
    [InlineData("ERR_1005", "  ", "Unknown error while analyzing the file")]
    [InlineData("ERR_1005", "While reading \"017.jpg\": IndexOutOfRangeException: boom",
        "Unknown error while analyzing the file: While reading \"017.jpg\": IndexOutOfRangeException: boom")]
    // details stored before start with the comment code
    [InlineData("ERR_1007 [a.jpg]", "ERR_1007 [a.jpg, b.jpg]", "Some pages could not be read: [a.jpg, b.jpg]")]
    [InlineData("", "only a detail", "only a detail")]
    [InlineData(null, null, null)]
    public void The_detail_follows_the_readable_comment(string? comment, string? detail, string? expected) =>
        Assert.Equal(expected, IgnoredReasons.Describe(comment, detail));
}
