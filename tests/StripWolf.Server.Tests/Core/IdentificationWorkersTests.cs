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
        var workers = new IdentificationWorkers(options, TimeProvider.System);
        // quiet by default (a Synology overheated at balanced)
        Assert.Equal(IdentificationSpeeds.Quiet, options.IdentificationSpeed);
        Assert.Equal((1, 1), (workers.Books, workers.OcrBooks));
        options.IdentificationSpeed = IdentificationSpeeds.Balanced;
        Assert.Equal(IdentificationWorkers.For("BALANCED", Environment.ProcessorCount), workers.Books);
        options.IdentificationSpeed = IdentificationSpeeds.Fast;
        Assert.Equal(IdentificationWorkers.For("FAST", Environment.ProcessorCount), workers.Books);
        Assert.InRange(workers.OcrBooks, 1, workers.Books);
    }

    /// <summary>A clock that shows a time of day in a zone two hours ahead of UTC</summary>
    private sealed class DayClock : TimeProvider
    {
        public TimeOnly Time { get; set; }

        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(2), "test", "test");

        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(new DateOnly(2026, 12, 20).ToDateTime(Time), TimeSpan.FromHours(2)).ToUniversalTime();
    }

    [Fact]
    public void A_time_slot_gives_its_hours_another_speed_by_the_servers_local_clock()
    {
        var clock = new DayClock { Time = new TimeOnly(22, 59) };
        var options = new StripWolfOptions { IdentificationSpeed = IdentificationSpeeds.Quiet, IdentificationSlot = "23:00-07:00" };
        var workers = new IdentificationWorkers(options, clock);

        // the slot's speed is fast unless set otherwise; the start belongs to the slot, the end does not
        Assert.Equal((IdentificationSpeeds.Quiet, 1), (workers.Speed, workers.Books));
        clock.Time = new TimeOnly(23, 0);
        Assert.Equal((IdentificationSpeeds.Fast, IdentificationWorkers.For("FAST", Environment.ProcessorCount)), (workers.Speed, workers.Books));
        clock.Time = new TimeOnly(6, 59);
        Assert.Equal(IdentificationSpeeds.Fast, workers.Speed);
        clock.Time = new TimeOnly(7, 0);
        Assert.Equal(IdentificationSpeeds.Quiet, workers.Speed);

        // the other way round: quiet by day
        options.IdentificationSpeed = IdentificationSpeeds.Fast;
        options.IdentificationSlot = "08:00-22:30";
        options.IdentificationSlotSpeed = "quiet";
        clock.Time = new TimeOnly(12, 0);
        Assert.Equal(IdentificationSpeeds.Quiet, workers.Speed);
        clock.Time = new TimeOnly(22, 30);
        Assert.Equal(IdentificationSpeeds.Fast, workers.Speed);

        // no slot, or one that cannot be read: the setting
        options.IdentificationSlot = null;
        clock.Time = new TimeOnly(12, 0);
        Assert.Equal(IdentificationSpeeds.Fast, workers.Speed);
        options.IdentificationSlot = "at night";
        Assert.Equal(IdentificationSpeeds.Fast, workers.Speed);
    }

    [Theory]
    [InlineData("23:00-07:00", "23:00-07:00")]
    [InlineData(" 08:00 - 22:30 ", "08:00-22:30")]
    [InlineData("00:00-23:59", "00:00-23:59")]
    [InlineData("7:00-9:00", null)]
    [InlineData("07:00-07:00", null)]
    [InlineData("24:00-07:00", null)]
    [InlineData("07:00", null)]
    [InlineData("07:00-08:00-09:00", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_daily_time_range_is_written_as_two_times(string? text, string? expected) =>
        Assert.Equal(expected, DailyTimeRange.TryParse(text, out var range) ? range.ToString() : null);

    [Theory]
    [InlineData("09:00-17:00", "08:59", false)]
    [InlineData("09:00-17:00", "09:00", true)]
    [InlineData("09:00-17:00", "16:59", true)]
    [InlineData("09:00-17:00", "17:00", false)]
    [InlineData("23:00-07:00", "23:30", true)]
    [InlineData("23:00-07:00", "00:00", true)]
    [InlineData("23:00-07:00", "07:00", false)]
    [InlineData("23:00-07:00", "12:00", false)]
    public void A_daily_time_range_may_run_over_midnight(string text, string time, bool inside)
    {
        Assert.True(DailyTimeRange.TryParse(text, out var range));
        Assert.Equal(inside, range.Contains(TimeOnly.Parse(time, System.Globalization.CultureInfo.InvariantCulture)));
    }
}
