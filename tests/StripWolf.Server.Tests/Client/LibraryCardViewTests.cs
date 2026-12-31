using StripWolf.Server.Contracts.Admin;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Client.Services;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Tests.Client;

/// <summary>The wording of the library cards on the Libraries page</summary>
public class LibraryCardViewTests
{
    private static LibraryStatsDto Stats(int books = 10, int read = 3, int inProgress = 1, int notAnalyzed = 0, int errors = 0, int trash = 0, long? onDisk = null) =>
        new("lib", 2, books, 200, 5_000_000, read, inProgress, books - read - inProgress, notAnalyzed, errors, trash, onDisk, null);

    [Theory]
    [InlineData(ScanInterval.Disabled, false, "Manual only")]
    [InlineData(ScanInterval.Disabled, true, "At server start only")]
    [InlineData(ScanInterval.Hourly, false, "Every hour")]
    [InlineData(ScanInterval.Every6H, false, "Every 6 hours")]
    [InlineData(ScanInterval.Every12H, true, "Every 12 hours, and at server start")]
    [InlineData(ScanInterval.Daily, false, "Daily")]
    [InlineData(ScanInterval.Weekly, false, "Weekly")]
    public void The_schedule_is_said_in_words(ScanInterval interval, bool onStartup, string expected)
    {
        Assert.Equal(expected, LibraryCardView.Schedule(interval, onStartup));
    }

    [Fact]
    public void The_editor_offers_the_same_words()
    {
        Assert.Equal("Manual only", Text.Interval("DISABLED"));
        Assert.Equal("Every hour", Text.Interval("HOURLY"));
        Assert.Equal("Every 6 hours", Text.Interval("EVERY_6H"));
    }

    [Fact]
    public void Watching_names_the_settle_time()
    {
        Assert.Equal("Off", LibraryCardView.Watching(false, 60));
        Assert.Equal("On, imports changes after 1 min of quiet", LibraryCardView.Watching(true, 60));
        Assert.Equal("On, imports changes after 2 s of quiet", LibraryCardView.Watching(true, 2));
        Assert.Equal("1 min 30 s", LibraryCardView.Seconds(90));
        Assert.Equal("1 h", LibraryCardView.Seconds(3600));
    }

    [Fact]
    public void Formats_and_metadata()
    {
        Assert.Equal("CBZ, CBR, CB7, CBT, ACBF, PDF, EPUB; text books kept out", LibraryCardView.Formats(new AdminLibraryDto()));
        Assert.Equal("CBZ, CBR, CB7, CBT, ACBF", LibraryCardView.Formats(new AdminLibraryDto { ScanPdf = false, ScanEpub = false }));
        Assert.Equal("PDF; text books listed", LibraryCardView.Formats(new AdminLibraryDto { ScanCbx = false, ScanEpub = false, IncludeTextBooks = true }));
        Assert.Equal("ComicInfo, EPUB, local artwork, barcode ISBN/UPC", LibraryCardView.Metadata(new AdminLibraryDto()));
        Assert.Equal("None", LibraryCardView.Metadata(new AdminLibraryDto
        {
            ImportComicInfoBook = false, ImportComicInfoSeries = false, ImportComicInfoCollection = false, ImportComicInfoReadList = false,
            ImportEpubBook = false, ImportEpubSeries = false, ImportLocalArtwork = false, ImportBarcodeIsbn = false,
        }));
    }

    [Fact]
    public void Identified_books_count_isbns_and_issue_upcs()
    {
        static LibraryStatsDto Stats(int books, int comicInfo, int barcode, int user, int without, int pending, int upc = 0) =>
            new("L", 1, books, 0, 0, 0, 0, books, 0, 0, 0, null, null, comicInfo, barcode, user, without, pending) { BooksUpcCount = upc };
        Assert.Null(LibraryCardView.Identified(Stats(0, 0, 0, 0, 0, 0)));
        Assert.Equal("387 of 400 books (97 %)", LibraryCardView.Identified(Stats(400, 312, 75, 0, 13, 0)));
        Assert.Equal("4 of 5 books (80 %) (1 back cover still to read)", LibraryCardView.Identified(Stats(5, 1, 2, 1, 1, 1)));
        Assert.Equal("0 of 4 books (0 %) (4 back covers still to read)", LibraryCardView.Identified(Stats(4, 0, 0, 0, 4, 4)));
        // books without an ISBN but with an issue UPC are identified too; 999 of 1,000 is not all of them
        Assert.Equal("6 of 10 books (60 %)", LibraryCardView.Identified(Stats(10, 2, 2, 0, 6, 0, upc: 2)));
        Assert.Equal("999 of 1,000 books (> 99 %)", LibraryCardView.Identified(Stats(1000, 999, 0, 0, 1, 0)));
        Assert.Equal("admin/libraries?tab=duplicates&library=0SG%2F1", LibraryCardView.DuplicatesLink("0SG/1"));
    }

    [Fact]
    public void The_conversion_says_what_and_where()
    {
        Assert.Equal("PDFs, comic EPUBs, ACBF files and solid CBR/CB7 to CBZ in the server's cache only", LibraryCardView.Conversion(new AdminLibraryDto()));
        Assert.Equal("PDFs, comic EPUBs and ACBF files to CBZ in the server's cache only", LibraryCardView.Conversion(new AdminLibraryDto { ConvertSolidArchives = false }));
        Assert.Equal("PDFs, comic EPUBs, ACBF files and solid CBR/CB7 to CBZ, stored in the root for the same books",
            LibraryCardView.Conversion(new AdminLibraryDto { ConvertToCbz = true, Writable = true }));
        Assert.Equal("PDFs, comic EPUBs, ACBF files, solid CBR/CB7 and text PDFs to CBZ, stored in /extra/comics for the same books",
            LibraryCardView.Conversion(new AdminLibraryDto { ConvertToCbz = true, WritePath = "/extra/comics", ConvertTextBooks = true, IncludeTextBooks = true }));
        Assert.Equal("PDFs, comic EPUBs, ACBF files and solid CBR/CB7 to CBZ, stored in the write folder for the same books",
            LibraryCardView.Conversion(new AdminLibraryDto { ConvertToCbz = true, WritePath = "" })); // non-admins do not see the path
        Assert.Equal("PDFs, comic EPUBs, ACBF files and solid CBR/CB7 to CBZ in the server's cache only (no write folder)",
            LibraryCardView.Conversion(new AdminLibraryDto { ConvertToCbz = true }));
        Assert.Equal("PDFs, comic EPUBs, ACBF files, solid CBR/CB7 and other CBR/CB7/CBT to CBZ, stored in /extra/comics for the same books",
            LibraryCardView.Conversion(new AdminLibraryDto { ConvertToCbz = true, WritePath = "/extra/comics", ConvertArchives = true }));
        // without a place for the CBZs the other archives are not converted
        Assert.DoesNotContain("other CBR", LibraryCardView.Conversion(new AdminLibraryDto { ConvertToCbz = true, ConvertArchives = true }));
        // text PDFs that are not listed are never converted
        Assert.DoesNotContain("text PDFs", LibraryCardView.Conversion(new AdminLibraryDto { ConvertToCbz = true, ConvertTextBooks = true }));
    }

    [Fact]
    public void Times_are_relative()
    {
        var now = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal("just now", LibraryCardView.Ago(now.AddSeconds(-20), now));
        Assert.Equal("5 min ago", LibraryCardView.Ago(now.AddMinutes(-5), now));
        Assert.Equal("3 h ago", LibraryCardView.Ago(now.AddHours(-3), now));
        Assert.Equal("yesterday", LibraryCardView.Ago(now.AddHours(-30), now));
        Assert.Equal("4 days ago", LibraryCardView.Ago(now.AddDays(-4), now));
        Assert.Equal("Never", LibraryCardView.LastScan(null, now));
        Assert.EndsWith("(3 h ago)", LibraryCardView.LastScan(now.AddHours(-3), now));
    }

    [Fact]
    public void Reading_size_and_attention()
    {
        Assert.Equal("3 read · 1 in progress · 6 unread", LibraryCardView.Reading(Stats()));
        Assert.Null(LibraryCardView.Reading(Stats(books: 0, read: 0, inProgress: 0)));
        Assert.Equal("1,234,567", LibraryCardView.Count(1_234_567));
        Assert.Equal(5_000_000, LibraryCardView.Size(Stats()));
        Assert.Equal(7_000_000, LibraryCardView.Size(Stats(onDisk: 7_000_000)));
        Assert.Empty(LibraryCardView.Attention(Stats()));
        Assert.Equal(["2 not analyzed yet", "1 cannot be shown", "3 in the trash (file gone)"],
            LibraryCardView.Attention(Stats(notAnalyzed: 2, errors: 1, trash: 3)).Select(a => a.Text));
        Assert.Equal([("files", "191 books outside the library folder"), ("files", "1 original can be replaced by its converted file")],
            LibraryCardView.Attention(Stats(), booksOutside: 191, replaceable: 1));
    }
}
