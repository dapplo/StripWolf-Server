using StripWolf.Server.Application.Persistence;
using SseEventNames = StripWolf.Server.Web.Events.SseEventNames;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Configuration;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Tests.Data;

namespace StripWolf.Server.Tests.Server;

/// <summary>The server-sent events hub without HTTP: filtering by access, coalescing, bounded queues, limits and cleanup</summary>
public sealed class EventHubTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    private sealed class Setup : IAsyncDisposable
    {
        public required TestDatabase Db { get; init; }
        public required EventHub Hub { get; init; }
        public required TaskQueue Tasks { get; init; }
        public required ScanProgressTracker Progress { get; init; }
        public required Library Comics { get; init; }
        public required Library Other { get; init; }
        public required AuthenticatedUser Admin { get; init; }
        public required AuthenticatedUser Reader { get; init; }

        public async ValueTask DisposeAsync()
        {
            Hub.Dispose();
            await Db.DisposeAsync();
        }
    }

    private static async Task<Setup> CreateAsync(StripWolfOptions? options = null)
    {
        var db = await TestDatabase.CreateAsync();
        var comics = await db.AddLibraryAsync("Comics");
        var other = await db.AddLibraryAsync("Other");
        var admin = await db.AddUserAsync("admin@example.com", admin: true);
        var reader = await db.AddUserAsync("reader@example.com", libraries: [other.Id]);
        var tasks = new TaskQueue(NullLogger<TaskQueue>.Instance);
        var progress = new ScanProgressTracker(TimeProvider.System);
        // the hub flushes only when a test asks (FlushAsync): the timer would wait an hour
        var hub = new EventHub(new ChangeFeedRepository(db.Database), tasks, progress, db.Database, options ?? new StripWolfOptions(), TimeProvider.System,
            NullLogger<EventHub>.Instance, new StripWolf.Server.StripWolfApi.StripWolfEventFormat()) { FlushInterval = TimeSpan.FromHours(1) };
        return new Setup
        {
            Db = db, Hub = hub, Tasks = tasks, Progress = progress, Comics = comics, Other = other,
            Admin = await UserAsync(db, admin.Id), Reader = await UserAsync(db, reader.Id),
        };
    }

    private static async Task<AuthenticatedUser> UserAsync(TestDatabase db, string id)
    {
        var record = (await db.Users.GetRecordAsync(id, Ct))!;
        return new AuthenticatedUser(record, UserRepository.ToAccess(record.User), AuthKind.ApiKey);
    }

    private static List<SseMessage> Drain(EventSubscriber subscriber, bool withTasks = false)
    {
        var messages = new List<SseMessage>();
        while (subscriber.Reader.TryRead(out var message))
        {
            if (withTasks || message.Name != SseEventNames.TaskQueueStatus)
            {
                messages.Add(message);
            }
        }
        return messages;
    }

    private static string Field(SseMessage message, string name) => JsonNode.Parse(message.Data)![name]!.GetValue<string>();

    [Fact]
    public async Task Events_follow_the_users_library_access()
    {
        await using var s = await CreateAsync();
        using var admin = (await s.Hub.SubscribeAsync(s.Admin, true, Ct))!;
        using var reader = (await s.Hub.SubscribeAsync(s.Reader, true, Ct))!;
        Drain(admin);

        s.Db.Clock.Advance(TimeSpan.FromSeconds(1));
        var alpha = await s.Db.AddSeriesAsync(s.Comics, "Alpha", 2, "1");
        var gamma = await s.Db.AddSeriesAsync(s.Other, "Gamma", 2, "1");
        await s.Hub.FlushAsync(Ct);

        var all = Drain(admin);
        Assert.Contains(all, m => m.Name == SseEventNames.SeriesAdded && Field(m, "seriesId") == alpha.SeriesId && Field(m, "libraryId") == s.Comics.Id);
        Assert.Contains(all, m => m.Name == SseEventNames.SeriesAdded && Field(m, "seriesId") == gamma.SeriesId);
        var book = Assert.Single(all, m => m.Name == SseEventNames.BookAdded && Field(m, "bookId") == alpha.BooksAdded[0]);
        Assert.Equal(alpha.SeriesId, Field(book, "seriesId"));
        Assert.Equal(s.Comics.Id, Field(book, "libraryId"));

        // the reader sees only "Other": nothing about Alpha, not even its id
        var limited = Drain(reader);
        Assert.NotEmpty(limited);
        Assert.All(limited, m => Assert.DoesNotContain(alpha.SeriesId, m.Data, StringComparison.Ordinal));
        Assert.All(limited, m => Assert.DoesNotContain(s.Comics.Id, m.Data, StringComparison.Ordinal));
        Assert.Contains(limited, m => m.Name == SseEventNames.SeriesAdded && Field(m, "seriesId") == gamma.SeriesId);

        // a later change is "Changed", not "Added"
        s.Db.Clock.Advance(TimeSpan.FromSeconds(1));
        await s.Db.Metadata.PatchSeriesAsync(gamma.SeriesId, new SeriesMetadataUpdate { Title = "Gamma!" }, LibraryAccess.All, Ct);
        await s.Hub.FlushAsync(Ct);
        Assert.Contains(Drain(reader), m => m.Name == SseEventNames.SeriesChanged && Field(m, "seriesId") == gamma.SeriesId);

        // library events by access as well
        s.Hub.PublishLibrary(SseEventNames.LibraryChanged, s.Comics.Id);
        Assert.Single(Drain(admin), m => m.Name == SseEventNames.LibraryChanged);
        Assert.Empty(Drain(reader));
    }

    [Fact]
    public async Task Read_progress_goes_only_to_its_owner()
    {
        await using var s = await CreateAsync();
        var gamma = await s.Db.AddSeriesAsync(s.Other, "Gamma", 4, "1");
        using var admin = (await s.Hub.SubscribeAsync(s.Admin, true, Ct))!;
        using var reader = (await s.Hub.SubscribeAsync(s.Reader, true, Ct))!;

        await s.Db.Progress.UpdateAsync(s.Reader.Id, gamma.BooksAdded[0], new ReadProgressUpdate(2, null), s.Reader.Access, Ct);
        await s.Hub.FlushAsync(Ct);

        var own = Drain(reader);
        var progress = Assert.Single(own, m => m.Name == SseEventNames.ReadProgressChanged);
        Assert.Equal(gamma.BooksAdded[0], Field(progress, "bookId"));
        Assert.Equal(s.Reader.Id, Field(progress, "userId"));
        Assert.Contains(own, m => m.Name == SseEventNames.ReadProgressSeriesChanged && Field(m, "seriesId") == gamma.SeriesId);
        Assert.DoesNotContain(Drain(admin), m => m.Name.StartsWith("ReadProgress", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Large_batches_are_coalesced_to_series_then_libraries()
    {
        await using var s = await CreateAsync();
        s.Hub.MaxEventsPerFlush = 5;
        using var admin = (await s.Hub.SubscribeAsync(s.Admin, true, Ct))!;
        Drain(admin);
        s.Db.Clock.Advance(TimeSpan.FromSeconds(1));

        // one series with 20 books: 21 events become the one series event
        var big = await s.Db.AddSeriesAsync(s.Comics, "Big", 1, [.. Enumerable.Range(1, 20).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
        await s.Hub.FlushAsync(Ct);
        var single = Assert.Single(Drain(admin));
        Assert.Equal(SseEventNames.SeriesAdded, single.Name);
        Assert.Equal(big.SeriesId, Field(single, "seriesId"));

        // ten series: one LibraryChanged per library
        for (var i = 0; i < 10; i++)
        {
            await s.Db.AddSeriesAsync(s.Comics, "S" + i, 1, "1", "2");
        }
        await s.Db.AddSeriesAsync(s.Other, "O", 1, "1");
        await s.Hub.FlushAsync(Ct);
        var libraries = Drain(admin);
        Assert.Equal(2, libraries.Count);
        Assert.All(libraries, m => Assert.Equal(SseEventNames.LibraryChanged, m.Name));
        Assert.Equal(new[] { s.Comics.Id, s.Other.Id }.Order(StringComparer.Ordinal), libraries.Select(m => Field(m, "libraryId")).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_slow_subscriber_keeps_only_the_newest_events()
    {
        await using var s = await CreateAsync();
        s.Hub.MaxEventsPerFlush = int.MaxValue;
        using var admin = (await s.Hub.SubscribeAsync(s.Admin, true, Ct))!;
        await s.Db.AddSeriesAsync(s.Comics, "Big", 1, [.. Enumerable.Range(1, EventHub.QueueCapacity + 50).Select(i => "b" + i)]);
        await s.Hub.FlushAsync(Ct);
        var queued = Drain(admin, withTasks: true);
        Assert.Equal(EventHub.QueueCapacity, queued.Count);
        // the oldest (the status sent on connect) went first
        Assert.DoesNotContain(queued, m => m.Name == SseEventNames.TaskQueueStatus);
        Assert.Equal(SseEventNames.SeriesAdded, queued[^1].Name);
    }

    [Fact]
    public async Task Streams_are_limited_per_user_and_cleaned_up()
    {
        await using var s = await CreateAsync(new StripWolfOptions { EventStreamsPerUser = 2, EventStreamsTotal = 3 });
        var first = (await s.Hub.SubscribeAsync(s.Reader, true, Ct))!;
        var second = (await s.Hub.SubscribeAsync(s.Reader, true, Ct))!;
        Assert.Null(await s.Hub.SubscribeAsync(s.Reader, true, Ct));
        using var admin = (await s.Hub.SubscribeAsync(s.Admin, true, Ct))!;
        Assert.Null(await s.Hub.SubscribeAsync(s.Admin, true, Ct)); // the total is reached
        Assert.Equal(3, s.Hub.Count);

        first.Dispose();
        second.Dispose();
        admin.Dispose();
        Assert.Equal(0, s.Hub.Count);

        // while nobody listens nothing is kept; a new subscriber does not get what happened before
        await s.Db.AddSeriesAsync(s.Other, "Gamma", 1, "1");
        await s.Hub.FlushAsync(Ct);
        using var again = (await s.Hub.SubscribeAsync(s.Reader, true, Ct))!;
        await s.Hub.FlushAsync(Ct);
        Assert.Empty(Drain(again));
        Assert.False(again.Reader.Completion.IsCompleted);
    }

    [Fact]
    public async Task Expiring_a_user_ends_their_streams()
    {
        await using var s = await CreateAsync();
        using var reader = (await s.Hub.SubscribeAsync(s.Reader, true, Ct))!;
        using var admin = (await s.Hub.SubscribeAsync(s.Admin, true, Ct))!;

        // an access change in the change log expires the user, like an explicit call
        await s.Db.Sync.MarkAccessChangedAsync(s.Reader.Id, Ct);
        await s.Hub.FlushAsync(Ct);
        var expired = Assert.Single(Drain(reader));
        Assert.Equal(SseEventNames.SessionExpired, expired.Name);
        Assert.Equal(s.Reader.Id, Field(expired, "userId"));
        await reader.Reader.Completion.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(admin.Reader.Completion.IsCompleted);
    }

    [Fact]
    public async Task Admins_get_the_task_queue_status()
    {
        await using var s = await CreateAsync();
        using var admin = (await s.Hub.SubscribeAsync(s.Admin, true, Ct))!;
        using var reader = (await s.Hub.SubscribeAsync(s.Reader, true, Ct))!;
        var initial = Assert.Single(Drain(admin, withTasks: true));
        Assert.Equal("""{"count":0,"countByType":{}}""", initial.Data);

        s.Tasks.Enqueue(new ScanLibraryTask(s.Comics.Id));
        s.Tasks.Enqueue(new ScanLibraryTask(s.Other.Id));
        await s.Hub.FlushAsync(Ct);
        var status = Assert.Single(Drain(admin, withTasks: true));
        Assert.Equal(SseEventNames.TaskQueueStatus, status.Name);
        Assert.Equal("""{"count":2,"countByType":{"ScanLibrary":2}}""", status.Data);
        Assert.Empty(Drain(reader, withTasks: true));

        // unchanged: nothing new
        s.Tasks.Enqueue(new ScanLibraryTask(s.Other.Id));
        await s.Hub.FlushAsync(Ct);
        Assert.Empty(Drain(admin, withTasks: true));
    }

    [Fact]
    public async Task Scan_progress_goes_to_admins_who_can_see_the_library_and_a_finished_scan_once()
    {
        await using var s = await CreateAsync();
        var restricted = await UserAsync(s.Db, (await s.Db.AddUserAsync("other-admin@example.com", admin: true, libraries: [s.Other.Id])).Id);
        using var admin = (await s.Hub.SubscribeAsync(s.Admin, true, Ct))!;
        using var otherAdmin = (await s.Hub.SubscribeAsync(restricted, true, Ct))!;
        using var reader = (await s.Hub.SubscribeAsync(s.Reader, true, Ct))!;
        Drain(admin);
        Drain(otherAdmin);

        var comics = s.Progress.Start(s.Comics.Id, "SCAN", 2);
        comics.FilesFound(12);
        await s.Hub.FlushAsync(Ct);
        var first = Assert.Single(Drain(admin));
        Assert.Equal("StripWolfScanProgress", first.Name);
        var data = JsonNode.Parse(first.Data)!;
        Assert.Equal(s.Comics.Id, data["libraryId"]!.GetValue<string>());
        Assert.Equal("DISCOVERING", data["phase"]!.GetValue<string>());
        Assert.Equal(12, data["filesFound"]!.GetValue<int>());
        Assert.Null(data["booksTotal"]);
        Assert.True(data["running"]!.GetValue<bool>());
        Assert.Empty(Drain(otherAdmin));
        Assert.Empty(Drain(reader, withTasks: true));

        // running: sent at every flush (elapsed time, speed); ended: once
        await s.Hub.FlushAsync(Ct);
        Assert.Single(Drain(admin));
        comics.End();
        await s.Hub.FlushAsync(Ct);
        var last = JsonNode.Parse(Assert.Single(Drain(admin)).Data)!;
        Assert.Equal("DONE", last["phase"]!.GetValue<string>());
        Assert.False(last["running"]!.GetValue<bool>());
        await s.Hub.FlushAsync(Ct);
        Assert.Empty(Drain(admin));

        // a quick scan that starts and ends between two flushes (a scan of changed folders) is sent too, though its version may be the
        // one sent for the previous scan
        var quick = s.Progress.Start(s.Comics.Id, "CHANGES", 2);
        quick.FilesFound(12);
        quick.End();
        await s.Hub.FlushAsync(Ct);
        var changes = JsonNode.Parse(Assert.Single(Drain(admin)).Data)!;
        Assert.Equal(("CHANGES", "DONE"), (changes["kind"]!.GetValue<string>(), changes["phase"]!.GetValue<string>()));

        // a new stream of an admin gets the running scans at once
        var other = s.Progress.Start(s.Other.Id, "ANALYZE", 2, "ANALYZING");
        using var late = (await s.Hub.SubscribeAsync(restricted, true, Ct))!;
        var initial = Assert.Single(Drain(late));
        Assert.Equal(s.Other.Id, Field(initial, "libraryId"));
        other.End();
    }
}
