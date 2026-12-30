namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// Keeps the background work from overheating the machine (docs/architecture.md, "Temperature guard"). Every
/// <see cref="Interval"/> it reads the processor temperature (<see cref="ITemperatureSensors"/>) and tells the
/// <see cref="BackgroundPause"/> what to do:
/// <list type="bullet">
/// <item>from <c>HeatSlowCelsius</c> on (default 20 °C below the limit): <see cref="HeatLevels.Slow"/>, background work runs one book
/// at a time and its threads rest as long as they worked (<see cref="BackgroundThreads"/>);</item>
/// <item>from <c>HeatPauseCelsius</c> on (default 10 °C below the limit): <see cref="HeatLevels.Paused"/>, background work waits as
/// for an admin's pause; reading, and what a person asks for on one book, go on;</item>
/// <item>it steps back once the temperature is <c>HeatCoolDownCelsius</c> (5 °C) below the threshold for three readings in a row, so
/// it does not switch back and forth every few seconds; it steps up at the first reading above a threshold.</item>
/// </list>
/// The limit is the lowest of: the processor temperature at which a Synology shuts down (its <c>scemd.xml</c>, when mounted; 95 °C on
/// the models we know), the critical temperature the sensor reports, and 95 °C. A NAS throttles its processor and spins its fans up by
/// itself, but that does not always help (a Synology shut down at 95 °C after hours of barcode and OCR searching): the guard
/// takes the load away before that. Without a readable sensor it does nothing and says so.
/// </summary>
public sealed class TemperatureGuard(ITemperatureSensors sensors, BackgroundPause pause, StripWolfOptions options, TimeProvider clock,
    ILogger<TemperatureGuard> logger) : BackgroundService
{
    /// <summary>How often the temperature is read</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    /// <summary>The limit when nothing better is known: the processor shutdown temperature of Synology's models</summary>
    public const double DefaultLimit = 95;

    /// <summary>Readings in a row below the threshold before the guard steps back</summary>
    public const int CoolReadings = 3;

    /// <summary>How long the temperature must stay below the threshold before the guard steps back: <see cref="CoolReadings"/> readings</summary>
    public static readonly int StepBackSeconds = (int)(CoolReadings * Interval.TotalSeconds);

    private readonly Lock _lock = new();
    private ServerTemperature _report = new(new HeatState(HeatLevels.Normal, null, null, 0, 0, 0, null), DefaultLimit, HeatLimitSources.Default, [], null);
    private int _coolReadings;

    /// <summary>The sensors and what the guard makes of them at the last reading</summary>
    public ServerTemperature Report
    {
        get
        {
            lock (_lock)
            {
                return _report;
            }
        }
    }

    /// <summary>What the guard does now</summary>
    public HeatState State => Report.State;

    /// <summary>
    /// Takes the first reading while the host starts, before any other background service starts its work (this one is registered
    /// right after the pause loader) and before the first request: <see cref="BackgroundService"/> runs <see cref="ExecuteAsync"/>
    /// on the thread pool, so a reading there could come after both
    /// </summary>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        CheckAndApply();
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                CheckAndApply();
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    /// <summary>Reads the temperature once and moves the guard to the level it calls for (also for tests)</summary>
    public HeatState CheckAndApply()
    {
        IReadOnlyList<TemperatureSensor> readings;
        double? shutdown;
        try
        {
            readings = sensors.Read();
            shutdown = sensors.ShutdownCelsius();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(exception, "The temperatures could not be read");
            readings = [];
            shutdown = null;
        }
        var now = clock.GetUtcNow().UtcDateTime;
        var sensor = Choose(readings, options.HeatSensor);
        var (limit, source) = Limit(shutdown, sensor?.CriticalCelsius);
        var (slowAt, pauseAt) = Thresholds(limit, options.HeatSlowCelsius, options.HeatPauseCelsius);
        var coolDown = Math.Clamp(options.HeatCoolDownCelsius, 1, 30);

        HeatState state;
        HeatState previous;
        lock (_lock)
        {
            previous = _report.State;
            string level;
            if (!options.HeatGuard)
            {
                level = HeatLevels.Off;
                _coolReadings = 0;
            }
            else if (sensor is null)
            {
                level = HeatLevels.NoSensor;
                _coolReadings = 0;
            }
            else
            {
                var current = previous.Level is HeatLevels.Slow or HeatLevels.Paused ? previous.Level : HeatLevels.Normal;
                level = Next(current, sensor.Celsius, slowAt, pauseAt, coolDown, ref _coolReadings);
            }
            var since = level == previous.Level ? previous.Since : level is HeatLevels.Slow or HeatLevels.Paused ? now : null;
            int? stepsBackIn = _coolReadings > 0 ? (int)((CoolReadings - _coolReadings) * Interval.TotalSeconds) : null;
            state = new HeatState(level, sensor?.Celsius, sensor is null ? null : Describe(sensor), slowAt, pauseAt, coolDown, since, StepBackSeconds, stepsBackIn);
            _report = new ServerTemperature(state, limit, source, readings, now, sensor?.Id);
        }
        pause.SetHeat(state);
        if (state.Level != previous.Level)
        {
            Log(previous, state);
        }
        return state;
    }

    /// <summary>
    /// The level after a reading of <paramref name="celsius"/> at <paramref name="current"/> (<see cref="HeatLevels.Normal"/>,
    /// <see cref="HeatLevels.Slow"/> or <see cref="HeatLevels.Paused"/>): up at once, down only after <see cref="CoolReadings"/>
    /// readings in a row at least <paramref name="coolDown"/> below the threshold (<paramref name="coolReadings"/> counts them)
    /// </summary>
    public static string Next(string current, double celsius, int slowAt, int pauseAt, int coolDown, ref int coolReadings)
    {
        var hot = celsius >= pauseAt ? HeatLevels.Paused : celsius >= slowAt ? HeatLevels.Slow : HeatLevels.Normal;
        if (Rank(hot) >= Rank(current))
        {
            coolReadings = 0;
            return hot;
        }
        // cooler than the current level calls for: one step down once it stayed far enough below the current threshold
        var threshold = current == HeatLevels.Paused ? pauseAt : slowAt;
        if (celsius > threshold - coolDown)
        {
            coolReadings = 0;
            return current;
        }
        if (++coolReadings < CoolReadings)
        {
            return current;
        }
        coolReadings = 0;
        // from a pause to the slow level when it is still warm, else straight to normal
        return current == HeatLevels.Paused && celsius > slowAt - coolDown ? HeatLevels.Slow : HeatLevels.Normal;
    }

    private static int Rank(string level) => level switch
    {
        HeatLevels.Paused => 2,
        HeatLevels.Slow => 1,
        _ => 0,
    };

    /// <summary>
    /// The sensor the guard goes by: the one <paramref name="chosen"/> names (its id, or its name), else the hottest processor sensor;
    /// null when there is none (disks alone are not guarded: their limits are far lower and the processor's heat is what the
    /// background work makes)
    /// </summary>
    public static TemperatureSensor? Choose(IReadOnlyList<TemperatureSensor> readings, string? chosen)
    {
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            var name = chosen.Trim();
            return readings.FirstOrDefault(sensor => string.Equals(sensor.Id, name, StringComparison.OrdinalIgnoreCase))
                ?? readings.Where(sensor => string.Equals(sensor.Name, name, StringComparison.OrdinalIgnoreCase)).MaxBy(sensor => sensor.Celsius);
        }
        return readings.Where(sensor => sensor.Processor).MaxBy(sensor => sensor.Celsius);
    }

    /// <summary>The temperature to keep away from, and where it comes from (<see cref="HeatLimitSources"/>)</summary>
    public static (double Limit, string Source) Limit(double? synologyShutdown, double? sensorCritical)
    {
        var limit = DefaultLimit;
        var source = HeatLimitSources.Default;
        if (synologyShutdown is { } synology && synology <= limit)
        {
            limit = synology;
            source = HeatLimitSources.Synology;
        }
        // a critical value far below anything a processor survives is a sensor that is not wired up
        if (sensorCritical is { } critical && critical >= 60 && critical < limit)
        {
            limit = critical;
            source = HeatLimitSources.Sensor;
        }
        return (limit, source);
    }

    /// <summary>
    /// The slow and pause thresholds: the settings where set (above 0), else 20 and 10 °C below <paramref name="limit"/>; the slow
    /// threshold is never above the pause threshold
    /// </summary>
    public static (int SlowAt, int PauseAt) Thresholds(double limit, int slowSetting, int pauseSetting)
    {
        var whole = (int)Math.Floor(limit);
        var pauseAt = pauseSetting > 0 ? pauseSetting : whole - 10;
        var slowAt = slowSetting > 0 ? slowSetting : whole - 20;
        return (Math.Min(slowAt, pauseAt), pauseAt);
    }

    private static string Describe(TemperatureSensor sensor) => sensor.Label is { } label ? sensor.Name + " " + label : sensor.Name;

    private void Log(HeatState previous, HeatState state)
    {
        switch (state.Level)
        {
            case HeatLevels.Paused:
                logger.LogWarning("The processor is at {Celsius} °C ({Sensor}), the pause threshold is {PauseAt} °C: background work pauses until it stays below {Below} °C for {Seconds} s",
                    state.Celsius, state.Sensor, state.PauseAt, state.PauseAt - state.CoolDown, state.StepBackSeconds);
                break;
            case HeatLevels.Slow:
                logger.LogWarning("The processor is at {Celsius} °C ({Sensor}), the slow-down threshold is {SlowAt} °C: background work runs one book at a time with rests until it stays below {Below} °C for {Seconds} s",
                    state.Celsius, state.Sensor, state.SlowAt, state.SlowAt - state.CoolDown, state.StepBackSeconds);
                break;
            case HeatLevels.Normal when previous.Level is HeatLevels.Slow or HeatLevels.Paused:
                logger.LogInformation("The processor cooled down to {Celsius} °C: background work runs at its speed again", state.Celsius);
                break;
            case HeatLevels.NoSensor when previous.Level != HeatLevels.NoSensor:
                logger.LogInformation("No processor temperature can be read: the temperature guard does nothing (see the Server page)");
                break;
            case HeatLevels.Off:
                logger.LogInformation("The temperature guard is switched off (StripWolf:HeatGuard)");
                break;
        }
    }
}
