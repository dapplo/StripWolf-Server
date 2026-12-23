namespace StripWolf.Server.Domain;

/// <summary>The values of <see cref="HeatState.Level"/>: what the temperature guard does to the background work now</summary>
public static class HeatLevels
{
    /// <summary>Cool enough: the background work runs at its speed</summary>
    public const string Normal = "NORMAL";

    /// <summary>Warm: one book at a time, and the background threads rest as long as they worked</summary>
    public const string Slow = "SLOW";

    /// <summary>Hot: the background work is paused until the server has cooled down</summary>
    public const string Paused = "PAUSED";

    /// <summary>The guard slows the background work down at <paramref name="level"/> (or pauses it)</summary>
    public static bool Slowing(string? level) => level is Slow or Paused;

    /// <summary>An admin switched the guard off (<c>StripWolf:HeatGuard</c>)</summary>
    public const string Off = "OFF";

    /// <summary>The server finds no temperature it can read (no sensor, or not the one <c>StripWolf:HeatSensor</c> names)</summary>
    public const string NoSensor = "NO_SENSOR";
}

/// <summary>The values of <see cref="ServerTemperature.LimitSource"/>: where the temperature the guard keeps away from comes from</summary>
public static class HeatLimitSources
{
    /// <summary>The processor temperature at which the Synology shuts down (its <c>scemd.xml</c>, mounted into the container)</summary>
    public const string Synology = "SYNOLOGY";

    /// <summary>The critical temperature the processor's sensor reports</summary>
    public const string Sensor = "SENSOR";

    /// <summary>Nothing better known: 95 °C, the shutdown temperature of Synology's processors</summary>
    public const string Default = "DEFAULT";
}

/// <summary>What the temperature guard does now, shown where the background work is shown (tasks progress, conversions)</summary>
/// <param name="Level">One of <see cref="HeatLevels"/></param>
/// <param name="Celsius">The temperature the guard goes by (the hottest processor sensor or the chosen one); null without one</param>
/// <param name="Sensor">That sensor's name (e.g. <c>coretemp Package id 0</c>); null without one</param>
/// <param name="SlowAt">From this temperature on the background work slows down (°C)</param>
/// <param name="PauseAt">From this temperature on the background work pauses (°C)</param>
/// <param name="CoolDown">Degrees below a threshold the temperature must fall before the guard steps back</param>
/// <param name="Since">When the guard entered the current level (UTC); null at the normal level</param>
/// <param name="StepBackSeconds">How long the temperature must stay that far below a threshold before the guard steps back</param>
/// <param name="StepsBackInSeconds">How much of that time is left while the temperature is low enough now; null while it is not (or at a level the guard does not step back from)</param>
public sealed record HeatState(string Level, double? Celsius, string? Sensor, int SlowAt, int PauseAt, int CoolDown, DateTime? Since,
    int StepBackSeconds = 0, int? StepsBackInSeconds = null);

/// <summary>The temperatures the server can read and what the temperature guard makes of them (<c>GET admin/server</c>)</summary>
/// <param name="State">What the guard does now</param>
/// <param name="Limit">The temperature to stay away from (°C): the lowest of the Synology's shutdown temperature, the sensor's critical temperature and 95 °C</param>
/// <param name="LimitSource">Where <paramref name="Limit"/> comes from (<see cref="HeatLimitSources"/>)</param>
/// <param name="Sensors">Every temperature sensor the server can read, hottest first</param>
/// <param name="MeasuredAt">When the sensors were last read (UTC); null before the first time</param>
/// <param name="SensorId">The <see cref="TemperatureSensor.Id"/> of the sensor the guard goes by; null without one</param>
public sealed record ServerTemperature(HeatState State, double Limit, string LimitSource, IReadOnlyList<TemperatureSensor> Sensors, DateTime? MeasuredAt,
    string? SensorId = null);

/// <summary>One temperature sensor the server can read (Linux: <c>/sys/class/hwmon</c>, <c>/sys/class/thermal</c>)</summary>
/// <param name="Id">What <c>StripWolf:HeatSensor</c> names it by: <c>hwmon:&lt;driver&gt;/temp1</c> or <c>thermal:&lt;type&gt;</c></param>
/// <param name="Name">The driver or zone (<c>coretemp</c>, <c>k10temp</c>, <c>x86_pkg_temp</c>, <c>cpu-thermal</c>, <c>drivetemp</c>)</param>
/// <param name="Label">The driver's label of the reading (<c>Package id 0</c>, <c>Core 1</c>, <c>Tctl</c>); null without one</param>
/// <param name="Celsius">The temperature now</param>
/// <param name="HighCelsius">The temperature the hardware calls high; null when not reported</param>
/// <param name="CriticalCelsius">The temperature the hardware calls critical; null when not reported</param>
/// <param name="Processor">The sensor measures a processor or the board around it (the guard goes by these); false for disks and others</param>
public sealed record TemperatureSensor(string Id, string Name, string? Label, double Celsius, double? HighCelsius, double? CriticalCelsius, bool Processor);
