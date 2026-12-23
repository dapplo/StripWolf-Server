namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// <c>GET /api/stripwolf/v1/server</c> (admins): what the server process uses right now. Cheap to compute (no database query, the
/// folder sizes are measured at most once a minute) and not counted as activity, so opening the page never slows a scan down nor
/// keeps the server from giving memory back.
/// </summary>
/// <param name="Version">The server version (same as <c>actuator/info</c>)</param>
/// <param name="Runtime">The .NET runtime, e.g. <c>.NET 11.0.1</c></param>
/// <param name="Os">The operating system</param>
/// <param name="Architecture">The process architecture: <c>X64</c>, <c>Arm64</c></param>
/// <param name="NativeAot">true when the server runs as a Native AOT build (the image and the downloads)</param>
/// <param name="StartedAt">When the process started (UTC)</param>
/// <param name="UptimeSeconds">Seconds since then</param>
/// <param name="Processors">Processors the server may use</param>
/// <param name="Cpu">Processor time used</param>
/// <param name="Memory">Memory used</param>
/// <param name="Storage">The data folder and what is in it</param>
/// <param name="Temperature">The temperatures the server can read and what its temperature guard does</param>
public sealed record ServerStatusDto(
    string Version,
    string Runtime,
    string Os,
    string Architecture,
    bool NativeAot,
    DateTime StartedAt,
    double UptimeSeconds,
    int Processors,
    ServerCpuDto Cpu,
    ServerMemoryDto Memory,
    ServerStorageDto Storage,
    ServerTemperatureDto? Temperature = null);

/// <summary>Processor time of the server process</summary>
/// <param name="TotalSeconds">Processor seconds used since the start (all threads)</param>
/// <param name="AveragePercent">Average since the start, in percent of all processors</param>
/// <param name="RecentPercent">Average since the previous request of this endpoint (at most an hour ago), in percent of all processors; null on the first request</param>
/// <param name="RecentSeconds">The length of that interval in seconds; null with <paramref name="RecentPercent"/></param>
public sealed record ServerCpuDto(double TotalSeconds, double AveragePercent, double? RecentPercent, double? RecentSeconds);

/// <summary>Memory of the server process</summary>
/// <param name="WorkingSetBytes">RAM the process occupies now (resident set: managed heap, native heap, code, mapped files)</param>
/// <param name="PeakWorkingSetBytes">The largest working set since the start (0 where the platform does not report it)</param>
/// <param name="ManagedHeapBytes">Live objects on the .NET heap</param>
/// <param name="ManagedCommittedBytes">Memory the .NET garbage collector holds from the operating system (live objects and free space it keeps)</param>
/// <param name="SqliteBytes">Memory SQLite holds (page caches of the database connections)</param>
/// <param name="AvailableBytes">The memory the process may use: the container's limit, else the machine's RAM</param>
/// <param name="Threads">Threads of the process</param>
/// <param name="Trims">How often the server gave memory back since the start (idle trim, StripWolf:IdleTrimSeconds, and "Free memory now")</param>
/// <param name="LastTrimAt">When it last did (UTC), null before the first time</param>
/// <param name="WorkingSetAfterTrimBytes">The working set right after that, the server's floor; null before the first time</param>
/// <param name="IdleTrimSeconds">The idle delay after which memory is given back (0: off)</param>
/// <param name="Container">The memory the operating system charges to the server's control group (its container), split into the
/// process's own memory and the file cache; null where there is none to read (not Linux, no cgroup memory controller)</param>
public sealed record ServerMemoryDto(
    long WorkingSetBytes,
    long PeakWorkingSetBytes,
    long ManagedHeapBytes,
    long ManagedCommittedBytes,
    long SqliteBytes,
    long AvailableBytes,
    int Threads,
    int Trims,
    DateTime? LastTrimAt,
    long? WorkingSetAfterTrimBytes,
    int IdleTrimSeconds,
    ContainerMemoryDto? Container = null);

/// <summary>
/// The memory of the server's control group, the figure Docker and Synology's Container Manager show for the container. Besides the
/// process's own memory it counts the operating system's file cache of every file the server read or wrote: that cache is given back
/// as soon as anything else needs the memory, but without a memory limit on the container nothing ever asks for it.
/// </summary>
/// <param name="CgroupVersion">1 (Synology DSM 7, older Docker hosts) or 2</param>
/// <param name="UsageBytes">Everything charged to the group (<c>memory.usage_in_bytes</c>, <c>memory.current</c>)</param>
/// <param name="LimitBytes">The group's memory limit; null when it has none</param>
/// <param name="ProcessBytes">The processes' own memory (anonymous memory: heaps, stacks; <c>rss</c>, <c>anon</c>)</param>
/// <param name="FileCacheBytes">Cached file contents (<c>cache</c>, <c>file</c>)</param>
/// <param name="ActiveFileCacheBytes">The part of it read more than once lately (the kernel keeps it longest)</param>
/// <param name="InactiveFileCacheBytes">The part read once (the kernel takes it back first; <c>docker stats</c> and Synology's
/// Container Manager leave it out: they show <paramref name="UsageBytes"/> minus this)</param>
/// <param name="DatabaseCachedBytes">How much of the file cache is the database and its write-ahead log (they stay cached while the
/// setting KeepDatabaseCached is on); null where it cannot be told (not Linux, an in-memory database)</param>
public sealed record ContainerMemoryDto(
    int CgroupVersion,
    long UsageBytes,
    long? LimitBytes,
    long ProcessBytes,
    long FileCacheBytes,
    long ActiveFileCacheBytes,
    long InactiveFileCacheBytes,
    long? DatabaseCachedBytes = null);

/// <summary>Disk use of the data folder (StripWolf:DataPath)</summary>
/// <param name="DataPath">The data folder as the server sees it (inside the container: <c>/data</c>)</param>
/// <param name="DatabaseFile">The database file</param>
/// <param name="DatabaseBytes">Size of the database file</param>
/// <param name="DatabaseWalBytes">Size of its write-ahead log and shared-memory index (<c>-wal</c>, <c>-shm</c>), written back into the database regularly</param>
/// <param name="ThumbnailsBytes">Generated covers (<c>thumbnails/</c>)</param>
/// <param name="ThumbnailsFiles">Their number</param>
/// <param name="PageCacheBytes">Rendered PDF pages (<c>cache/pages</c>)</param>
/// <param name="PageCacheMaxBytes">Its limit (StripWolf:PageCacheMaxBytes)</param>
/// <param name="ConvertedCacheBytes">CBZs made from PDFs, EPUBs and solid archives (<c>cache/converted</c>)</param>
/// <param name="ConvertedCacheMaxBytes">Its limit (StripWolf:ConvertedCacheMaxBytes)</param>
/// <param name="UploadsBytes">Uploads in progress (<c>uploads/</c>)</param>
/// <param name="FreeBytes">Free space on the data folder's volume (0 when unknown)</param>
/// <param name="TotalBytes">Size of that volume (0 when unknown)</param>
/// <param name="MeasuredAt">When the folder sizes were measured (UTC; they are kept for a minute)</param>
public sealed record ServerStorageDto(
    string DataPath,
    string DatabaseFile,
    long DatabaseBytes,
    long DatabaseWalBytes,
    long ThumbnailsBytes,
    int ThumbnailsFiles,
    long PageCacheBytes,
    long PageCacheMaxBytes,
    long ConvertedCacheBytes,
    long ConvertedCacheMaxBytes,
    long UploadsBytes,
    long FreeBytes,
    long TotalBytes,
    DateTime MeasuredAt);

/// <summary>What the temperature guard does now (docs/architecture.md, "Temperature guard")</summary>
/// <param name="Level"><c>NORMAL</c>, <c>SLOW</c> (one book at a time, with rests), <c>PAUSED</c> (background work waits until it
/// cooled down), <c>OFF</c> (StripWolf:HeatGuard false) or <c>NO_SENSOR</c> (no processor temperature can be read)</param>
/// <param name="Celsius">The temperature the guard goes by; null without a sensor</param>
/// <param name="Sensor">That sensor (e.g. <c>coretemp Package id 0</c>); null without one</param>
/// <param name="SlowAt">From this temperature on (°C) the background work slows down</param>
/// <param name="PauseAt">From this temperature on (°C) the background work pauses</param>
/// <param name="CoolDown">Degrees below a threshold the temperature must fall before the guard steps back</param>
/// <param name="Since">When the guard entered the current level (UTC); null at the normal level</param>
/// <param name="StepBackSeconds">How long the temperature must stay that far below a threshold before the guard steps back</param>
/// <param name="StepsBackInSeconds">How much of that time is left while the temperature is low enough now; null while it is not (or at a level the guard does not step back from)</param>
public sealed record HeatStateDto(string Level, double? Celsius, string? Sensor, int SlowAt, int PauseAt, int CoolDown, DateTime? Since,
    int StepBackSeconds = 0, int? StepsBackInSeconds = null);

/// <summary>The temperatures the server can read and what the temperature guard makes of them</summary>
/// <param name="State">What the guard does now</param>
/// <param name="Limit">The temperature to stay away from (°C)</param>
/// <param name="LimitSource">Where it comes from: <c>SYNOLOGY</c> (the Synology's shutdown temperature, its scemd.xml mounted),
/// <c>SENSOR</c> (the sensor's critical temperature) or <c>DEFAULT</c> (95 °C)</param>
/// <param name="Sensors">Every temperature sensor the server can read, hottest first</param>
/// <param name="MeasuredAt">When the sensors were last read (UTC); null before the first time</param>
/// <param name="SensorId">The id of the sensor the guard goes by; null without one</param>
public sealed record ServerTemperatureDto(HeatStateDto State, double Limit, string LimitSource, IReadOnlyList<TemperatureSensorDto> Sensors, DateTime? MeasuredAt,
    string? SensorId = null);

/// <summary>One temperature sensor</summary>
/// <param name="Id">What StripWolf:HeatSensor names it by (<c>hwmon:coretemp/temp1</c>, <c>thermal:x86_pkg_temp</c>)</param>
/// <param name="Name">The driver or zone</param>
/// <param name="Label">The driver's label of the reading; null without one</param>
/// <param name="Celsius">The temperature now</param>
/// <param name="HighCelsius">The temperature the hardware calls high; null when not reported</param>
/// <param name="CriticalCelsius">The temperature the hardware calls critical; null when not reported</param>
/// <param name="Processor">The sensor measures a processor or its board (the guard goes by these)</param>
public sealed record TemperatureSensorDto(string Id, string Name, string? Label, double Celsius, double? HighCelsius, double? CriticalCelsius, bool Processor);
