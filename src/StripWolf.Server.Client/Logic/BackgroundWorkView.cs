using StripWolf.Server.Client.Services;

namespace StripWolf.Server.Client.Logic;

/// <summary>How the server's background tasks are shown: the navigation dot's title and the list on the Libraries page</summary>
public static class BackgroundWorkView
{
    /// <summary>How many waiting tasks the list names before "and N more"</summary>
    public const int WaitingShown = 20;

    /// <summary>
    /// The navigation dot's title: the task types with their counts, the most frequent first ("Background work: Reading barcodes (3),
    /// Online catalogue lookup (2)"); the generic text while the counts are not known
    /// </summary>
    public static string Title(IReadOnlyDictionary<string, int> countByType)
    {
        if (countByType.Count == 0)
        {
            return Text.BackgroundWorkRunning;
        }
        var parts = countByType.Where(pair => pair.Value > 0)
            .OrderByDescending(pair => pair.Value).ThenBy(pair => Text.TaskType(pair.Key), StringComparer.CurrentCultureIgnoreCase)
            .Select(pair => pair.Value == 1 ? Text.TaskType(pair.Key) : $"{Text.TaskType(pair.Key)} ({pair.Value})");
        return Text.BackgroundWorkTitle(string.Join(", ", parts));
    }

    /// <summary>One task as a line: its type and the library it works on ("whole server" for a task of no library)</summary>
    public static (string Type, string Library) Line(BackgroundTaskDto task, IReadOnlyDictionary<string, string> libraryNames) =>
        (Text.TaskType(task.Type), task.LibraryId is null ? Text.BackgroundWorkServer : libraryNames.GetValueOrDefault(task.LibraryId, task.LibraryId));

    /// <summary>
    /// The tasks that work now: taken by a worker, neither held by an admin's pause nor waiting for other work (<see cref="Waiting"/>)
    /// </summary>
    public static IReadOnlyList<BackgroundTaskDto> Running(IEnumerable<BackgroundTaskDto> tasks) =>
        [.. tasks.Where(task => task is { Running: true, Paused: false, WaitingFor: null })];

    /// <summary>
    /// The waiting tasks as lines: those of one type and library together, with their number (metadata refreshes of 40 series are one
    /// line), where the first of them waits. First the ones a worker took that wait for other work (the searches for the conversions)
    /// </summary>
    public static IReadOnlyList<(BackgroundTaskDto Task, int Count)> Waiting(IEnumerable<BackgroundTaskDto> tasks) =>
        [.. tasks.Where(task => !task.Running || (task.WaitingFor is not null && !task.Paused)).GroupBy(task => (task.Type, task.LibraryId, task.WaitingFor)).Select(group => (group.First(), group.Count()))];

    /// <summary>What a waiting line says: how many tasks it stands for, or what it waits for and the books left ("after the conversions, 36 books left")</summary>
    public static string? WaitingProgress(BackgroundTaskDto task, int count, LibraryStatsDto? stats)
    {
        var left = count > 1 ? Text.BackgroundWorkTasks(count) : Left(task, stats);
        return task.WaitingFor is null ? left : left is null ? Text.BackgroundWorkAfterConversions : Text.BackgroundWorkAfterConversions + ", " + left;
    }

    /// <summary>The link to a library's card on the Libraries page (its heading <c>lib-{id}</c>), from a line of the background work</summary>
    public static string CardLink(string libraryId) => "admin/libraries#lib-" + Uri.EscapeDataString(libraryId);

    /// <summary>
    /// How far a running task is, from its library's progress (the type is already on the line, so only the counts): a scan or analysis
    /// with the files it found or has left to compare and the books it has left, the barcode and OCR searches and the catch-up tasks
    /// (repeated pages, ACBF panels, details into files, cropping wide covers, checking files again) with the books they have left, and the time left where
    /// it is known ("120 of 800 books left, about 12 min left"); null for a task that reports no progress (file hashing, the catalogue
    /// lookup) and before the task reports
    /// </summary>
    public static string? Progress(BackgroundTaskDto task, ScanProgressDto? scan)
    {
        // a catch-up task or a search reports on the library's last progress, also when that task (a scan) has ended
        if (!task.Running || scan is null)
        {
            return null;
        }
        return task.Type switch
        {
            "ScanLibrary" or "ScanChanges" or "AnalyzeLibrary" or "AnalyzePending" when scan.Running && IsScan(scan.Kind) => scan.Phase switch
            {
                ScanPhases.Discovering => Text.FilesFound(scan.FilesFound),
                ScanPhases.Comparing when scan.FilesFound > 0 => Text.FilesCompared(scan.FilesCompared, scan.FilesFound),
                ScanPhases.Analyzing when scan.BooksTotal is > 0 and var total => WithEta(Text.BooksOf(scan.BooksDone, total), scan.EtaSeconds),
                _ => null,
            },
            "ReadBarcodes" when scan.BarcodesTotal is > 0 and var total && scan.BarcodesDone < total => Text.BooksOf(scan.BarcodesDone, total),
            "ReadIsbnText" when scan.OcrTotal is > 0 and var total && scan.OcrDone < total => Text.BooksOf(scan.OcrDone, total),
            // its name does not say that it renames files, so its progress does
            "ConvertLibrary" when scan is { Maintenance: MaintenanceTasks.PlainNames, MaintenanceTotal: > 0 and var total }
                => WithEta(Text.Maintenance(MaintenanceTasks.PlainNames, scan.MaintenanceDone, total), scan.MaintenanceEtaSeconds),
            _ when scan.Maintenance is { } maintenance && TaskOf(maintenance) == task.Type && scan.MaintenanceTotal is > 0 and var total
                => WithEta(Text.BooksOf(scan.MaintenanceDone, total), scan.MaintenanceEtaSeconds),
            _ => null,
        };
    }

    /// <summary>
    /// The books a task still has to go through, from its library's totals: the analysis of the books not analyzed yet, the barcode and
    /// OCR searches and the online catalogue lookup, whose books are counted whether they run or wait ("36,927 books left"); null for the other types and when none is left
    /// </summary>
    public static string? Left(BackgroundTaskDto task, LibraryStatsDto? stats) => task.Type switch
    {
        "AnalyzePending" when stats?.BooksNotAnalyzedCount is > 0 and var left => Text.BooksLeft(left),
        "ReadBarcodes" when stats?.BooksBarcodePendingCount is > 0 and var left => Text.BooksLeft(left),
        "ReadIsbnText" when stats?.BooksOcrPendingCount is > 0 and var left => Text.BooksLeft(left),
        "LookupIsbn" when stats?.BooksIsbnLookupPendingCount is > 0 and var left => Text.BooksLeft(left),
        _ => null,
    };

    /// <summary>
    /// What is left in a library a helper searches, by search: "Reading barcodes: 2,312 books left", "OCR for ISBNs and UPCs: 82 books
    /// left" (without the searches that have none left)
    /// </summary>
    public static IReadOnlyList<string> HelperLeft(LibraryStatsDto? stats) =>
        [.. new[] { "ReadBarcodes", "ReadIsbnText" }
            .Select(type => (Type: type, Left: Left(new BackgroundTaskDto(type, stats?.LibraryId, true), stats)))
            .Where(search => search.Left is not null)
            .Select(search => Text.TaskType(search.Type) + ": " + search.Left)];

    /// <summary>What a helper does now: "48 books at hand, 43 books a minute" (the speed once it is known)</summary>
    public static string Helper(HelperDto helper) =>
        Text.HelperHolding(helper.Holding) + (helper.BooksPerMinute is { } speed ? ", " + Text.HelperSpeed(speed) : "");

    private static bool IsScan(string kind) => kind is ScanKinds.Scan or ScanKinds.DeepScan or ScanKinds.Analyze or ScanKinds.Changes;

    private static string WithEta(string count, double? etaSeconds) => etaSeconds is { } eta ? count + ", " + Text.TimeLeft(eta) : count;

    /// <summary>The task type that runs a catch-up task (<see cref="MaintenanceTasks"/>)</summary>
    private static string? TaskOf(string maintenance) => maintenance switch
    {
        MaintenanceTasks.PageChecksums or MaintenanceTasks.PageHashes => "HashPages",
        MaintenanceTasks.Panels => "ReadPanels",
        MaintenanceTasks.FileDetails => "WriteDetails",
        MaintenanceTasks.WideCovers => "CropWideCovers",
        MaintenanceTasks.OutdatedCovers => "RemakeCovers",
        MaintenanceTasks.CheckAgain => "CheckFilesAgain",
        MaintenanceTasks.ReplaceOriginals => "ReplaceOriginals",
        MaintenanceTasks.MoveIntoLibrary => "MoveIntoLibrary",
        MaintenanceTasks.ArrangeFiles => "ArrangeFiles",
        _ => null,
    };

    /// <summary>
    /// A library's conversions to CBZ (their own queue, shown among the tasks: running while one is converted, else waiting): "converting 1, 12 waiting"; null when none waits or runs
    /// </summary>
    public static string? Conversions(LibraryCountsDto counts) => (counts.ConversionsRunning > 0, counts.ConversionsWaiting) switch
    {
        (false, 0) => null,
        (true, 0) => Text.BackgroundWorkConverting,
        (false, var waiting) => Text.BackgroundWorkConversionsWaiting(waiting),
        (true, var waiting) => Text.BackgroundWorkConvertingAndWaiting(waiting),
    };
}
