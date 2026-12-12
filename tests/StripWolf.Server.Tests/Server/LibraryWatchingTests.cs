using StripWolf.Server.Domain.Naming;
using StripWolf.Server.Domain.Artwork;
using StripWolf.Server.Application.IO;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Library;
using StripWolf.Server.Scanning;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>The settle logic of the library watcher with a manual clock, the change scopes of the incremental scan, and the event filter</summary>
public sealed class LibraryWatchingTests
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(60);
    private const string Root = "/lib";

    /// <summary>A manual clock: the settler takes explicit times, this keeps them readable</summary>
    private sealed class Clock
    {
        public DateTimeOffset Now { get; private set; } = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

        public DateTimeOffset Advance(double seconds) => Now += TimeSpan.FromSeconds(seconds);
    }

    [Fact]
    public void A_change_is_handed_over_after_the_settle_period_without_further_changes()
    {
        var clock = new Clock();
        var settler = new ChangeSettler(Settle);
        Assert.True(settler.IsEmpty);
        Assert.Null(settler.NextDue(clock.Now));

        settler.Record("/lib/S/S 01.cbz", clock.Now);
        Assert.Equal(clock.Now + Settle, settler.NextDue(clock.Now));
        clock.Advance(59);
        Assert.Empty(settler.Take(clock.Now).Paths);

        clock.Advance(1);
        var taken = settler.Take(clock.Now);
        Assert.False(taken.FullScan);
        Assert.Equal(["/lib/S/S 01.cbz"], taken.Paths);
        Assert.True(settler.IsEmpty);
        // nothing pending: no timer
        Assert.Null(settler.NextDue(clock.Now));
    }

    [Fact]
    public void A_path_that_settles_just_after_the_timer_checked_is_due_at_once_not_after_the_max_wait()
    {
        // the timer fires a moment before the settle deadline by the wall clock: nothing is ready yet, but by the time the next
        // deadline is computed the path has settled; it must be handed over now, not after an hour
        var clock = new Clock();
        var settler = new ChangeSettler(Settle);
        settler.Record("/lib/S/S 01.cbz", clock.Now);
        settler.Record("/lib/S/S 1.cbz", clock.Now);
        var checkedAt = clock.Advance(60 - 0.001);
        Assert.Empty(settler.Take(checkedAt).Paths);
        var now = clock.Advance(0.002);
        Assert.Equal(now, settler.NextDue(now));
        Assert.Equal(["/lib/S/S 01.cbz", "/lib/S/S 1.cbz"], settler.Take(now).Paths);
    }

    [Fact]
    public void Every_change_restarts_the_settle_period_of_its_path()
    {
        var clock = new Clock();
        var settler = new ChangeSettler(Settle);
        // a large copy: one write event after the other
        for (var second = 0; second < 300; second += 10)
        {
            settler.Record("/lib/S/Big.cbz", clock.Now);
            clock.Advance(10);
            Assert.Empty(settler.Take(clock.Now).Paths);
        }
        Assert.Equal(clock.Now + TimeSpan.FromSeconds(50), settler.NextDue(clock.Now));
        clock.Advance(50);
        Assert.Equal(["/lib/S/Big.cbz"], settler.Take(clock.Now).Paths);
    }

    [Fact]
    public void A_rename_sequence_settles_as_one_batch_with_both_names()
    {
        var clock = new Clock();
        var settler = new ChangeSettler(Settle);
        // the user renames a book twice and moves it to another series within a minute
        settler.Record("/lib/S/Old.cbz", clock.Now);
        settler.Record("/lib/S/Middle.cbz", clock.Now);
        clock.Advance(20);
        settler.Record("/lib/S/Middle.cbz", clock.Now);
        settler.Record("/lib/S/New.cbz", clock.Now);
        clock.Advance(30);
        settler.Record("/lib/S/New.cbz", clock.Now);
        settler.Record("/lib/T/New.cbz", clock.Now);

        // Old.cbz is quiet for 65 s, but its folder is still busy
        clock.Advance(15);
        Assert.Empty(settler.Take(clock.Now).Paths);
        clock.Advance(45);
        Assert.Equal(["/lib/S/Middle.cbz", "/lib/S/New.cbz", "/lib/S/Old.cbz", "/lib/T/New.cbz"], settler.Take(clock.Now).Paths);
    }

    [Fact]
    public void A_settled_file_waits_while_its_folder_is_busy()
    {
        var clock = new Clock();
        var settler = new ChangeSettler(Settle);
        settler.Record("/lib/S/S 01.cbz", clock.Now);
        clock.Advance(50);
        // the next file of the same copy starts: the folder is not done
        settler.Record("/lib/S/S 02.cbz", clock.Now);
        clock.Advance(30);
        Assert.Empty(settler.Take(clock.Now).Paths);
        // a blocked path does not make the timer fire at once: the next deadline is the busy file's
        Assert.Equal(clock.Now + TimeSpan.FromSeconds(30), settler.NextDue(clock.Now));
        clock.Advance(30);
        Assert.Equal(["/lib/S/S 01.cbz", "/lib/S/S 02.cbz"], settler.Take(clock.Now).Paths);
    }

    [Fact]
    public void A_folder_being_moved_or_copied_in_waits_for_its_contents_but_other_folders_do_not()
    {
        var clock = new Clock();
        var settler = new ChangeSettler(Settle);
        settler.Record("/lib/New", clock.Now);
        settler.Record("/lib/Other/Other 05.cbz", clock.Now);
        clock.Advance(40);
        settler.Record("/lib/New/Vol 1/New 01.cbz", clock.Now);
        clock.Advance(30);

        // "Other" is quiet and independent; "New" has busy contents below it
        Assert.Equal(["/lib/Other/Other 05.cbz"], settler.Take(clock.Now).Paths);
        clock.Advance(30);
        Assert.Equal(["/lib/New", "/lib/New/Vol 1/New 01.cbz"], settler.Take(clock.Now).Paths);
    }

    [Fact]
    public void A_file_still_being_written_is_deferred_by_the_stability_check()
    {
        var clock = new Clock();
        var settler = new ChangeSettler(Settle);
        settler.Record("/lib/S/S 01.cbz", clock.Now);
        clock.Advance(60);
        // no event came, but the file's time says it is still written (or it is locked)
        Assert.Empty(settler.Take(clock.Now, _ => false).Paths);
        Assert.Equal(1, settler.Count);
        Assert.Equal(clock.Now + Settle, settler.NextDue(clock.Now));
        clock.Advance(60);
        Assert.Equal(["/lib/S/S 01.cbz"], settler.Take(clock.Now, _ => true).Paths);
    }

    [Fact]
    public void A_change_during_the_stability_check_keeps_the_path()
    {
        var clock = new Clock();
        var settler = new ChangeSettler(Settle);
        settler.Record("/lib/S/S 01.cbz", clock.Now);
        var checkedAt = clock.Advance(60);
        var ready = settler.Ready(checkedAt);
        Assert.Equal(["/lib/S/S 01.cbz"], ready.Paths);
        // an event arrives while the watcher checks the files outside its lock
        settler.Record("/lib/S/S 01.cbz", clock.Advance(1));
        settler.Complete(false, ready.Paths, [], checkedAt, clock.Now);
        Assert.Equal(1, settler.Count);
    }

    [Fact]
    public void A_path_that_never_settles_is_handed_over_after_the_max_wait()
    {
        var clock = new Clock();
        var settler = new ChangeSettler(Settle, maxWait: TimeSpan.FromMinutes(10));
        settler.Record("/lib/S/Log.cbz", clock.Now);
        settler.Record("/lib/S/Other.cbz", clock.Now);
        for (var i = 0; i < 59; i++)
        {
            clock.Advance(10);
            settler.Record("/lib/S/Log.cbz", clock.Now);
            Assert.Empty(settler.Take(clock.Now).Paths);
        }
        clock.Advance(10);
        Assert.Equal(["/lib/S/Log.cbz", "/lib/S/Other.cbz"], settler.Take(clock.Now).Paths);
    }

    [Fact]
    public void An_overflow_becomes_one_full_scan_once_the_library_is_quiet()
    {
        var clock = new Clock();
        var settler = new ChangeSettler(Settle);
        settler.Record("/lib/S/S 01.cbz", clock.Now);
        settler.Overflow(clock.Advance(5));
        Assert.True(settler.FullScanPending);
        Assert.Equal(0, settler.Count);
        clock.Advance(50);
        settler.Record("/lib/T/T 01.cbz", clock.Now);
        clock.Advance(59);
        Assert.False(settler.Take(clock.Now).FullScan);

        clock.Advance(1);
        var taken = settler.Take(clock.Now);
        Assert.True(taken.FullScan);
        Assert.Empty(taken.Paths);
        Assert.True(settler.IsEmpty);
    }

    [Fact]
    public void The_pending_set_is_bounded()
    {
        var clock = new Clock();
        var settler = new ChangeSettler(Settle, maxPending: 3);
        Assert.True(settler.Record("/lib/A/1.cbz", clock.Now));
        Assert.True(settler.Record("/lib/A/2.cbz", clock.Now));
        Assert.True(settler.Record("/lib/A/3.cbz", clock.Now));
        // the same path again is no new entry
        Assert.True(settler.Record("/lib/A/3.cbz", clock.Now));
        Assert.False(settler.Record("/lib/A/4.cbz", clock.Now));
        Assert.True(settler.FullScanPending);
        Assert.Equal(0, settler.Count);
        for (var i = 5; i < 10_000; i++)
        {
            settler.Record($"/lib/A/{i}.cbz", clock.Now);
        }
        Assert.Equal(0, settler.Count);
        clock.Advance(60);
        Assert.True(settler.Take(clock.Now).FullScan);
    }

    [Fact]
    public void Scopes_are_the_changed_folders_and_the_folders_that_changed_or_vanished()
    {
        var directories = new HashSet<string> { "/lib/New", "/lib/New/Vol 1", "/lib/S" };
        var files = new HashSet<string> { "/lib/S/S 02.cbz", "/lib/Lonely.cbz" };
        var scopes = ChangeScopes.From(Root,
            ["/lib/S/S 01.cbz", "/lib/S/S 02.cbz", "/lib/New", "/lib/New/Vol 1/New 01.cbz", "/lib/Gone", "/lib/Lonely.cbz"],
            directories.Contains, files.Contains);
        Assert.NotNull(scopes);
        Assert.Equal(
        [
            new ChangeScope("/lib/New", true),
            new ChangeScope("/lib/Gone", true),
            // the deleted S 01.cbz is not a folder, but a gone path might have been one
            new ChangeScope("/lib/S/S 01.cbz", true),
            new ChangeScope("/lib", false),
            new ChangeScope("/lib/S", false),
        ], scopes);

        Assert.True(scopes[0].Contains("/lib/New/Vol 1", oneshot: false));
        Assert.False(scopes[0].Contains("/lib/Newer", oneshot: false));
        var root = scopes[3];
        Assert.True(root.Contains("/lib/Lonely.cbz", oneshot: true));
        Assert.False(root.Contains("/lib/S", oneshot: false));
        Assert.True(root.Contains("/lib", oneshot: false));
    }

    [Fact]
    public void The_root_itself_or_a_path_outside_means_a_full_scan()
    {
        Assert.Null(ChangeScopes.From(Root, ["/lib"], _ => true, _ => false));
        Assert.Null(ChangeScopes.From(Root, ["/library/S/S 01.cbz"], _ => false, _ => true));
        Assert.Null(ChangeScopes.From(Root, Enumerable.Range(0, 1500).Select(i => $"/lib/S{i}/x.cbz"), _ => false, _ => true));
    }

    [Theory]
    [InlineData("/lib/S/S 01.cbz", false)]
    [InlineData("/lib/S", false)]
    [InlineData("/lib/S/S 01.cbz.part", true)]
    [InlineData("/lib/S/S 01.cbz.crdownload", true)]
    [InlineData("/lib/S/S 01.cbz.tmp", true)]
    [InlineData("/lib/S/~$S 01.cbz", true)]
    [InlineData("/lib/S/S 01.cbz~", true)]
    [InlineData("/lib/S/.S 01.cbz.upload", true)]
    [InlineData("/lib/S/.DS_Store", true)]
    [InlineData("/lib/S/Thumbs.db", true)]
    [InlineData("/lib/S/@eaDir/S 01.cbz/SYNOPHOTO_THUMB_M.jpg", true)]
    [InlineData("/lib/#recycle/S 01.cbz", true)]
    [InlineData("/lib/.hidden/S 01.cbz", true)]
    [InlineData("/lib/Scans/S 01.cbz", true)]
    [InlineData("/lib/scans", true)]
    [InlineData("/lib", true)]
    [InlineData("/other/S 01.cbz", true)]
    public void Temporary_hidden_and_excluded_paths_are_ignored(string path, bool ignored)
    {
        var excluded = new HashSet<string>(LibraryWalkerOptions.Default.ExcludedDirectoryNames, StringComparer.OrdinalIgnoreCase) { "Scans" };
        Assert.Equal(ignored, WatchFilter.IsIgnored(Root, path, excluded));
    }

    [Fact]
    public void Only_changes_that_matter_to_the_scanner_are_kept()
    {
        using var temp = new TempFolder();
        var notes = temp.File("notes.txt");
        File.WriteAllText(notes, "x");
        Assert.False(WatchFilter.IsRelevant(notes));
        Assert.True(WatchFilter.IsRelevant(temp.File("gone.txt")));
        Assert.True(WatchFilter.IsRelevant(temp.Path));
        Assert.True(WatchFilter.IsRelevant(temp.File("Book.cbz")));
        Assert.True(WatchFilter.IsRelevant(temp.File("cover.jpg")));
    }

    [Fact]
    public void A_file_modified_within_the_settle_period_is_not_stable()
    {
        using var temp = new TempFolder();
        var folder = Directory.CreateDirectory(temp.File("S")).FullName;
        var book = Path.Combine(folder, "S 01.cbz");
        File.WriteAllBytes(book, new byte[10]);
        var now = DateTimeOffset.UtcNow;
        Assert.False(LibraryWatcher.IsStable(book, Settle, now));
        Assert.False(LibraryWatcher.IsStable(folder, Settle, now));
        File.SetLastWriteTimeUtc(book, now.UtcDateTime - TimeSpan.FromMinutes(5));
        Assert.True(LibraryWatcher.IsStable(book, Settle, now));
        Assert.True(LibraryWatcher.IsStable(folder, Settle, now));
        Assert.True(LibraryWatcher.IsStable(Path.Combine(folder, "gone.cbz"), Settle, now));
    }
}
