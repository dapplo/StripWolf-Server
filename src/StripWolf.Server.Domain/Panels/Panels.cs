using System.Globalization;
using System.Text;
using StripWolf.Formats.Metadata;

namespace StripWolf.Server.Domain.Panels;

/// <summary>A point of a panel outline, normalized to 0..1 of the page (x to the right, y down).</summary>
public readonly record struct PanelPoint(double X, double Y);

/// <summary>
/// One panel of a page, normalized to 0..1 of the page so it survives resizing and conversion: its bounding box, and for a panel that
/// is no axis-aligned rectangle (an ACBF frame with a slanted or irregular outline) the outline itself. Panels are kept in reading
/// order (docs/panels.md).
/// </summary>
public sealed record Panel(double X, double Y, double Width, double Height, IReadOnlyList<PanelPoint>? Polygon = null);

/// <summary>Where the panels of a page come from, as stored in <c>page_panel.source</c> and returned by the API.</summary>
public static class PanelSources
{
    /// <summary>The frames of the comic's own ACBF document: the author's panels, counted as reviewed.</summary>
    public const string Acbf = "ACBF";

    /// <summary>Found by the panel detection, not checked by anybody (not stored yet: the detection comes later).</summary>
    public const string Detected = "DETECTED";

    /// <summary>Drawn or corrected by a person in the panel editor (reviewed once the person says so).</summary>
    public const string Edited = "EDITED";

    /// <summary>The rank of a source: a page keeps the panels of the higher one (a person's edit beats ACBF, ACBF beats a detection).</summary>
    public static int Rank(string source) => source switch
    {
        Edited => 3,
        Acbf => 2,
        Detected => 1,
        _ => 0,
    };
}

/// <summary>The panels of one page of a book.</summary>
/// <param name="Number">1-based page number.</param>
/// <param name="Source">One of <see cref="PanelSources"/>.</param>
/// <param name="Reviewed">A person checked them, or they came from ACBF.</param>
/// <param name="Panels">In reading order.</param>
public sealed record PagePanels(int Number, string Source, bool Reviewed, IReadOnlyList<Panel> Panels);

/// <summary>
/// Turns the frames of an ACBF page (polygons in pixels of the page image) into normalized panels, like the StripWolf app's
/// <c>AcbfService.ToPagePanelInfo</c>: clamped to the page, frames smaller than 1% of the page width or height dropped.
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
/// The compact text form of a page's panels in <c>page_panel.panels</c>: panels separated by <c>;</c>, each <c>x,y,w,h</c> and for a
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

/// <summary>
/// Checks the panels a person sent for a page (<c>PUT books/{id}/panels/{number}</c>): every number finite and within 0..1 (a little
/// over is clamped), boxes at least <see cref="AcbfPanels.MinimumSize"/> wide and high, at most <see cref="AcbfPanels.MaxPanelsPerPage"/>
/// panels and <see cref="MaxPoints"/> outline points; an outline of fewer than 3 points is dropped (the panel stays a rectangle).
/// </summary>
public static class PanelEdits
{
    /// <summary>At most this many points per panel outline: as many as a file's frame may bring, so a panel read from a file can be saved back</summary>
    public const int MaxPoints = AcbfFrames.MaxPointsPerFrame;

    /// <summary>How far past the page edge a value may be before it is refused rather than clamped (a drag that ended outside)</summary>
    private const double Slack = 0.01;

    /// <summary>The panels to store, or an error message in English for a 400</summary>
    public static (IReadOnlyList<Panel>? Panels, string? Error) Clean(IReadOnlyList<Panel>? panels)
    {
        if (panels is null)
        {
            return ([], null);
        }
        if (panels.Count > AcbfPanels.MaxPanelsPerPage)
        {
            return (null, $"At most {AcbfPanels.MaxPanelsPerPage} panels per page");
        }
        var result = new List<Panel>(panels.Count);
        foreach (var panel in panels)
        {
            if (panel is null || !Within(panel.X) || !Within(panel.Y) || !Within(panel.Width) || !Within(panel.Height))
            {
                return (null, "Panel coordinates are numbers from 0 to 1");
            }
            var x = Math.Clamp(panel.X, 0, 1);
            var y = Math.Clamp(panel.Y, 0, 1);
            var width = Math.Min(Math.Clamp(panel.Width, 0, 1), 1 - x);
            var height = Math.Min(Math.Clamp(panel.Height, 0, 1), 1 - y);
            if (width < AcbfPanels.MinimumSize || height < AcbfPanels.MinimumSize)
            {
                return (null, "A panel must be at least 1% of the page wide and high");
            }
            List<PanelPoint>? polygon = null;
            if (panel.Polygon is { Count: > 0 } points)
            {
                if (points.Count > MaxPoints)
                {
                    return (null, $"At most {MaxPoints} points per panel outline");
                }
                if (points.Any(point => !Within(point.X) || !Within(point.Y)))
                {
                    return (null, "Panel coordinates are numbers from 0 to 1");
                }
                polygon = points.Count >= 3 ? [.. points.Select(point => new PanelPoint(Math.Clamp(point.X, 0, 1), Math.Clamp(point.Y, 0, 1)))] : null;
            }
            result.Add(new Panel(x, y, width, height, polygon));
        }
        return (result, null);
    }

    private static bool Within(double value) => double.IsFinite(value) && value >= -Slack && value <= 1 + Slack;
}
