using System.Globalization;
using System.Text;
using StripWolf.Formats.Metadata;

namespace StripWolf.Formats.Panels;

/// <summary>A point of a panel outline, normalized to 0..1 of the page (x to the right, y down).</summary>
public readonly record struct PanelPoint(double X, double Y);

/// <summary>
/// One panel of a page, normalized to 0..1 of the page so it survives resizing and conversion: its bounding box, and for a panel that
/// is no axis-aligned rectangle (an ACBF frame with a slanted or irregular outline) the outline itself. Panels are kept in reading
/// order (the server's docs/panels.md).
/// </summary>
public sealed record Panel(double X, double Y, double Width, double Height, IReadOnlyList<PanelPoint>? Polygon = null);

/// <summary>
/// Turns the frames of an ACBF page (polygons in pixels of the page image) into normalized panels, the same way in the server and the StripWolf app: clamped to the page, frames smaller than 1% of the page width or height dropped.
/// </summary>
public static class AcbfPanels
{
    /// <summary>Frames smaller than this part of the page width or height are ignored (a stray point), as in the app</summary>
    public const double MinimumSize = 0.01;

    /// <summary>At most this many panels are kept per page</summary>
    public const int MaxPanelsPerPage = 200;

    /// <summary>The panels of the frames, in their order; empty when the page size is unknown or no frame is usable</summary>
    public static IReadOnlyList<Panel> FromFrames(IReadOnlyList<AcbfFrame> frames, int? imageWidth, int? imageHeight)
    {
        if (frames.Count == 0 || imageWidth is not > 0 || imageHeight is not > 0)
        {
            return [];
        }
        double width = imageWidth.Value, height = imageHeight.Value;
        var result = new List<Panel>();
        foreach (var frame in frames)
        {
            if (frame.Points.Count < 2)
            {
                continue;
            }
            var points = frame.Points
                .Select(point => new PanelPoint(Clamp(point.X / width), Clamp(point.Y / height)))
                .ToList();
            var left = points.Min(point => point.X);
            var top = points.Min(point => point.Y);
            var right = points.Max(point => point.X);
            var bottom = points.Max(point => point.Y);
            if (right - left < MinimumSize || bottom - top < MinimumSize)
            {
                continue;
            }
            result.Add(new Panel(left, top, right - left, bottom - top, IsRectangle(points, left, top, right, bottom) ? null : points));
            if (result.Count == MaxPanelsPerPage)
            {
                break;
            }
        }
        return result;
    }

    /// <summary>
    /// The ACBF frames of panels for a page of the given size in pixels (the opposite of <see cref="FromFrames"/>): a panel with an outline
    /// becomes its polygon, the others the four corners of their box, clockwise from the top left
    /// </summary>
    public static IReadOnlyList<AcbfFrame> ToFrames(IReadOnlyList<Panel> panels, int imageWidth, int imageHeight)
    {
        ArgumentNullException.ThrowIfNull(panels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageHeight);
        return panels.Select(panel => panel.Polygon is { Count: >= 3 } polygon
                ? new AcbfFrame(polygon.Select(point => new AcbfPoint(Clamp(point.X) * imageWidth, Clamp(point.Y) * imageHeight)).ToList())
                : AcbfFrame.Rectangle(Clamp(panel.X) * imageWidth, Clamp(panel.Y) * imageHeight,
                    Clamp(panel.X + panel.Width) * imageWidth, Clamp(panel.Y + panel.Height) * imageHeight))
            .ToList();
    }

    private static double Clamp(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    /// <summary>An outline of only the corners of its bounding box (an ACBF rectangle, written as 4 points) needs no polygon</summary>
    private static bool IsRectangle(List<PanelPoint> points, double left, double top, double right, double bottom)
    {
        const double tolerance = 0.002;
        static bool Near(double a, double b) => Math.Abs(a - b) <= tolerance;
        return points.Count <= 5 && points.TrueForAll(point =>
            (Near(point.X, left) || Near(point.X, right)) && (Near(point.Y, top) || Near(point.Y, bottom)));
    }
}

/// <summary>
/// The compact text form of a page's panels (the server's <c>page_panel.panels</c>, the app's stored panel fixes): panels separated by <c>;</c>, each <c>x,y,w,h</c> and for a
/// polygon <c>|x y x y ...</c> after it; numbers invariant, rounded to 4 decimals (0.1 pixel on a 1,600-pixel page). Malformed parts are
/// skipped when reading.
/// </summary>
public static class PanelCodec
{
    public static string Encode(IReadOnlyList<Panel> panels)
    {
        var text = new StringBuilder();
        foreach (var panel in panels)
        {
            if (text.Length > 0)
            {
                text.Append(';');
            }
            Append(text, panel.X).Append(',');
            Append(text, panel.Y).Append(',');
            Append(text, panel.Width).Append(',');
            Append(text, panel.Height);
            if (panel.Polygon is { Count: > 0 } polygon)
            {
                text.Append('|');
                for (var i = 0; i < polygon.Count; i++)
                {
                    if (i > 0)
                    {
                        text.Append(' ');
                    }
                    Append(text, polygon[i].X).Append(' ');
                    Append(text, polygon[i].Y);
                }
            }
        }
        return text.ToString();
    }

    public static IReadOnlyList<Panel> Decode(string? text)
    {
        var result = new List<Panel>();
        if (string.IsNullOrEmpty(text))
        {
            return result;
        }
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var bar = part.IndexOf('|', StringComparison.Ordinal);
            var box = (bar < 0 ? part : part[..bar]).Split(',');
            if (box.Length != 4 || !TryParse(box[0], out var x) || !TryParse(box[1], out var y) || !TryParse(box[2], out var w) || !TryParse(box[3], out var h))
            {
                continue;
            }
            List<PanelPoint>? polygon = null;
            if (bar >= 0)
            {
                var numbers = part[(bar + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                polygon = [];
                for (var i = 0; i + 1 < numbers.Length; i += 2)
                {
                    if (TryParse(numbers[i], out var px) && TryParse(numbers[i + 1], out var py))
                    {
                        polygon.Add(new PanelPoint(px, py));
                    }
                }
                if (polygon.Count < 3)
                {
                    polygon = null;
                }
            }
            result.Add(new Panel(x, y, w, h, polygon));
        }
        return result;
    }

    private static StringBuilder Append(StringBuilder text, double value) =>
        text.Append(Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture));

    private static bool TryParse(string value, out double result) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result) && result is >= 0 and <= 1;
}
