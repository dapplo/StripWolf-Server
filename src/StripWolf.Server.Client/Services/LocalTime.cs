using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Converts server timestamps (UTC) to the time zone of the browser. The WebAssembly runtime has no time-zone database
/// (invariant globalization, no ICU download), so <see cref="TimeZoneInfo.Local"/> is UTC there and <see cref="DateTime.ToLocalTime"/>
/// changes nothing; the browser's own offset at each moment (<c>wwwroot/js/time.js</c>) includes daylight saving time.
/// Outside the browser (tests) .NET's own local time zone is used.
/// </summary>
public static partial class LocalTime
{
    private const string Module = "stripwolf-time";
    private static bool _loaded;

    /// <summary>Loads <c>js/time.js</c>; until it is loaded (or when it cannot be) times stay in UTC</summary>
    public static async Task LoadAsync(Uri baseAddress)
    {
        if (!OperatingSystem.IsBrowser())
        {
            return;
        }
        try
        {
            await JSHost.ImportAsync(Module, new Uri(baseAddress, "js/time.js").ToString());
            _loaded = true;
        }
        catch (JSException)
        {
            // stays UTC: a wrong hour is better than a broken page
        }
    }

    /// <summary>The local time of the browser for a timestamp; an unspecified kind is taken as UTC (the server sends UTC)</summary>
    public static DateTime ToLocal(DateTime value)
    {
        if (value.Kind == DateTimeKind.Local)
        {
            return value;
        }
        var utc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
        if (!OperatingSystem.IsBrowser())
        {
            return utc.ToLocalTime();
        }
        if (!_loaded)
        {
            return utc;
        }
        var milliseconds = (double)new DateTimeOffset(utc).ToUnixTimeMilliseconds();
        return DateTime.SpecifyKind(utc.AddMinutes(OffsetMinutes(milliseconds)), DateTimeKind.Local);
    }

    /// <inheritdoc cref="ToLocal(DateTime)"/>
    public static DateTime ToLocal(DateTimeOffset value) => ToLocal(value.UtcDateTime);

    /// <summary>The moment (UTC) a calendar day starts in the time zone of the browser</summary>
    public static DateTime StartOfDayUtc(DateOnly day)
    {
        if (!OperatingSystem.IsBrowser())
        {
            return day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local).ToUniversalTime();
        }
        return _loaded
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)StartOfDay(day.Year, day.Month, day.Day)).UtcDateTime
            : day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    }

    [JSImport("startOfDay", Module)]
    [SupportedOSPlatform("browser")]
    private static partial double StartOfDay(int year, int month, int day);

    [JSImport("offsetMinutes", Module)]
    [SupportedOSPlatform("browser")]
    private static partial int OffsetMinutes(double utcMilliseconds);
}
