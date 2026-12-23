using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace StripWolf.Server.Tests.Core;

/// <summary>The processor limit (<see cref="CpuLimiter"/>): background work rests while the server used more than its share</summary>
public class CpuLimiterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(double seconds) => _ticks += (long)(seconds * TimeSpan.TicksPerSecond);
    }

    private sealed class NoSettings : IServerSettingRepository
    {
        public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

        public Task SetAsync(string name, string? value, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private readonly ManualClock _clock = new();
    private double _used;

    private CpuLimiter Limiter(StripWolfOptions options) => new(options, _clock, () => TimeSpan.FromSeconds(_used), 4);

    [Fact]
    public void There_is_no_limit_by_default()
    {
        var limiter = Limiter(new StripWolfOptions());
        limiter.Rest();
        _clock.Advance(10);
        _used += 40;
        Assert.Equal(TimeSpan.Zero, limiter.Rest());
    }

    [Fact]
    public void Four_busy_processors_rest_a_quarter_of_the_time_they_worked_at_80_percent()
    {
        var limiter = Limiter(new StripWolfOptions { CpuLimitPercent = 80 });
        Assert.Equal(TimeSpan.Zero, limiter.Rest());
        _clock.Advance(10);
        _used += 40;
        // 32 seconds were allowed, 8 too many at 3.2 per second
        Assert.Equal(2.5, limiter.Rest().TotalSeconds, 3);
        _clock.Advance(1);
        Assert.Equal(1.5, limiter.Rest().TotalSeconds, 3);
        _clock.Advance(1.5);
        Assert.Equal(TimeSpan.Zero, limiter.Rest());
    }

    [Fact]
    public void Work_below_the_limit_never_rests()
    {
        var limiter = Limiter(new StripWolfOptions { CpuLimitPercent = 80 });
        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(TimeSpan.Zero, limiter.Rest());
            _clock.Advance(1);
            _used += 3;
        }
    }

    [Fact]
    public void A_quiet_hour_saves_up_only_a_moment_and_a_long_piece_costs_a_bounded_rest()
    {
        var limiter = Limiter(new StripWolfOptions { CpuLimitPercent = 50 });
        limiter.Rest();
        _clock.Advance(3600);
        limiter.Rest();
        // one second at the allowed two processors is saved: four seconds of four processors cost three seconds more
        _clock.Advance(4);
        _used += 16;
        Assert.Equal(3, limiter.Rest().TotalSeconds, 3);

        _clock.Advance(3600);
        _used += 4 * 3600;
        Assert.Equal(CpuLimiter.MaxRest, limiter.Rest());
    }

    [Fact]
    public void A_changed_limit_counts_at_once()
    {
        var options = new StripWolfOptions { CpuLimitPercent = 50 };
        var limiter = Limiter(options);
        limiter.Rest();
        _clock.Advance(10);
        _used += 40;
        Assert.True(limiter.Rest() > TimeSpan.Zero);
        options.CpuLimitPercent = 100;
        Assert.Equal(TimeSpan.Zero, limiter.Rest());
        // switched on again it starts afresh
        options.CpuLimitPercent = 50;
        Assert.Equal(TimeSpan.Zero, limiter.Rest());
    }

    [Fact]
    public async Task Background_threads_rest_but_not_for_what_a_person_asked_for()
    {
        // two seconds of debt that only real time pays off
        var used = TimeSpan.Zero;
        var limiter = new CpuLimiter(new StripWolfOptions { CpuLimitPercent = 50 }, null, () => used, 2);
        limiter.Rest();
        used = TimeSpan.FromSeconds(2);
        var pause = new BackgroundPause(new NoSettings(), TimeProvider.System, NullLogger<BackgroundPause>.Instance);
        var threads = new BackgroundThreads(4, pause, limiter);

        var watch = Stopwatch.StartNew();
        var background = threads.Run(() => watch.Elapsed, Ct);
        Task<TimeSpan> asked;
        using (pause.Track(new object(), exempt: true))
        {
            asked = threads.Run(() => watch.Elapsed, Ct);
        }
        await asked;
        Assert.False(background.IsCompleted);
        var started = await background;
        Assert.True(started >= TimeSpan.FromSeconds(1.5), $"started after {started}");
    }
}
