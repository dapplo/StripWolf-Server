using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Application.Identification;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>The temperature guard: reading the sensors, the Synology's limit, and slowing down or pausing the background work</summary>
public sealed class TemperatureGuardTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sw-heat-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private void Write(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text + "\n");
    }

    [Fact]
    public void Hwmon_and_thermal_zones_are_read_hottest_first()
    {
        // Intel coretemp as on a DSM 7 Synology, a disk, an ACPI zone and a sensor that is not wired up
        Write("class/hwmon/hwmon0/name", "coretemp");
        Write("class/hwmon/hwmon0/temp1_input", "72000");
        Write("class/hwmon/hwmon0/temp1_label", "Package id 0");
        Write("class/hwmon/hwmon0/temp1_max", "105000");
        Write("class/hwmon/hwmon0/temp1_crit", "105000");
        Write("class/hwmon/hwmon0/temp2_input", "69500");
        Write("class/hwmon/hwmon0/temp2_label", "Core 0");
        Write("class/hwmon/hwmon1/name", "drivetemp");
        Write("class/hwmon/hwmon1/temp1_input", "41000");
        Write("class/hwmon/hwmon2/name", "nct6775");
        Write("class/hwmon/hwmon2/temp1_input", "-128000");
        Write("class/thermal/thermal_zone0/type", "acpitz");
        Write("class/thermal/thermal_zone0/temp", "27800");
        Write("class/thermal/thermal_zone0/trip_point_0_type", "critical");
        Write("class/thermal/thermal_zone0/trip_point_0_temp", "98000");
        Write("class/thermal/thermal_zone0/trip_point_1_type", "passive");
        Write("class/thermal/thermal_zone0/trip_point_1_temp", "90000");

        var sensors = new SysfsTemperatureSensors(_root, null).Read();

        Assert.Equal(["hwmon:coretemp/temp1", "hwmon:coretemp/temp2", "hwmon:drivetemp/temp1", "thermal:acpitz"], sensors.Select(s => s.Id));
        Assert.Equal(new TemperatureSensor("hwmon:coretemp/temp1", "coretemp", "Package id 0", 72, 105, 105, true), sensors[0]);
        Assert.False(sensors[2].Processor);
        Assert.Equal(new TemperatureSensor("thermal:acpitz", "acpitz", null, 27.8, 90, 98, true), sensors[3]);
    }

    [Fact]
    public void Without_sys_there_are_no_sensors() =>
        Assert.Empty(new SysfsTemperatureSensors(Path.Combine(_root, "missing"), null).Read());

    [Theory]
    [InlineData("coretemp", null, true)]
    [InlineData("k10temp", "Tctl", true)]
    [InlineData("cpu_thermal", null, true)]
    [InlineData("soc-thermal", null, true)]
    [InlineData("x86_pkg_temp", null, true)]
    [InlineData("drivetemp", null, false)]
    [InlineData("nvme", "Composite", false)]
    [InlineData("iwlwifi_1", null, false)]
    [InlineData("amdgpu", "edge", false)]
    public void Processor_sensors_are_told_from_disks_and_others(string name, string? label, bool processor) =>
        Assert.Equal(processor, SysfsTemperatureSensors.IsProcessor(name, label));

    /// <summary>Shortened from a DS224+ (DSM 7): the CPU shuts down at 95 °C, disks at 61 °C; the expansion unit's profile does not count</summary>
    private const string Scemd = """
        <?xml version="1.0" encoding="UTF-8"?>
        <scemd>
            <fan_config period="20" threshold="6" type="DUAL_MODE_HIGH" hibernation_speed="UNKNOWN">
                <disk_temperature fan_speed="ULTRA_HIGH" action="NONE">53</disk_temperature>
                <disk_temperature fan_speed="ULTRA_HIGH" action="SHUTDOWN">61</disk_temperature>
                <cpu_temperature fan_speed="ULTRA_LOW"   action="NONE">0</cpu_temperature><cpu_temperature fan_speed="HIGH" action="NONE">65</cpu_temperature>
                <cpu_temperature fan_speed="ULTRA_HIGH"  action="SHUTDOWN">95</cpu_temperature><cpu_temperature fan_speed="ULTRA_HIGH" action="SHUTDOWN">96</cpu_temperature>
            </fan_config>
            <fan_config hw_version="Synology-DX5" period="20" threshold="6" type="DUAL_MODE_HIGH_EBOX" hibernation_speed="FULL">
                <cpu_temperature fan_speed="FULL" action="SHUTDOWN">50</cpu_temperature>
            </fan_config>
        </scemd>
        """;

    [Fact]
    public void The_synology_shutdown_temperature_comes_from_its_fan_profiles()
    {
        Assert.Equal(95, SysfsTemperatureSensors.SynologyShutdownCelsius(new MemoryStream(Encoding.UTF8.GetBytes(Scemd))));
        // newer models name it in an attribute
        Assert.Equal(90, SysfsTemperatureSensors.SynologyShutdownCelsius(new MemoryStream(Encoding.UTF8.GetBytes(
            """<scemd><temperature type="cpu" warning_temp="80" shutdown_temp="90"/><temperature type="disk" shutdown_temp="61"/></scemd>"""))));
        Assert.Null(SysfsTemperatureSensors.SynologyShutdownCelsius(new MemoryStream(Encoding.UTF8.GetBytes("<scemd/>"))));
    }

    [Fact]
    public void The_synology_file_is_read_where_it_is_mounted_and_a_bad_one_is_ignored()
    {
        Write("scemd.xml", Scemd);
        Assert.Equal(95, new SysfsTemperatureSensors(_root, Path.Combine(_root, "scemd.xml")).ShutdownCelsius());
        Assert.Null(new SysfsTemperatureSensors(_root, Path.Combine(_root, "none.xml")).ShutdownCelsius());
        Assert.Null(new SysfsTemperatureSensors(_root, null).ShutdownCelsius());
        // no DTD, no entities: the file is untrusted
        Write("evil.xml", """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY a "95">]><scemd><cpu_temperature action="SHUTDOWN">&a;</cpu_temperature></scemd>""");
        Assert.Null(new SysfsTemperatureSensors(_root, Path.Combine(_root, "evil.xml")).ShutdownCelsius());
    }

    [Theory]
    // nothing known: 95 °C, Synology's processor shutdown temperature
    [InlineData(null, null, 95, HeatLimitSources.Default)]
    // a sensor that calls 105 °C critical (Intel) does not raise it
    [InlineData(null, 105.0, 95, HeatLimitSources.Default)]
    [InlineData(95.0, 105.0, 95, HeatLimitSources.Synology)]
    [InlineData(90.0, null, 90, HeatLimitSources.Synology)]
    [InlineData(95.0, 85.0, 85, HeatLimitSources.Sensor)]
    // a critical value no processor has is a sensor that is not wired up
    [InlineData(null, 20.0, 95, HeatLimitSources.Default)]
    public void The_limit_is_the_lowest_known(double? synology, double? critical, double limit, string source) =>
        Assert.Equal((limit, source), TemperatureGuard.Limit(synology, critical));

    [Theory]
    [InlineData(95, 0, 0, 75, 85)]
    [InlineData(95, 70, 0, 70, 85)]
    [InlineData(95, 0, 80, 75, 80)]
    // the slow threshold never above the pause threshold
    [InlineData(95, 90, 80, 80, 80)]
    [InlineData(85.5, 0, 0, 65, 75)]
    public void Thresholds_are_the_settings_or_below_the_limit(double limit, int slow, int pause, int slowAt, int pauseAt) =>
        Assert.Equal((slowAt, pauseAt), TemperatureGuard.Thresholds(limit, slow, pause));

    [Fact]
    public void The_guard_steps_up_at_once_and_down_after_three_cool_readings()
    {
        var cool = 0;
        string Next(string level, double celsius) => TemperatureGuard.Next(level, celsius, slowAt: 75, pauseAt: 85, coolDown: 5, ref cool);

        Assert.Equal(HeatLevels.Normal, Next(HeatLevels.Normal, 74.9));
        Assert.Equal(HeatLevels.Slow, Next(HeatLevels.Normal, 75));
        Assert.Equal(HeatLevels.Paused, Next(HeatLevels.Normal, 90));
        Assert.Equal(HeatLevels.Paused, Next(HeatLevels.Slow, 85));
        // below the threshold, but not by the cool-down: stays
        Assert.Equal(HeatLevels.Paused, Next(HeatLevels.Paused, 81));
        Assert.Equal(HeatLevels.Paused, Next(HeatLevels.Paused, 80));
        Assert.Equal(HeatLevels.Paused, Next(HeatLevels.Paused, 79));
        // a warm reading in between starts the count again
        Assert.Equal(HeatLevels.Paused, Next(HeatLevels.Paused, 82));
        Assert.Equal(HeatLevels.Paused, Next(HeatLevels.Paused, 80));
        Assert.Equal(HeatLevels.Paused, Next(HeatLevels.Paused, 80));
        // still warm: from the pause to the slow level
        Assert.Equal(HeatLevels.Slow, Next(HeatLevels.Paused, 80));
        Assert.Equal(HeatLevels.Slow, Next(HeatLevels.Slow, 70));
        Assert.Equal(HeatLevels.Slow, Next(HeatLevels.Slow, 70));
        Assert.Equal(HeatLevels.Normal, Next(HeatLevels.Slow, 70));
        // cooled down far during a pause: straight to normal
        Assert.Equal(HeatLevels.Paused, Next(HeatLevels.Paused, 60));
        Assert.Equal(HeatLevels.Paused, Next(HeatLevels.Paused, 60));
        Assert.Equal(HeatLevels.Normal, Next(HeatLevels.Paused, 60));
    }

    [Fact]
    public void The_hottest_processor_sensor_is_guarded_unless_one_is_chosen()
    {
        TemperatureSensor[] sensors =
        [
            new("hwmon:drivetemp/temp1", "drivetemp", null, 58, null, null, false),
            new("hwmon:coretemp/temp2", "coretemp", "Core 0", 70, null, 105, true),
            new("hwmon:coretemp/temp1", "coretemp", "Package id 0", 72, null, 105, true),
        ];
        Assert.Equal("hwmon:coretemp/temp1", TemperatureGuard.Choose(sensors, null)?.Id);
        Assert.Equal("hwmon:coretemp/temp2", TemperatureGuard.Choose(sensors, " HWMON:coretemp/temp2 ")?.Id);
        Assert.Equal("hwmon:drivetemp/temp1", TemperatureGuard.Choose(sensors, "drivetemp")?.Id);
        Assert.Null(TemperatureGuard.Choose(sensors, "nothing"));
        // disks alone are not guarded
        Assert.Null(TemperatureGuard.Choose([sensors[0]], null));
    }

    private sealed class FakeSensors : ITemperatureSensors
    {
        public double Celsius { get; set; } = 50;

        public double? Shutdown { get; set; }

        public IReadOnlyList<TemperatureSensor> Read() => [new("hwmon:coretemp/temp1", "coretemp", "Package id 0", Celsius, null, 105, true)];

        public double? ShutdownCelsius() => Shutdown;
    }

    private sealed class MemorySettings : IServerSettingRepository
    {
        public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

        public Task SetAsync(string name, string? value, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task A_hot_server_pauses_the_background_work_until_it_cooled_down()
    {
        var sensors = new FakeSensors { Celsius = 60 };
        var options = new StripWolfOptions();
        var pause = new BackgroundPause(new MemorySettings(), TimeProvider.System, NullLogger<BackgroundPause>.Instance);
        await pause.LoadAsync(Ct);
        var guard = new TemperatureGuard(sensors, pause, options, TimeProvider.System, NullLogger<TemperatureGuard>.Instance);
        var workers = new IdentificationWorkers(new StripWolfOptions { IdentificationSpeed = SearchSpeeds.Fast }, TimeProvider.System, pause);
        var throttle = new BackgroundThrottle(new ServerActivity(options, TimeProvider.System), TimeProvider.System, 4, pause);
        var fast = SearchSpeeds.Books(SearchSpeeds.Fast, Environment.ProcessorCount);

        Assert.Equal(HeatLevels.Normal, guard.CheckAndApply().Level);
        Assert.Equal(fast, workers.Books);
        Assert.Equal(4, throttle.Allowed);

        // warm: one book at a time
        sensors.Celsius = 76;
        var slow = guard.CheckAndApply();
        Assert.Equal(new HeatState(HeatLevels.Slow, 76, "coretemp Package id 0", 75, 85, 5, slow.Since, 30), slow);
        Assert.NotNull(slow.Since);
        Assert.True(pause.SlowedForHeat);
        Assert.False(pause.IsPaused);
        Assert.Equal(1, workers.Books);
        Assert.Equal(1, throttle.Allowed);
        Assert.False(throttle.Slowed);

        // hot: paused, and an admin's resume does not end it
        sensors.Celsius = 86;
        Assert.Equal(HeatLevels.Paused, guard.CheckAndApply().Level);
        Assert.True(pause.IsPaused);
        Assert.Null(pause.PausedSince);
        await pause.ResumeAsync(Ct);
        Assert.True(pause.IsPaused);
        var waiting = pause.WaitAsync(Ct).AsTask();
        await Task.Delay(50, Ct);
        Assert.False(waiting.IsCompleted);

        // cooled to just below the pause threshold: three readings later slow, the waiting work goes on
        sensors.Celsius = 79;
        guard.CheckAndApply();
        guard.CheckAndApply();
        Assert.True(pause.IsPaused);
        Assert.Equal(HeatLevels.Slow, guard.CheckAndApply().Level);
        await waiting.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(pause.IsPaused);
        Assert.Equal(1, workers.Books);

        // cool: full speed again
        sensors.Celsius = 60;
        Assert.Equal(20, guard.CheckAndApply().StepsBackInSeconds);
        Assert.Equal(10, guard.CheckAndApply().StepsBackInSeconds);
        // a warm reading in between: the whole time again
        sensors.Celsius = 72;
        Assert.Null(guard.CheckAndApply().StepsBackInSeconds);
        sensors.Celsius = 60;
        Assert.Equal(20, guard.CheckAndApply().StepsBackInSeconds);
        Assert.Equal(10, guard.CheckAndApply().StepsBackInSeconds);
        var normal = guard.CheckAndApply();
        Assert.Null(normal.StepsBackInSeconds);
        Assert.Equal(HeatLevels.Normal, normal.Level);
        Assert.Null(normal.Since);
        Assert.Equal(fast, workers.Books);
        Assert.Equal(4, throttle.Allowed);
    }

    [Fact]
    public async Task An_admins_pause_and_the_heat_pause_are_separate()
    {
        var sensors = new FakeSensors { Celsius = 90 };
        var options = new StripWolfOptions();
        var pause = new BackgroundPause(new MemorySettings(), TimeProvider.System, NullLogger<BackgroundPause>.Instance);
        var guard = new TemperatureGuard(sensors, pause, options, TimeProvider.System, NullLogger<TemperatureGuard>.Instance);
        await pause.PauseAsync(Ct);
        guard.CheckAndApply();
        sensors.Celsius = 40;
        guard.CheckAndApply();
        guard.CheckAndApply();
        Assert.Equal(HeatLevels.Normal, guard.CheckAndApply().Level);
        // cooled down, but the admin's pause holds
        Assert.True(pause.IsPaused);
        await pause.ResumeAsync(Ct);
        Assert.False(pause.IsPaused);
    }

    [Fact]
    public void The_synology_limit_and_the_settings_set_the_thresholds_and_the_guard_can_be_switched_off()
    {
        var sensors = new FakeSensors { Celsius = 82, Shutdown = 90 };
        var options = new StripWolfOptions();
        var pause = new BackgroundPause(new MemorySettings(), TimeProvider.System, NullLogger<BackgroundPause>.Instance);
        var guard = new TemperatureGuard(sensors, pause, options, TimeProvider.System, NullLogger<TemperatureGuard>.Instance);

        Assert.Equal(HeatLevels.Paused, guard.CheckAndApply().Level);
        Assert.Equal((90, HeatLimitSources.Synology, "hwmon:coretemp/temp1"), (guard.Report.Limit, guard.Report.LimitSource, guard.Report.SensorId));
        Assert.Equal((70, 80), (guard.State.SlowAt, guard.State.PauseAt));

        // the settings are read at every reading
        options.HeatPauseCelsius = 88;
        options.HeatSlowCelsius = 80;
        Assert.Equal(HeatLevels.Paused, guard.CheckAndApply().Level);
        Assert.Equal((80, 88), (guard.State.SlowAt, guard.State.PauseAt));

        options.HeatGuard = false;
        Assert.Equal(HeatLevels.Off, guard.CheckAndApply().Level);
        Assert.False(pause.IsPaused);
        Assert.False(pause.SlowedForHeat);
    }

    [Fact]
    public void Without_a_sensor_the_guard_does_nothing()
    {
        var pause = new BackgroundPause(new MemorySettings(), TimeProvider.System, NullLogger<BackgroundPause>.Instance);
        var guard = new TemperatureGuard(new SysfsTemperatureSensors(Path.Combine(_root, "missing"), null), pause, new StripWolfOptions(),
            TimeProvider.System, NullLogger<TemperatureGuard>.Instance);
        var state = guard.CheckAndApply();
        Assert.Equal(HeatLevels.NoSensor, state.Level);
        Assert.Null(state.Celsius);
        Assert.Equal((75, 85), (state.SlowAt, state.PauseAt));
        Assert.False(pause.SlowedForHeat);
        Assert.Empty(guard.Report.Sensors);
    }

    [Fact]
    public async Task Background_threads_rest_as_long_as_they_worked_while_the_server_is_warm()
    {
        var sensors = new FakeSensors { Celsius = 80 };
        var pause = new BackgroundPause(new MemorySettings(), TimeProvider.System, NullLogger<BackgroundPause>.Instance);
        var guard = new TemperatureGuard(sensors, pause, new StripWolfOptions(), TimeProvider.System, NullLogger<TemperatureGuard>.Instance);
        Assert.Equal(HeatLevels.Slow, guard.CheckAndApply().Level);
        var threads = new BackgroundThreads(4, pause);

        await threads.Run(() => Thread.Sleep(300), Ct);
        var watch = Stopwatch.StartNew();
        // the next piece of work starts only after the rest, whichever thread takes it
        await threads.Run(() => { }, Ct);
        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(200), $"started after {watch.Elapsed}");

        // cool again: no rest
        sensors.Celsius = 50;
        guard.CheckAndApply();
        guard.CheckAndApply();
        Assert.Equal(HeatLevels.Normal, guard.CheckAndApply().Level);
        await threads.Run(() => Thread.Sleep(300), Ct);
        watch.Restart();
        await threads.Run(() => { }, Ct);
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(200), $"started after {watch.Elapsed}");
    }
}
