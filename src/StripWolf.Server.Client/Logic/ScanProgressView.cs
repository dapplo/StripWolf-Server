using StripWolf.Server.Client.Services;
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
        ScanPhases.Analyzing when scan.Kind == ScanKinds.Barcodes && scan.BarcodesTotal is > 0 and var barcodes => (Math.Min(scan.BarcodesDone, barcodes), barcodes),
        ScanPhases.Analyzing when scan.Kind == ScanKinds.Ocr && scan.OcrTotal is > 0 and var ocr => (Math.Min(scan.OcrDone, ocr), ocr),
        ScanPhases.Analyzing when scan.Kind == ScanKinds.Maintenance && scan.MaintenanceTotal is > 0 and var maintenance => (Math.Min(scan.MaintenanceDone, maintenance), maintenance),
        ScanPhases.Analyzing when scan.BooksTotal is > 0 and var total => (Math.Min(scan.BooksDone, total), total),
        ScanPhases.Done or ScanPhases.Failed or ScanPhases.Cancelled => (1, 1),
        _ => null,
    };

    /// <summary>Whole percent of the bar, null while indeterminate</summary>
    public static int? Percent(ScanProgressDto scan) => Bar(scan) is var (value, max) && max > 0 ? (int)Math.Floor(100.0 * value / max) : null;

    /// <summary>The navigation badge: the percentage of the analysis, else "…"</summary>
    public static string Badge(ScanProgressDto scan) => scan.Phase == ScanPhases.Analyzing && Percent(scan) is { } percent ? $"{percent}%" : "…";

    /// <summary>
    /// The running catch-up task (repeated pages, ACBF panels, details into files) with the books it has left and, once its speed is
    /// known, the time left ("Hashing repeated pages: 120 of 800 books left, about 12 min left"); null when none runs
    /// </summary>
    public static string? Maintenance(ScanProgressDto scan) =>
        scan.Maintenance is { } task && scan.MaintenanceTotal is > 0 and var total
            ? Text.Maintenance(task, scan.MaintenanceDone, total) + (scan.MaintenanceEtaSeconds is { } eta ? ", " + Text.TimeLeft(eta) : "")
            : null;

    /// <summary>The conversions counted for a scan: waiting, running, done and failed</summary>
    public static int ConversionsTotal(ScanProgressDto scan) => scan.ConversionsWaiting + scan.ConversionsRunning + scan.ConversionsDone + scan.ConversionsFailed;

    /// <summary>The ignored files list filtered to one library</summary>
    public static string IgnoredLink(string libraryId) => "admin/ignored?library=" + Uri.EscapeDataString(libraryId);

    /// <summary>True when a library's counts show conversion work that is not done yet (the list then refreshes them)</summary>
    public static bool Converting(LibraryCountsDto counts) =>
        counts.ConversionsWaiting + counts.ConversionsRunning > 0 || counts.ConversionsStartAfter is not null;
}
