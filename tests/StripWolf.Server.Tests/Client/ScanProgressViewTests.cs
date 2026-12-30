using StripWolf.Server.Contracts.Admin;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Client.Services;

namespace StripWolf.Server.Tests.Client;

/// <summary>How the browser shows a scan's progress: the bar per phase, the navigation badge, speeds and durations</summary>
public class ScanProgressViewTests
{
    private static ScanProgressDto Scan(string phase, int found = 0, int compared = 0, int? total = null, int done = 0) =>
        new("lib", ScanKinds.Scan, phase, phase is not (ScanPhases.Done or ScanPhases.Failed or ScanPhases.Cancelled), found, compared, total, done,
            0, 0, 0, 0, 0, 0, DateTime.UtcNow, null, 1, null, null, null, false, 2);

    [Fact]
    public void The_bar_is_indeterminate_while_the_work_ahead_is_unknown()
    {
        Assert.Null(ScanProgressView.Bar(Scan(ScanPhases.Discovering, found: 120)));
        Assert.Equal((30, 120), ScanProgressView.Bar(Scan(ScanPhases.Comparing, found: 120, compared: 30)));
        Assert.Equal((5, 20), ScanProgressView.Bar(Scan(ScanPhases.Analyzing, found: 120, compared: 120, total: 20, done: 5)));
        Assert.Null(ScanProgressView.Bar(Scan(ScanPhases.Analyzing, total: 0)));
        Assert.Null(ScanProgressView.Bar(Scan(ScanPhases.Finishing, total: 20, done: 20)));
        Assert.Equal((1, 1), ScanProgressView.Bar(Scan(ScanPhases.Done)));
    }

    [Fact]
    public void The_badge_shows_the_analysis_percentage()
    {
        Assert.Equal("25%", ScanProgressView.Badge(Scan(ScanPhases.Analyzing, total: 20, done: 5)));
        Assert.Equal("…", ScanProgressView.Badge(Scan(ScanPhases.Discovering, found: 3)));
        Assert.Equal("…", ScanProgressView.Badge(Scan(ScanPhases.Comparing, found: 10, compared: 5)));
        Assert.Equal(99, ScanProgressView.Percent(Scan(ScanPhases.Analyzing, total: 1000, done: 999)));
    }

    [Fact]
    public void Speeds_and_durations_read_naturally()
    {
        Assert.Equal("measuring speed…", Text.Speed(null, null));
        Assert.Equal("2.5 books/s · 40 MB/s", Text.Speed(2.5, 40 * 1024 * 1024));
        Assert.Equal("12 books/s", Text.Speed(12.4, 0));
        Assert.Equal("45 s", Text.Duration(45.2));
        Assert.Equal("2 min 00 s", Text.Duration(119.7));
        Assert.Equal("2 min 05 s", Text.Duration(125));
        Assert.Equal("1 h 01 min", Text.Duration(3660));
        Assert.Equal("about 3 min 20 s left", Text.TimeLeft(200));
        Assert.Equal("almost done", Text.TimeLeft(2));
        Assert.Equal("3,766 of 5,000 books left", Text.BooksOf(1234, 5000));
        Assert.Equal("0 of 5,000 books left", Text.BooksOf(5001, 5000));
        Assert.Equal("40 of 100 files left to compare", Text.FilesCompared(60, 100));
        Assert.Equal("Reading barcodes: 7 of 10 left", Text.ReadingBarcodes(3, 10));
    }

    [Fact]
    public void Conversions_and_ignored_books_are_counted_for_the_panel()
    {
        var scan = Scan(ScanPhases.Done) with { ConversionsWaiting = 3, ConversionsRunning = 1, ConversionsDone = 5, ConversionsFailed = 1, BooksIgnored = 2 };
        Assert.Equal(10, ScanProgressView.ConversionsTotal(scan));
        Assert.Equal(0, ScanProgressView.ConversionsTotal(Scan(ScanPhases.Done)));
        Assert.Equal("4 of 10 left to convert to CBZ", Text.ScanConversions(scan.ConversionsWaiting + scan.ConversionsRunning, ScanProgressView.ConversionsTotal(scan), scan.ConversionsDone));
        Assert.Equal("5 converted to CBZ", Text.ScanConversions(0, 6, 5));
        Assert.Equal("2 ignored", Text.ScanIgnored(scan.BooksIgnored));
        Assert.Equal("Converting Alpha 001: page 12 of 48", Text.ConversionCurrent("Alpha 001", 12, 48));
        Assert.Equal("Converting", Text.ConversionCurrent(null, 0, 0));
        Assert.Equal("took 12 min 05 s · 23 s per book", Text.ConversionsTook(725, 23));
        Assert.Equal("converting for 40 s", Text.ConversionsRunningFor(40, null));
        Assert.Equal("admin/libraries?tab=ignored&library=a%20b", ScanProgressView.IgnoredLink("a b"));

        var idle = new LibraryCountsDto("lib", 0, 0, 2, 40, 38, 0, 3, 1, 0);
        Assert.False(ScanProgressView.Converting(idle));
        Assert.True(ScanProgressView.Converting(idle with { ConversionsWaiting = 1 }));
        Assert.True(ScanProgressView.Converting(idle with { ConversionsRunning = 1 }));
        Assert.True(ScanProgressView.Converting(idle with { ConversionsStartAfter = ConversionStartsAfter.Hashing }));
        Assert.Equal("starts after file hashing", Text.ConversionsStartAfter(ConversionStartsAfter.Hashing));
        Assert.Equal("starts after the tasks ahead", Text.ConversionsStartAfter(ConversionStartsAfter.Tasks));
        Assert.Equal("2 of 40 books left to convert", Text.LibraryConverted(idle.Converted, idle.Convertible));
        Assert.Equal("40 converted, none left", Text.LibraryConverted(40, 40));
        Assert.Equal("1 needs a look", Text.LibraryNeedsALook(1));
        Assert.Equal("1,234 kept out of the catalogue", Text.LibraryIgnored(1234));
    }

    [Fact]
    public void The_background_work_title_names_the_task_types_most_frequent_first()
    {
        Assert.Equal(Text.BackgroundWorkRunning, BackgroundWorkView.Title(new Dictionary<string, int>()));
        Assert.Equal("Background work: Reading barcodes (3), Online catalogue lookup",
            BackgroundWorkView.Title(new Dictionary<string, int> { ["LookupIsbn"] = 1, ["ReadBarcodes"] = 3 }));
        var names = new Dictionary<string, string> { ["en"] = "English" };
        Assert.Equal(("Online catalogue lookup", "English"), BackgroundWorkView.Line(new BackgroundTaskDto("LookupIsbn", "en", true), names));
        Assert.Equal(("Database maintenance", "whole server"), BackgroundWorkView.Line(new BackgroundTaskDto("Maintenance", null, false), names));
        Assert.Equal("Other task", Text.TaskType("SomethingNew"));
    }

    [Fact]
    public void Every_server_task_type_has_a_name_in_the_task_list()
    {
        // the names the queue reports (TaskQueue.TypeName): a new task type without a TaskType_ key showed as "Other task"
        var types = typeof(StripWolf.Server.Application.Scanning.ServerTask).Assembly.GetTypes()
            .Where(type => type.IsSubclassOf(typeof(StripWolf.Server.Application.Scanning.ServerTask)) && !type.IsAbstract)
            .Select(type => type.Name.EndsWith("Task", StringComparison.Ordinal) ? type.Name[..^4] : type.Name)
            .ToList();
        Assert.Contains("CropWideCovers", types);
        Assert.All(types, type => Assert.NotEqual(Text.TaskType("SomethingNew"), Text.TaskType(type)));
        Assert.All(types, type => Assert.False(string.IsNullOrEmpty(Text.TaskHint(type)), $"{type} has no TaskHint_ text"));
    }

    [Fact]
    public void A_waiting_search_shows_the_books_it_has_left()
    {
        var stats = Stats with { BooksBarcodePendingCount = 36927, BooksOcrPendingCount = 1 };
        Assert.Equal("36,927 books left", BackgroundWorkView.Left(new BackgroundTaskDto("ReadBarcodes", "lib", false), stats));
        Assert.Equal("1 book left", BackgroundWorkView.Left(new BackgroundTaskDto("ReadIsbnText", "lib", false), stats));
        Assert.Equal("7 books left", BackgroundWorkView.Left(new BackgroundTaskDto("LookupIsbn", "lib", true), stats with { BooksIsbnLookupPendingCount = 7 }));
        Assert.Equal("340 books left", BackgroundWorkView.Left(new BackgroundTaskDto("AnalyzePending", "lib", false), stats with { BooksNotAnalyzedCount = 340 }));
        Assert.Null(BackgroundWorkView.Left(new BackgroundTaskDto("HashPages", "lib", false), stats));
        Assert.Null(BackgroundWorkView.Left(new BackgroundTaskDto("ReadBarcodes", "lib", false), Stats));
        Assert.Null(BackgroundWorkView.Left(new BackgroundTaskDto("ReadBarcodes", "lib", false), null));
    }

    [Fact]
    public void Waiting_tasks_of_one_type_and_library_are_one_line_with_their_number()
    {
        var refresh = new BackgroundTaskDto("RefreshSeriesMetadata", "lib", false);
        var hash = new BackgroundTaskDto("HashLibrary", "lib", false);
        var other = refresh with { LibraryId = "other" };
        Assert.Equal([(refresh, 3), (hash, 1), (other, 1)],
            BackgroundWorkView.Waiting([refresh with { Running = true }, refresh, hash, refresh, other, refresh]));
        Assert.Equal("3 tasks", Text.BackgroundWorkTasks(3));
    }

    [Fact]
    public void A_search_that_waits_for_the_conversions_is_listed_as_waiting()
    {
        var search = new BackgroundTaskDto("ReadBarcodes", "lib", true, WaitingFor: "CONVERSIONS");
        var lookup = new BackgroundTaskDto("LookupIsbn", "lib", true);
        var queued = new BackgroundTaskDto("HashPages", "lib", false);
        Assert.Equal([lookup], BackgroundWorkView.Running([search, lookup, queued]));
        Assert.Equal([(search, 1), (queued, 1)], BackgroundWorkView.Waiting([search, lookup, queued]));
        Assert.Equal("after the conversions, 36 books left", BackgroundWorkView.WaitingProgress(search, 1, Stats with { BooksBarcodePendingCount = 36 }));
        Assert.Equal("after the conversions", BackgroundWorkView.WaitingProgress(search, 1, null));
        Assert.Null(BackgroundWorkView.WaitingProgress(queued, 1, Stats));
        // a pause of an admin holds it either way: it is listed as paused only
        var paused = search with { Paused = true };
        Assert.Empty(BackgroundWorkView.Running([paused]));
        Assert.Empty(BackgroundWorkView.Waiting([paused]));
    }

    [Fact]
    public void A_working_helper_shows_its_books_and_speed()
    {
        var helper = new HelperDto("h", "GEN13", DateTime.UnixEpoch, null, "WORKING", null, 48, 667, 40, 42.9);
        Assert.Equal($"{Text.HelperHolding(48)}, {Text.HelperSpeed(42.9)}", BackgroundWorkView.Helper(helper));
        Assert.Equal(Text.HelperHolding(48), BackgroundWorkView.Helper(helper with { BooksPerMinute = null }));
        Assert.Equal(["Reading barcodes: 2,312 books left", "OCR for ISBNs and UPCs: 82 books left"],
            BackgroundWorkView.HelperLeft(Stats with { BooksBarcodePendingCount = 2312, BooksOcrPendingCount = 82 }));
        Assert.Empty(BackgroundWorkView.HelperLeft(Stats));
        Assert.Empty(BackgroundWorkView.HelperLeft(null));
    }

    private static LibraryStatsDto Stats { get; } = new("lib", 1, 10, 100, 1000, 0, 0, 10, 0, 0, 0, null, null);

    [Fact]
    public void A_running_catch_up_task_shows_the_books_and_the_time_left()
    {
        var scan = Scan(ScanPhases.Done) with { Running = false };
        var hashing = scan with { Maintenance = MaintenanceTasks.PageHashes, MaintenanceDone = 200, MaintenanceTotal = 1000, MaintenanceEtaSeconds = 4000 };
        var task = new BackgroundTaskDto("HashPages", "lib", true);

        Assert.Equal("800 of 1,000 books left, about 1 h 06 min left", BackgroundWorkView.Progress(task, hashing));
        Assert.Equal("1,000 of 1,000 books left",
            BackgroundWorkView.Progress(task, scan with { Maintenance = MaintenanceTasks.PageChecksums, MaintenanceTotal = 1000 }));
        // not before the task reports, not for a waiting task, not for another task type
        Assert.Null(BackgroundWorkView.Progress(task, scan));
        Assert.Null(BackgroundWorkView.Progress(task, null));
        Assert.Null(BackgroundWorkView.Progress(task with { Running = false }, hashing));
        Assert.Equal("Giving converted files their plain name: 1,741 of 2,241 left",
            BackgroundWorkView.Progress(new BackgroundTaskDto("ConvertLibrary", "lib", true), scan with { Maintenance = MaintenanceTasks.PlainNames, MaintenanceDone = 500, MaintenanceTotal = 2241 }));
        Assert.Null(BackgroundWorkView.Progress(new BackgroundTaskDto("ReadPanels", "lib", true), hashing));
        Assert.Equal("5 of 10 books left",
            BackgroundWorkView.Progress(new BackgroundTaskDto("WriteDetails", "lib", true), scan with { Maintenance = MaintenanceTasks.FileDetails, MaintenanceDone = 5, MaintenanceTotal = 10 }));
        Assert.Equal("30 of 40 books left",
            BackgroundWorkView.Progress(new BackgroundTaskDto("CropWideCovers", "lib", true), scan with { Maintenance = MaintenanceTasks.WideCovers, MaintenanceDone = 10, MaintenanceTotal = 40 }));
        Assert.Equal("Cropping wide covers: 30 of 40 books left", Text.Maintenance(MaintenanceTasks.WideCovers, 10, 40));
        Assert.Equal("Writing details into files", Text.TaskType("WriteDetails"));
        Assert.Equal("254 of 340 books left, about 8 min 00 s left",
            BackgroundWorkView.Progress(new BackgroundTaskDto("CheckFilesAgain", "lib", true), scan with { Maintenance = MaintenanceTasks.CheckAgain, MaintenanceDone = 86, MaintenanceTotal = 340, MaintenanceEtaSeconds = 480 }));
        Assert.Equal("Checking files again: 254 of 340 left", Text.Maintenance(MaintenanceTasks.CheckAgain, 86, 340));
    }

    [Fact]
    public void Scans_and_searches_show_their_counts_on_their_line()
    {
        var analyzing = Scan(ScanPhases.Analyzing) with { BooksDone = 25, BooksTotal = 100, EtaSeconds = null };
        Assert.Equal("75 of 100 books left", BackgroundWorkView.Progress(new BackgroundTaskDto("ScanLibrary", "lib", true), analyzing));
        Assert.Equal("75 of 100 books left",
            BackgroundWorkView.Progress(new BackgroundTaskDto("AnalyzePending", "lib", true), analyzing with { Kind = ScanKinds.Analyze }));
        Assert.Equal("4 of 10 files left to compare",
            BackgroundWorkView.Progress(new BackgroundTaskDto("ScanChanges", "lib", true), Scan(ScanPhases.Comparing) with { FilesFound = 10, FilesCompared = 6 }));
        var ended = Scan(ScanPhases.Done) with { Running = false, BarcodesTotal = 50, BarcodesDone = 20, OcrTotal = 9, OcrDone = 9 };
        Assert.Equal("30 of 50 books left", BackgroundWorkView.Progress(new BackgroundTaskDto("ReadBarcodes", "lib", true), ended));
        // a search that has read everything, a finished scan, and a task that reports nothing show no count
        Assert.Null(BackgroundWorkView.Progress(new BackgroundTaskDto("ReadIsbnText", "lib", true), ended));
        Assert.Null(BackgroundWorkView.Progress(new BackgroundTaskDto("ScanLibrary", "lib", true), ended));
        Assert.Null(BackgroundWorkView.Progress(new BackgroundTaskDto("HashLibrary", "lib", true), analyzing));
        Assert.Equal("admin/libraries#lib-lib", BackgroundWorkView.CardLink("lib"));
    }

    [Fact]
    public void Conversions_show_beside_the_tasks_per_library()
    {
        static LibraryCountsDto Counts(int waiting, int running) => new("lib", waiting, running, 0, 0, 0, 0, 0, 0, 0, null);
        Assert.Null(BackgroundWorkView.Conversions(Counts(0, 0)));
        Assert.Equal("converting 1", BackgroundWorkView.Conversions(Counts(0, 1)));
        Assert.Equal("12 waiting", BackgroundWorkView.Conversions(Counts(12, 0)));
        Assert.Equal("converting 1, 1,200 waiting", BackgroundWorkView.Conversions(Counts(1200, 1)));
    }
}
