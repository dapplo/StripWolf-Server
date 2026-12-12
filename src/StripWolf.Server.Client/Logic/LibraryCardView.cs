using System.Globalization;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

/// <summary>The wording of a library card on "Manage libraries": its settings and totals as short labelled values</summary>
public static class LibraryCardView
{
    private static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>When the library is scanned on its own: the interval (Komga's <c>scanInterval</c>) and the scan at server start</summary>
    public static string Schedule(ScanInterval interval, bool onStartup)
    {
        var text = interval switch
        {
            ScanInterval.Disabled => "Manual only",
            ScanInterval.Hourly => "Every hour",
            ScanInterval.Every6H => "Every 6 hours",
            ScanInterval.Every12H => "Every 12 hours",
            ScanInterval.Daily => "Daily",
            ScanInterval.Weekly => "Weekly",
            _ => interval.ToString(),
        };
        return !onStartup ? text : interval == ScanInterval.Disabled ? "At server start only" : text + ", and at server start";
    }

    /// <summary>A settle time in words: "45 s", "1 min", "1 min 30 s", "1 h"</summary>
    public static string Seconds(int seconds) => seconds switch
    {
        < 60 => $"{seconds} s",
        < 3600 when seconds % 60 == 0 => $"{seconds / 60} min",
        < 3600 => $"{seconds / 60} min {seconds % 60} s",
        _ when seconds % 3600 == 0 => $"{seconds / 3600} h",
        _ => $"{seconds / 3600} h {seconds % 3600 / 60} min",
    };

    /// <summary>The file watcher: off, or on with the time a folder must be quiet before its changes are imported</summary>
    public static string Watching(bool watch, int settleSeconds) => watch ? $"On, imports changes after {Seconds(settleSeconds)} of quiet" : "Off";

    /// <summary>Which files the scan takes: comic archives, PDF, EPUB, and whether text books are listed</summary>
    public static string Formats(LibraryDto library)
    {
        var formats = new List<string>();
        if (library.ScanCbx)
        {
            formats.Add("CBZ, CBR, CB7, CBT, ACBF");
        }
        if (library.ScanPdf)
        {
            formats.Add("PDF");
        }
        if (library.ScanEpub)
        {
            formats.Add("EPUB");
        }
        if (formats.Count == 0)
        {
            return "None";
        }
        var text = string.Join(", ", formats);
        return library.ScanPdf || library.ScanEpub ? text + (library.IncludeTextBooks ? "; text books listed" : "; text books kept out") : text;
    }

    /// <summary>
    /// What is converted to CBZ and where it goes: the library's write folder (<c>convertToCbz</c>; its root when writable and there is
    /// none), or the server's cache (read faster, nothing stored in the library)
    /// </summary>
    public static string Conversion(LibraryDto library)
    {
        var what = new List<string> { "PDFs", "comic EPUBs", "ACBF files" };
        if (library.ConvertSolidArchives)
        {
            what.Add("solid CBR/CB7");
        }
        if (library.ConvertToCbz && library.ConvertTextBooks && library.IncludeTextBooks)
        {
            what.Add("text PDFs");
        }
        var list = what.Count == 2 ? $"{what[0]} and {what[1]}" : string.Join(", ", what[..^1]) + " and " + what[^1];
        if (library.ConvertToCbz && (library.WritePath is not null || library.Writable))
        {
            var place = library.WritePath is { Length: > 0 } path ? path : library.WritePath is not null ? "the write folder" : "the root";
            return $"{list} to CBZ, stored in {place} for the same books";
        }
        if (library.ConvertToCbz)
        {
            return $"{list} to CBZ in the server's cache only (no write folder)";
        }
        return $"{list} to CBZ in the server's cache only";
    }

    /// <summary>The metadata a scan imports, as a short list ("ComicInfo, EPUB, local artwork"), or "None"</summary>
    public static string Metadata(LibraryDto library)
    {
        var parts = new List<string>();
        if (library.ImportComicInfoBook || library.ImportComicInfoSeries || library.ImportComicInfoCollection || library.ImportComicInfoReadList)
        {
            parts.Add("ComicInfo");
        }
        if (library.ImportEpubBook || library.ImportEpubSeries)
        {
            parts.Add("EPUB");
        }
        if (library.ImportLocalArtwork)
        {
            parts.Add("local artwork");
        }
        if (library.ImportBarcodeIsbn)
        {
            parts.Add("barcode ISBN");
        }
        if (library.ImportOcrIsbn)
        {
            parts.Add("imprint ISBN (OCR)");
        }
        if (library.LookupIsbnMetadata)
        {
            parts.Add("ISBN lookup");
        }
        return parts.Count == 0 ? "None" : string.Join(", ", parts);
    }

    /// <summary>
    /// Where the ISBNs of the library's books come from ("12 from ComicInfo, 3 from barcode, 40 without"), plus the back covers still
    /// to read; null for a library without books
    /// </summary>
    public static string? Isbns(LibraryStatsDto stats)
    {
        if (stats.BooksCount == 0)
        {
            return null;
        }
        var text = $"{N(stats.BooksIsbnComicInfoCount)} from ComicInfo, {N(stats.BooksIsbnBarcodeCount)} from barcode"
            + (stats.BooksIsbnOcrCount > 0 ? $", {N(stats.BooksIsbnOcrCount)} from imprint (OCR)" : "")
            + (stats.BooksIsbnUserCount > 0 ? $", {N(stats.BooksIsbnUserCount)} edited" : "")
            + $", {N(stats.BooksWithoutIsbnCount)} without";
        if (stats.BooksBarcodePendingCount > 0)
        {
            text += stats.BooksBarcodePendingCount == 1 ? " (1 back cover still to read)" : $" ({N(stats.BooksBarcodePendingCount)} back covers still to read)";
        }
        if (stats.BooksOcrPendingCount > 0)
        {
            text += stats.BooksOcrPendingCount == 1 ? " (1 imprint still to read)" : $" ({N(stats.BooksOcrPendingCount)} imprints still to read)";
        }
        if (stats.BooksIsbnLookupPendingCount > 0)
        {
            text += stats.BooksIsbnLookupPendingCount == 1 ? " (1 ISBN still to look up)" : $" ({N(stats.BooksIsbnLookupPendingCount)} ISBNs still to look up)";
        }
        return text;
    }

    /// <summary>The duplicates page filtered to one library</summary>
    public static string DuplicatesLink(string libraryId) => "admin/duplicates?library=" + Uri.EscapeDataString(libraryId);

    /// <summary>How long ago, in a few words: "just now", "5 min ago", "3 h ago", "2 days ago"</summary>
    public static string Ago(DateTime when, DateTime now)
    {
        var span = now.ToUniversalTime() - when.ToUniversalTime();
        return span.TotalSeconds switch
        {
            < 60 => "just now",
            < 3600 => $"{(int)span.TotalMinutes} min ago",
            < 86400 => $"{(int)span.TotalHours} h ago",
            < 172800 => "yesterday",
            _ => $"{(int)span.TotalDays} days ago",
        };
    }

    /// <summary>The last complete scan from the database (when no scan of this server run is known): local time and how long ago</summary>
    public static string LastScan(DateTime? when, DateTime now) => when is { } date
        ? date.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " (" + Ago(date, now) + ")"
        : "Never";

    /// <summary>The caller's reading of the library's books, or null for an empty library</summary>
    public static string? Reading(LibraryStatsDto stats) => stats.BooksCount == 0
        ? null
        : $"{N(stats.BooksReadCount)} read · {N(stats.BooksInProgressCount)} in progress · {N(stats.BooksUnreadCount)} unread";

    /// <summary>The size of the library: on disk (admins) or of the books the caller sees</summary>
    public static long Size(LibraryStatsDto stats) => stats.FileSizeOnDisk ?? stats.FileSize;

    /// <summary>The number of a stat tile, grouped ("1,834")</summary>
    public static string Count(long n) => N(n);

    /// <summary>Books that need attention: waiting for analysis, unreadable, in the trash (in that order; empty when none)</summary>
    public static IReadOnlyList<(string Kind, string Text)> Attention(LibraryStatsDto stats)
    {
        var list = new List<(string, string)>();
        if (stats.BooksNotAnalyzedCount > 0)
        {
            list.Add(("not-analyzed", $"{N(stats.BooksNotAnalyzedCount)} not analyzed yet"));
        }
        if (stats.BooksErrorCount > 0)
        {
            list.Add(("errors", stats.BooksErrorCount == 1 ? "1 cannot be shown" : $"{N(stats.BooksErrorCount)} cannot be shown"));
        }
        if (stats.BooksInTrashCount > 0)
        {
            list.Add(("trash", $"{N(stats.BooksInTrashCount)} in the trash (file gone)"));
        }
        if (stats.DuplicateGroupsCount > 0)
        {
            list.Add(("duplicates", stats.DuplicateGroupsCount == 1 ? "1 group of duplicates" : $"{N(stats.DuplicateGroupsCount)} groups of duplicates"));
        }
        return list;
    }
}
