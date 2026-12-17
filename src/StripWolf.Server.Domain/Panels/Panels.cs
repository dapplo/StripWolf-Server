using StripWolf.Formats.Metadata;
using StripWolf.Formats.Panels;

namespace StripWolf.Server.Domain.Panels;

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
