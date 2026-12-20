using StripWolf.Server.Application.Identification;

namespace StripWolf.Server.Tests.Core;

/// <summary>How many books the barcode search and the OCR search at the same time, per speed, processors and memory</summary>
public class IdentificationWorkersTests
{
    [Theory]
    [InlineData("QUIET", 1, 1)]
    [InlineData("QUIET", 16, 1)]
    [InlineData("BALANCED", 1, 1)]
    [InlineData("BALANCED", 2, 1)]
    [InlineData("BALANCED", 4, 2)]
    [InlineData("BALANCED", 8, 4)]
    [InlineData("FAST", 1, 1)]
    [InlineData("FAST", 2, 2)]
    [InlineData("FAST", 4, 3)]
    [InlineData("FAST", 8, 7)]
    [InlineData("FAST", 64, 16)]
    [InlineData(" fast ", 4, 3)]
    // not a speed: balanced, like no value
    [InlineData("TURBO", 4, 2)]
    [InlineData(null, 4, 2)]
    [InlineData("BALANCED", 0, 1)]
    public void The_speed_and_the_processors_give_the_books_at_the_same_time(string? speed, int processors, int books) =>
        Assert.Equal(books, IdentificationWorkers.For(speed, processors));

    [Theory]
    // unknown, or no more than the server needs anyway: one book
    [InlineData(0, 1)]
    [InlineData(1024, 1)]
    [InlineData(2048, 2)]
    [InlineData(4096, 6)]
    [InlineData(1024 * 1024, 16)]
    public void The_ocr_reads_one_book_per_512_megabytes_after_the_first_gigabyte(long megabytes, int books) =>
        Assert.Equal(books, IdentificationWorkers.ByMemory(megabytes * 1024 * 1024));

    [Fact]
    public void The_setting_is_read_every_time()
    {
        var options = new StripWolfOptions();
        var workers = new IdentificationWorkers(options);
        Assert.Equal(IdentificationSpeeds.Balanced, options.IdentificationSpeed);
        Assert.Equal(IdentificationWorkers.For("BALANCED", Environment.ProcessorCount), workers.Books);
        options.IdentificationSpeed = IdentificationSpeeds.Quiet;
        Assert.Equal((1, 1), (workers.Books, workers.OcrBooks));
        options.IdentificationSpeed = IdentificationSpeeds.Fast;
        Assert.Equal(IdentificationWorkers.For("FAST", Environment.ProcessorCount), workers.Books);
        Assert.InRange(workers.OcrBooks, 1, workers.Books);
    }
}
