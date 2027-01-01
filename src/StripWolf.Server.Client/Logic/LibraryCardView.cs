using System.Globalization;
using StripWolf.Server.Client.Services;
using StripWolf.Server.Contracts.Komga;
using static StripWolf.Server.Client.Services.Localized;

namespace StripWolf.Server.Client.Logic;

/// <summary>The wording of a library card on the Libraries page: its settings and totals as short labelled values</summary>
public static class LibraryCardView
{
    private static string N(long n) => n.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>When the library is scanned on its own: the interval (Komga's <c>scanInterval</c>) and the scan at server start</summary>
    public static string Schedule(ScanInterval interval, bool onStartup)
    {
        var text = interval switch
        {
            ScanInterval.Disabled => L("LibraryCard_Schedule_Disabled"),
            ScanInterval.Hourly => L("LibraryCard_Schedule_Hourly"),
            ScanInterval.Every6H => L("LibraryCard_Schedule_Every6H"),
            ScanInterval.Every12H => L("LibraryCard_Schedule_Every12H"),
            ScanInterval.Daily => L("LibraryCard_Schedule_Daily"),
            ScanInterval.Weekly => L("LibraryCard_Schedule_Weekly"),
            _ => interval.ToString(),
        };
        return !onStartup ? text : interval == ScanInterval.Disabled ? L("LibraryCard_Schedule_1") : text + L("LibraryCard_Schedule_2");
    }

    /// <summary>A settle time in words: "45 s", "1 min", "1 min 30 s", "1 h"</summary>
    public static string Seconds(int seconds) => seconds switch
    {
        < 60 => $"{seconds} s",
        < 3600 when seconds % 60 == 0 => F("LibraryCard_Seconds_3600", seconds / 60),
        < 3600 => F("LibraryCard_Seconds_36002", seconds / 60, seconds % 60),
        _ when seconds % 3600 == 0 => $"{seconds / 3600} h",
        _ => F("LibraryCard_Seconds_Other", seconds / 3600, seconds % 3600 / 60),
    };

    /// <summary>The file watcher: off, or on with the time a folder must be quiet before its changes are imported</summary>
    public static string Watching(bool watch, int settleSeconds) => watch ? F("LibraryCard_Watching_1", Seconds(settleSeconds)) : L("LibraryCard_Watching_2");

    /// <summary>Which files the scan takes: comic archives, PDF, EPUB, and whether text books are listed</summary>
    public static string Formats(AdminLibraryDto library)
    {
        var formats = new List<string>();
        if (library.ScanCbx)
        {
            formats.Add("CBZ, CBR, CB7, CBT, ACBF");
        }
        if (library.ScanPdf)
        {
            formats.Add(L("LibraryCard_Formats_2"));
        }
        if (library.ScanEpub)
        {
            formats.Add(L("LibraryCard_Formats_3"));
        }
        if (formats.Count == 0)
        {
            return L("LibraryCard_Formats_4");
        }
        var text = string.Join(", ", formats);
        return library.ScanPdf || library.ScanEpub ? text + (library.IncludeTextBooks ? L("LibraryCard_Formats_5") : L("LibraryCard_Formats_6")) : text;
    }

    /// <summary>
    /// What is converted to CBZ and where it goes: the library's write folder (<c>convertToCbz</c>; its root when writable and there is
    /// none), or the server's cache (read faster, nothing stored in the library)
    /// </summary>
    public static string Conversion(AdminLibraryDto library)
    {
        var what = new List<string> { L("LibraryCard_Conversion_1"), L("LibraryCard_Conversion_2"), L("LibraryCard_Conversion_3") };
        if (library.ConvertSolidArchives)
        {
            what.Add(L("LibraryCard_Conversion_4"));
        }
        if (library.ConvertToCbz && library.ConvertArchives && (library.WritePath is not null || library.Writable))
        {
            what.Add(L("LibraryCard_Conversion_13"));
        }
        if (library.ConvertToCbz && library.ConvertTextBooks && library.IncludeTextBooks)
        {
            what.Add(L("LibraryCard_Conversion_5"));
        }
        var list = what.Count == 2 ? F("LibraryCard_Conversion_6", what[0], what[1]) : string.Join(", ", what[..^1]) + L("LibraryCard_Conversion_7") + what[^1];
        if (library.ConvertToCbz && (library.WritePath is not null || library.Writable))
        {
            var place = library.WritePath is { Length: > 0 } path ? path : library.WritePath is not null ? L("LibraryCard_Conversion_8") : L("LibraryCard_Conversion_9");
            return F("LibraryCard_Conversion_10", list, place);
        }
        if (library.ConvertToCbz)
        {
            return F("LibraryCard_Conversion_11", list);
        }
        return F("LibraryCard_Conversion_12", list);
    }

    /// <summary>The metadata a scan imports, as a short list ("ComicInfo, EPUB, local artwork"), or "None"</summary>
    public static string Metadata(AdminLibraryDto library)
    {
        var parts = new List<string>();
        if (library.ImportComicInfoBook || library.ImportComicInfoSeries || library.ImportComicInfoCollection || library.ImportComicInfoReadList)
        {
            parts.Add(L("LibraryCard_Metadata_1"));
        }
        if (library.ImportEpubBook || library.ImportEpubSeries)
        {
            parts.Add(L("LibraryCard_Metadata_2"));
        }
        if (library.ImportLocalArtwork)
        {
            parts.Add(L("LibraryCard_Metadata_3"));
        }
        if (library.ImportBarcodeIsbn)
        {
            parts.Add(L("LibraryCard_Metadata_4"));
        }
        if (library.ImportOcrIsbn)
        {
            parts.Add(L("LibraryCard_Metadata_5"));
        }
        if (library.LookupIsbnMetadata)
        {
            parts.Add(L("LibraryCard_Metadata_6"));
        }
        return parts.Count == 0 ? L("LibraryCard_Metadata_7") : string.Join(", ", parts);
    }

    /// <summary>
    /// How many books are identified, by an ISBN or (a comic without one) an issue UPC: "1,234 of 2,000 books (62 %)", plus the
    /// back covers and imprints still to read and the lookups still to do; null for a library without books
    /// </summary>
    public static string? Identified(LibraryStatsDto stats)
    {
        if (stats.BooksCount == 0)
        {
            return null;
        }
        // BooksUpcCount counts the books without an ISBN that have an issue UPC
        var identified = stats.BooksCount - stats.BooksWithoutIsbnCount + stats.BooksUpcCount;
        var text = F("LibraryCard_Identified_3", N(identified), N(stats.BooksCount), LibraryDetailsView.Share(identified, stats.BooksCount));
        if (stats.BooksBarcodePendingCount > 0)
        {
            text += stats.BooksBarcodePendingCount == 1 ? L("LibraryCard_Isbns_5") : F("LibraryCard_Isbns_6", N(stats.BooksBarcodePendingCount));
        }
        if (stats.BooksOcrPendingCount > 0)
        {
            text += stats.BooksOcrPendingCount == 1 ? L("LibraryCard_Isbns_7") : F("LibraryCard_Isbns_8", N(stats.BooksOcrPendingCount));
        }
        if (stats.BooksIsbnLookupPendingCount > 0)
        {
            text += stats.BooksIsbnLookupPendingCount == 1 ? L("LibraryCard_Isbns_9") : F("LibraryCard_Isbns_10", N(stats.BooksIsbnLookupPendingCount));
        }
        return text;
    }

    /// <summary>How many books the server has not read yet</summary>
    public static string NotAnalyzed(LibraryStatsDto stats) => F("LibraryCard_Count_2", N(stats.BooksNotAnalyzedCount));

    /// <summary>The duplicates of one library, on its page</summary>
    public static string DuplicatesLink(string libraryId) => LibraryTabs.Link(LibraryTabs.Duplicates, libraryId);

    /// <summary>How long ago, in a few words: "just now", "5 min ago", "3 h ago", "2 days ago"</summary>
    public static string Ago(DateTime when, DateTime now)
    {
        var span = now.ToUniversalTime() - when.ToUniversalTime();
        return span.TotalSeconds switch
        {
            < 60 => L("LibraryCard_Ago_60"),
            < 3600 => F("LibraryCard_Ago_3600", (int)span.TotalMinutes),
            < 86400 => F("LibraryCard_Ago_86400", (int)span.TotalHours),
            < 172800 => L("LibraryCard_Ago_172800"),
            _ => F("LibraryCard_Ago_Other", (int)span.TotalDays),
        };
    }

    /// <summary>The last complete scan from the database (when no scan of this server run is known): local time and how long ago</summary>
    public static string LastScan(DateTime? when, DateTime now) => when is { } date
        ? Text.DateAndTime(date) + " (" + Ago(date, now) + ")"
        : L("LibraryCard_LastScan_1");

    /// <summary>The caller's reading of the library's books, or null for an empty library</summary>
    public static string? Reading(LibraryStatsDto stats) => stats.BooksCount == 0
        ? null
        : F("LibraryCard_Reading_1", N(stats.BooksReadCount), N(stats.BooksInProgressCount), N(stats.BooksUnreadCount));

    /// <summary>The size of the library: on disk (admins) or of the books the caller sees</summary>
    public static long Size(LibraryStatsDto stats) => stats.FileSizeOnDisk ?? stats.FileSize;

    /// <summary>The number of a stat tile, grouped ("1,834")</summary>
    public static string Count(long n) => N(n);

    /// <summary>Books that need attention: waiting for analysis, unreadable, in the trash (in that order; empty when none)</summary>
    public static IReadOnlyList<(string Kind, string Text)> Attention(LibraryStatsDto stats, int booksOutside = 0, int replaceable = 0)
    {
        var list = new List<(string, string)>();
        if (stats.BooksNotAnalyzedCount > 0)
        {
            list.Add(("not-analyzed", NotAnalyzed(stats)));
        }
        if (stats.BooksErrorCount > 0)
        {
            list.Add(("errors", stats.BooksErrorCount == 1 ? L("LibraryCard_Count_4") : F("LibraryCard_Count_5", N(stats.BooksErrorCount))));
        }
        if (stats.BooksInTrashCount > 0)
        {
            list.Add(("trash", F("LibraryCard_Count_7", N(stats.BooksInTrashCount))));
        }
        if (stats.DuplicateGroupsCount > 0)
        {
            list.Add(("duplicates", stats.DuplicateGroupsCount == 1 ? L("LibraryCard_Count_9") : F("LibraryCard_Count_10", N(stats.DuplicateGroupsCount))));
        }
        if (booksOutside > 0)
        {
            list.Add(("files", Text.BooksOutside(booksOutside)));
        }
        if (replaceable > 0)
        {
            list.Add(("files", Text.OriginalsReady(replaceable)));
        }
        return list;
    }
}
