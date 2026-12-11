using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

/// <summary>How a scan's progress is shown: the bar and the short form of the navigation</summary>
public static class ScanProgressView
{
    /// <summary>
    /// The bar: comparing counts files, analyzing counts books; null (an indeterminate bar) while the work ahead is not known
    /// (looking for files) and while finishing
    /// </summary>
    public static (int Value, int Max)? Bar(ScanProgressDto scan) => scan.Phase switch
    {
        ScanPhases.Comparing when scan.FilesFound > 0 => (Math.Min(scan.FilesCompared, scan.FilesFound), scan.FilesFound),
        ScanPhases.Analyzing when scan.BooksTotal is > 0 and var total => (Math.Min(scan.BooksDone, total), total),
        ScanPhases.Done or ScanPhases.Failed or ScanPhases.Cancelled => (1, 1),
        _ => null,
    };

    /// <summary>Whole percent of the bar, null while indeterminate</summary>
    public static int? Percent(ScanProgressDto scan) => Bar(scan) is var (value, max) && max > 0 ? (int)Math.Floor(100.0 * value / max) : null;

    /// <summary>The navigation badge: the percentage of the analysis, else "…"</summary>
    public static string Badge(ScanProgressDto scan) => scan.Phase == ScanPhases.Analyzing && Percent(scan) is { } percent ? $"{percent}%" : "…";
}
