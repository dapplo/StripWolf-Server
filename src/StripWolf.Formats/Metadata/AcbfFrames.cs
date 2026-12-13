using System.Globalization;

namespace StripWolf.Formats.Metadata;

/// <summary>Reads the shape of an ACBF <c>frame</c> (panel).</summary>
public static class AcbfFrames
{
    /// <summary>At most this many points are kept per frame.</summary>
    public const int MaxPointsPerFrame = 1_000;

    /// <summary>
    /// Parses a <c>points</c> attribute: <c>"x1,y1 x2,y2 ..."</c> in pixels of the page image, separated by any white space.
    /// Malformed or non-finite points are skipped; at most <see cref="MaxPointsPerFrame"/> are kept.
    /// </summary>
    public static List<AcbfPoint> ParsePoints(string? points)
    {
        var result = new List<AcbfPoint>();
        if (string.IsNullOrWhiteSpace(points))
        {
            return result;
        }

        foreach (var range in points.AsSpan().SplitAny(" \t\r\n"))
        {
            var pair = points.AsSpan(range);
            var comma = pair.IndexOf(',');
            if (pair.IsEmpty || comma < 0 || pair[(comma + 1)..].Contains(','))
            {
                continue;
            }
            if (double.TryParse(pair[..comma], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                double.TryParse(pair[(comma + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
                double.IsFinite(x) && double.IsFinite(y))
            {
                result.Add(new AcbfPoint(x, y));
                if (result.Count == MaxPointsPerFrame)
                {
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>Formats points for a <c>points</c> attribute, rounded to whole pixels.</summary>
    public static string FormatPoints(IEnumerable<AcbfPoint> points) =>
        string.Join(' ', points.Select(point => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(point.X):0},{Math.Round(point.Y):0}")));
}
