using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

/// <summary>What the panel editor shows for a page in its page strip (docs/panels.md)</summary>
public enum PanelPageState
{
    /// <summary>No panels and nobody checked the page</summary>
    None,

    /// <summary>Panels nobody checked yet (a detection, or a person's unfinished edit)</summary>
    Unreviewed,

    /// <summary>Checked: from the comic's ACBF, or a person marked the page reviewed</summary>
    Reviewed,
}

/// <summary>
/// One page in the panel editor: its panels in reading order, whether it is reviewed, and the edits since it was last saved. Panels
/// are normalized to 0..1 of the page image, as the API sends them. Undo goes back through this page's own changes.
/// </summary>
public sealed class PanelEditorPage(int number, string source, bool reviewed, IReadOnlyList<PanelDto> panels)
{
    private readonly Stack<(IReadOnlyList<PanelDto> Panels, bool Reviewed)> _undo = new();

    public int Number { get; } = number;

    /// <summary>Where the stored panels came from (EDITED once this page was saved from the editor; empty: none stored)</summary>
    public string Source { get; private set; } = source;

    public bool Reviewed { get; private set; } = reviewed;

    public IReadOnlyList<PanelDto> Panels { get; private set; } = panels;

    /// <summary>Changed since the last save</summary>
    public bool Dirty { get; private set; }

    public bool CanUndo => _undo.Count > 0;

    public PanelPageState State => Reviewed ? PanelPageState.Reviewed : Panels.Count > 0 ? PanelPageState.Unreviewed : PanelPageState.None;

    /// <summary>A new list of panels (drawn, moved, sorted ...); false when nothing changed</summary>
    public bool SetPanels(IReadOnlyList<PanelDto> panels)
    {
        if (PanelOps.SameAs(panels, Panels))
        {
            return false;
        }
        _undo.Push((Panels, Reviewed));
        Panels = [.. panels];
        Dirty = true;
        return true;
    }

    public bool SetReviewed(bool reviewed)
    {
        if (reviewed == Reviewed)
        {
            return false;
        }
        _undo.Push((Panels, Reviewed));
        Reviewed = reviewed;
        Dirty = true;
        return true;
    }

    public bool Undo()
    {
        if (!_undo.TryPop(out var previous))
        {
            return false;
        }
        (Panels, Reviewed) = previous;
        Dirty = true;
        return true;
    }

    /// <summary>The server stored this state: <paramref name="savedPanels"/> and <paramref name="savedReviewed"/> are what it sent back</summary>
    public void Saved(string source, IReadOnlyList<PanelDto> savedPanels, bool savedReviewed)
    {
        Source = source;
        if (PanelOps.SameAs(savedPanels, Panels) && savedReviewed == Reviewed)
        {
            Dirty = false;
        }
    }

    /// <summary>The pages of a book in the editor, from <c>GET books/{id}/panels</c></summary>
    public static List<PanelEditorPage> ForBook(int pageCount, BookPanelsDto? panels)
    {
        var byNumber = (panels?.Pages ?? []).ToDictionary(page => page.Number);
        return [.. Enumerable.Range(1, Math.Max(0, pageCount)).Select(number => byNumber.TryGetValue(number, out var page)
            ? new PanelEditorPage(number, page.Source, page.Reviewed, [.. page.Panels])
            : new PanelEditorPage(number, "", false, []))];
    }
}

/// <summary>The panel editor's commands on a page's panels (the keys of PanelBench's label editor)</summary>
public static class PanelOps
{
    /// <summary>Panels narrower or lower than this part of the page are not kept (as on the server)</summary>
    public const double MinimumSize = 0.01;

    /// <summary>S: the whole page is one panel (a cover, a splash page)</summary>
    public static IReadOnlyList<PanelDto> WholePage() => [new PanelDto(0, 0, 1, 1, null)];

    /// <summary>
    /// O: reading order row by row, as the PanelBench editor: the topmost panel and every panel that crosses its vertical centre form
    /// a row, ordered left to right (right to left for manga)
    /// </summary>
    public static IReadOnlyList<PanelDto> SortRows(IReadOnlyList<PanelDto> panels, bool rightToLeft)
    {
        var remaining = panels.OrderBy(panel => panel.Y).ThenBy(panel => panel.X).ToList();
        var result = new List<PanelDto>(panels.Count);
        while (remaining.Count > 0)
        {
            var top = remaining[0];
            var centre = top.Y + top.Height / 2;
            var row = remaining.Where(panel => panel.Y < centre && panel.Y + panel.Height > centre).ToList();
            if (row.Count == 0)
            {
                row = [top];
            }
            row = rightToLeft ? [.. row.OrderByDescending(panel => panel.X + panel.Width)] : [.. row.OrderBy(panel => panel.X)];
            foreach (var panel in row)
            {
                result.Add(panel);
                remaining.Remove(panel);
            }
        }
        return result;
    }

    /// <summary>[ and ]: the selected panel one place earlier or later in the reading order; the new index of the selection</summary>
    public static (IReadOnlyList<PanelDto> Panels, int Selected) Move(IReadOnlyList<PanelDto> panels, int selected, int delta)
    {
        var target = selected + delta;
        if (selected < 0 || selected >= panels.Count || target < 0 || target >= panels.Count)
        {
            return (panels, selected);
        }
        var list = panels.ToList();
        (list[selected], list[target]) = (list[target], list[selected]);
        return (list, target);
    }

    /// <summary>Delete: the panels without the selected one</summary>
    public static IReadOnlyList<PanelDto> Remove(IReadOnlyList<PanelDto> panels, int selected) =>
        selected < 0 || selected >= panels.Count ? panels : [.. panels.Where((_, i) => i != selected)];

    /// <summary>
    /// Box to outline and back (the app's "Rectangle ↔ polygon"): a box becomes an outline of its four corners, clockwise from the top
    /// left, whose corners can then be moved one by one; an outline becomes its bounding box
    /// </summary>
    public static IReadOnlyList<PanelDto> ToggleOutline(IReadOnlyList<PanelDto> panels, int selected)
    {
        if (selected < 0 || selected >= panels.Count)
        {
            return panels;
        }
        var panel = panels[selected];
        var changed = panel.Points is { Count: >= 3 }
            ? panel with { Points = null }
            : panel with
            {
                Points =
                [
                    new PanelPointDto(panel.X, panel.Y), new PanelPointDto(panel.X + panel.Width, panel.Y),
                    new PanelPointDto(panel.X + panel.Width, panel.Y + panel.Height), new PanelPointDto(panel.X, panel.Y + panel.Height),
                ],
            };
        return [.. panels.Select((p, i) => i == selected ? changed : p)];
    }

    /// <summary>
    /// The panels the browser sent after a drag, made safe to store: clamped to the page, rounded to 4 decimals, panels smaller than
    /// <see cref="MinimumSize"/> dropped, outlines of fewer than 3 points removed
    /// </summary>
    public static IReadOnlyList<PanelDto> Clean(IEnumerable<PanelDto>? panels)
    {
        var result = new List<PanelDto>();
        foreach (var panel in panels ?? [])
        {
            if (panel is null || !double.IsFinite(panel.X) || !double.IsFinite(panel.Y) || !double.IsFinite(panel.Width) || !double.IsFinite(panel.Height))
            {
                continue;
            }
            var x = Round(Math.Clamp(panel.X, 0, 1));
            var y = Round(Math.Clamp(panel.Y, 0, 1));
            var width = Round(Math.Min(Math.Max(panel.Width, 0), 1 - x));
            var height = Round(Math.Min(Math.Max(panel.Height, 0), 1 - y));
            if (width < MinimumSize || height < MinimumSize)
            {
                continue;
            }
            var points = panel.Points is { Count: >= 3 } outline && outline.All(point => point is not null && double.IsFinite(point.X) && double.IsFinite(point.Y))
                ? outline.Select(point => new PanelPointDto(Round(Math.Clamp(point.X, 0, 1)), Round(Math.Clamp(point.Y, 0, 1)))).ToList()
                : null;
            result.Add(new PanelDto(x, y, width, height, points));
            if (result.Count == 200)
            {
                break;
            }
        }
        return result;
    }

    /// <summary>The same panels in the same order (outlines compared point by point)</summary>
    public static bool SameAs(IReadOnlyList<PanelDto> a, IReadOnlyList<PanelDto> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }
        for (var i = 0; i < a.Count; i++)
        {
            var (p, q) = (a[i], b[i]);
            if (!Near(p.X, q.X) || !Near(p.Y, q.Y) || !Near(p.Width, q.Width) || !Near(p.Height, q.Height)
                || (p.Points?.Count ?? 0) != (q.Points?.Count ?? 0))
            {
                return false;
            }
            for (var j = 0; j < (p.Points?.Count ?? 0); j++)
            {
                if (!Near(p.Points![j].X, q.Points![j].X) || !Near(p.Points[j].Y, q.Points[j].Y))
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>The next page after <paramref name="current"/> (1-based) that is not reviewed, wrapping around; null when all are</summary>
    public static int? NextUnreviewed(IReadOnlyList<PanelEditorPage> pages, int current)
    {
        for (var step = 1; step <= pages.Count; step++)
        {
            var page = pages[(current - 1 + step) % pages.Count];
            if (!page.Reviewed)
            {
                return page.Number;
            }
        }
        return null;
    }

    private static double Round(double value) => Math.Round(value, 4);

    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.00005;
}
