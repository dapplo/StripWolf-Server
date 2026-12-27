using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Tests.Client;

/// <summary>What the browser keeps for reading offline</summary>
public class OfflineReadingTests
{
    private static readonly BookDto Book = new() { Id = "B1", SeriesId = "S1", SizeBytes = 16, LastModified = new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc) };

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1024, 1024)]
    [InlineData(10240, 10240)]
    [InlineData(-5, 0)]
    [InlineData(1500, 1024)]
    [InlineData(99999, 10240)]
    public void A_stored_limit_is_a_choice_or_becomes_the_next_smaller_one(int stored, int expected) =>
        Assert.Equal(expected, OfflineReading.Normalized(stored));

    [Fact]
    public void The_default_is_one_of_the_choices() => Assert.Contains(OfflineReading.DefaultMegabytes, OfflineReading.Choices);

    [Fact]
    public void The_pages_read_next_come_first_with_the_addresses_the_reader_uses()
    {
        List<PageDto> pages = [.. Enumerable.Range(1, 4).Select(n => new PageDto { Number = n, MediaType = n == 2 ? "image/jxl" : "image/jpeg" })];
        var version = PageImages.Version(Book);
        Assert.Equal(
            [
                $"api/stripwolf/v1/books/B1/pages/3?v={version}",
                $"api/stripwolf/v1/books/B1/pages/4?v={version}",
                $"api/stripwolf/v1/books/B1/pages/1?v={version}",
                $"api/stripwolf/v1/books/B1/pages/2?v={version}&convert=jpeg",
            ],
            OfflineReading.Pages(Book, pages, 3));
    }

    [Fact]
    public void The_answers_are_the_ones_the_reader_asks_for() => Assert.Equal(
        ["api/stripwolf/v1/books/B1", "api/stripwolf/v1/books/B1/pages", "api/stripwolf/v1/books/B1/panels", "api/stripwolf/v1/series/S1"],
        OfflineReading.Answers(Book));
}
