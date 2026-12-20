using System.Globalization;

namespace StripWolf.Server.Application.Identification;

/// <summary>
/// A stretch of every day between two times of the clock, written <c>HH:mm-HH:mm</c> (24 hours); one that ends before it starts
/// runs over midnight (<c>23:00-07:00</c>). The start belongs to it, the end does not.
/// </summary>
public readonly record struct DailyTimeRange(TimeOnly From, TimeOnly To)
{
    private const string Format = "HH':'mm";

    /// <summary>Reads <c>HH:mm-HH:mm</c>; false for anything else, and for a range that starts when it ends (it would be never or always)</summary>
    public static bool TryParse(string? text, out DailyTimeRange range)
    {
        range = default;
        if ((text ?? "").Split('-') is [var from, var to] && TryParseTime(from, out var start) && TryParseTime(to, out var end) && start != end)
        {
            range = new DailyTimeRange(start, end);
            return true;
        }
        return false;
    }

    /// <summary>A time written <c>HH:mm</c>, 00:00 to 23:59 (the parser alone takes 24:00 for midnight)</summary>
    private static bool TryParseTime(string text, out TimeOnly time)
    {
        text = text.Trim();
        return TimeOnly.TryParseExact(text, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out time) && !text.StartsWith("24", StringComparison.Ordinal);
    }

    /// <summary>Whether <paramref name="time"/> lies in the range</summary>
    public bool Contains(TimeOnly time) => From < To ? time >= From && time < To : time >= From || time < To;

    public override string ToString() =>
        From.ToString(Format, CultureInfo.InvariantCulture) + "-" + To.ToString(Format, CultureInfo.InvariantCulture);
}
