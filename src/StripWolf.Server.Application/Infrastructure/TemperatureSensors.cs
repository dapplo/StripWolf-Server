using System.Globalization;
using System.Xml;

namespace StripWolf.Server.Application.Infrastructure;

/// <summary>Reads the machine's temperatures (the port of the <see cref="TemperatureGuard"/>)</summary>
public interface ITemperatureSensors
{
    /// <summary>Every temperature that can be read now; empty where there is none (not Linux, sensors hidden from the container)</summary>
    IReadOnlyList<TemperatureSensor> Read();

    /// <summary>
    /// The processor temperature at which the machine shuts itself down, when the machine says (a Synology's <c>scemd.xml</c>
    /// mounted into the container); null when unknown
    /// </summary>
    double? ShutdownCelsius();
}

/// <summary>
/// The temperatures Linux shows in <c>/sys</c>, which a container sees as well (Docker mounts it read-only; nothing to configure):
/// <c>/sys/class/hwmon/hwmon*/temp*_input</c> with <c>_label</c>, <c>_max</c> and <c>_crit</c> (Intel <c>coretemp</c>, AMD
/// <c>k10temp</c>, the Synology DSM 7 kernels have them), and <c>/sys/class/thermal/thermal_zone*</c> (ARM boards, ACPI) with their
/// trip points. All values are millidegrees Celsius. Readings outside -40 to 150 °C are dropped (sensors that are not wired up).
/// <para>
/// The Synology's own limits live in <c>/usr/syno/etc.defaults/scemd.xml</c> (the fan profiles: a <c>cpu_temperature</c> with
/// <c>action="SHUTDOWN"</c>, 95 °C on the models we know), which a container cannot see unless it is mounted, read-only, at
/// <paramref name="synologyFile"/> (<c>StripWolf:HeatLimitsFile</c>, default <c>/synology/scemd.xml</c>).
/// </para>
/// </summary>
/// <param name="root">The <c>/sys</c> folder (tests give a folder of their own)</param>
/// <param name="synologyFile">Where the Synology's <c>scemd.xml</c> is mounted; null or empty: nowhere</param>
public sealed class SysfsTemperatureSensors(string root, string? synologyFile) : ITemperatureSensors
{
    private const double Lowest = -40;
    private const double Highest = 150;

    private readonly Lock _lock = new();
    private (DateTime WrittenAt, long Length, double? Celsius)? _shutdown;

    /// <summary>The machine's own <c>/sys</c>, and the Synology file at <c>StripWolf:HeatLimitsFile</c></summary>
    public SysfsTemperatureSensors(StripWolfOptions options) : this("/sys", options.HeatLimitsFile)
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<TemperatureSensor> Read()
    {
        var sensors = new List<TemperatureSensor>();
        try
        {
            ReadHwmon(sensors);
            ReadThermalZones(sensors);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // a sensor vanished or is not readable: what was read is what there is
        }
        sensors.Sort((a, b) => b.Celsius.CompareTo(a.Celsius));
        return sensors;
    }

    private void ReadHwmon(List<TemperatureSensor> sensors)
    {
        var folder = Path.Combine(root, "class", "hwmon");
        if (!Directory.Exists(folder))
        {
            return;
        }
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var device in Directory.EnumerateDirectories(folder, "hwmon*").Order(NaturalOrder.Instance))
        {
            // the readings sit in the hwmon folder itself or, on older kernels, in its device folder
            var name = ReadText(Path.Combine(device, "name")) ?? ReadText(Path.Combine(device, "device", "name"));
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }
            var count = seen[name] = seen.GetValueOrDefault(name) + 1;
            var id = count == 1 ? name : name + "#" + count.ToString(CultureInfo.InvariantCulture);
            var files = Directory.EnumerateFiles(device, "temp*_input").ToList();
            var place = device;
            if (files.Count == 0 && Directory.Exists(Path.Combine(device, "device")))
            {
                place = Path.Combine(device, "device");
                files = Directory.EnumerateFiles(place, "temp*_input").ToList();
            }
            foreach (var input in files.Order(NaturalOrder.Instance))
            {
                var sensor = Path.GetFileName(input)[..^"_input".Length];
                if (ReadMilli(input) is not { } celsius)
                {
                    continue;
                }
                var label = ReadText(Path.Combine(place, sensor + "_label"));
                sensors.Add(new TemperatureSensor($"hwmon:{id}/{sensor}", name, string.IsNullOrEmpty(label) ? null : label, celsius,
                    ReadMilli(Path.Combine(place, sensor + "_max")), ReadMilli(Path.Combine(place, sensor + "_crit")), IsProcessor(name, label)));
            }
        }
    }

    private void ReadThermalZones(List<TemperatureSensor> sensors)
    {
        var folder = Path.Combine(root, "class", "thermal");
        if (!Directory.Exists(folder))
        {
            return;
        }
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var zone in Directory.EnumerateDirectories(folder, "thermal_zone*").Order(NaturalOrder.Instance))
        {
            var type = ReadText(Path.Combine(zone, "type"));
            if (string.IsNullOrEmpty(type) || ReadMilli(Path.Combine(zone, "temp")) is not { } celsius)
            {
                continue;
            }
            var count = seen[type] = seen.GetValueOrDefault(type) + 1;
            double? critical = null;
            double? high = null;
            foreach (var trip in Directory.EnumerateFiles(zone, "trip_point_*_type"))
            {
                var kind = ReadText(trip);
                if (ReadMilli(trip[..^"_type".Length] + "_temp") is not { } at)
                {
                    continue;
                }
                if (kind == "critical")
                {
                    critical = critical is { } c ? Math.Min(c, at) : at;
                }
                else if (kind is "hot" or "passive")
                {
                    high = high is { } h ? Math.Min(h, at) : at;
                }
            }
            var id = count == 1 ? type : type + "#" + count.ToString(CultureInfo.InvariantCulture);
            sensors.Add(new TemperatureSensor($"thermal:{id}", type, null, celsius, high, critical, IsProcessor(type, null)));
        }
    }

    /// <summary>
    /// Whether a sensor measures a processor or the board around it (what heats up when the server works): Intel's
    /// <c>coretemp</c> and <c>x86_pkg_temp</c>, AMD's <c>k8temp</c>/<c>k10temp</c>/<c>zenpower</c>, ARM's <c>cpu-thermal</c> and
    /// <c>soc-thermal</c> and the ACPI zone (<c>acpitz</c>); not disks (<c>drivetemp</c>, <c>nvme</c>), network cards or graphics
    /// </summary>
    public static bool IsProcessor(string name, string? label)
    {
        var text = name.ToLowerInvariant();
        if (text.Contains("drive", StringComparison.Ordinal) || text.Contains("nvme", StringComparison.Ordinal) || text.Contains("disk", StringComparison.Ordinal)
            || text.Contains("gpu", StringComparison.Ordinal) || text.Contains("wifi", StringComparison.Ordinal) || text.Contains("iwl", StringComparison.Ordinal))
        {
            return false;
        }
        return text is "coretemp" or "k8temp" or "k10temp" or "zenpower" or "acpitz" or "x86_pkg_temp"
            || text.Contains("cpu", StringComparison.Ordinal) || text.Contains("soc", StringComparison.Ordinal) || text.Contains("core", StringComparison.Ordinal)
            || label?.Contains("Package", StringComparison.OrdinalIgnoreCase) == true || label?.StartsWith("Tctl", StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <inheritdoc />
    public double? ShutdownCelsius()
    {
        if (string.IsNullOrWhiteSpace(synologyFile))
        {
            return null;
        }
        try
        {
            var file = new FileInfo(synologyFile);
            if (!file.Exists)
            {
                return null;
            }
            lock (_lock)
            {
                if (_shutdown is { } known && known.WrittenAt == file.LastWriteTimeUtc && known.Length == file.Length)
                {
                    return known.Celsius;
                }
            }
            double? celsius;
            using (var stream = file.OpenRead())
            {
                celsius = SynologyShutdownCelsius(stream);
            }
            lock (_lock)
            {
                _shutdown = (file.LastWriteTimeUtc, file.Length, celsius);
            }
            return celsius;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// The lowest processor temperature at which a Synology's fan profiles (<c>scemd.xml</c>) shut it down: the value of a
    /// <c>cpu_temperature</c> element with <c>action="SHUTDOWN"</c>, or a <c>shutdown_temp</c> attribute of an element about the
    /// processor (newer models); profiles of expansion units (<c>fan_config</c> with <c>hw_version</c>) are left out. Null when the
    /// file names none. No DTD is processed (the file is untrusted input like any other).
    /// </summary>
    public static double? SynologyShutdownCelsius(Stream xml)
    {
        double? lowest = null;
        void Take(string? value)
        {
            if (double.TryParse(value?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var celsius) && celsius is > 30 and < Highest)
            {
                lowest = lowest is { } l ? Math.Min(l, celsius) : celsius;
            }
        }

        using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true });
        var expansionDepth = -1;
        // after an element's text was read the reader already stands on the next node
        var standing = false;
        while (standing || reader.Read())
        {
            standing = false;
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == expansionDepth)
            {
                expansionDepth = -1;
                continue;
            }
            if (reader.NodeType != XmlNodeType.Element || expansionDepth >= 0)
            {
                continue;
            }
            var name = reader.LocalName;
            if (name == "fan_config" && reader.GetAttribute("hw_version") is { Length: > 0 })
            {
                if (!reader.IsEmptyElement)
                {
                    expansionDepth = reader.Depth;
                }
                continue;
            }
            var aboutCpu = name.Contains("cpu", StringComparison.OrdinalIgnoreCase)
                || reader.GetAttribute("type")?.Contains("cpu", StringComparison.OrdinalIgnoreCase) == true;
            if (!aboutCpu)
            {
                continue;
            }
            if (reader.GetAttribute("shutdown_temp") is { } attribute)
            {
                Take(attribute);
            }
            if (string.Equals(reader.GetAttribute("action"), "SHUTDOWN", StringComparison.OrdinalIgnoreCase) && !reader.IsEmptyElement)
            {
                Take(reader.ReadElementContentAsString());
                standing = true;
            }
        }
        return lowest;
    }

    private static string? ReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A millidegree value in °C, null when the file is missing, unreadable or the value is no plausible temperature</summary>
    private static double? ReadMilli(string path) =>
        long.TryParse(ReadText(path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var milli) && milli / 1000.0 is var celsius && celsius is > Lowest and < Highest
            ? Math.Round(celsius, 1)
            : null;

    /// <summary>hwmon2 before hwmon10, temp2 before temp10</summary>
    private sealed class NaturalOrder : IComparer<string>
    {
        public static readonly NaturalOrder Instance = new();

        public int Compare(string? x, string? y)
        {
            var a = Path.GetFileName(x) ?? "";
            var b = Path.GetFileName(y) ?? "";
            var (prefixA, numberA) = Split(a);
            var (prefixB, numberB) = Split(b);
            var byPrefix = string.CompareOrdinal(prefixA, prefixB);
            return byPrefix != 0 ? byPrefix : numberA != numberB ? numberA.CompareTo(numberB) : string.CompareOrdinal(a, b);
        }

        private static (string Prefix, long Number) Split(string name)
        {
            var start = 0;
            while (start < name.Length && !char.IsAsciiDigit(name[start]))
            {
                start++;
            }
            var end = start;
            while (end < name.Length && char.IsAsciiDigit(name[end]))
            {
                end++;
            }
            return (name[..start], end > start && long.TryParse(name.AsSpan(start, Math.Min(end - start, 18)), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : -1);
        }
    }
}
