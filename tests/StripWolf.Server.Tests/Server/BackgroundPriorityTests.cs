using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Readers before background work: the interactive signal (<see cref="ServerActivity"/>), a scan's parallelism dropping to one book
/// while someone reads (<see cref="BackgroundThrottle"/>, driven by a manual clock) and the low-priority background threads
/// </summary>
public sealed class BackgroundPriorityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// <summary>A clock that moves only when told to, with timers (for Task.Delay)</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly object _lock = new();
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock)
            {
                return _now;
            }
        }

        public int PendingTimers
        {
            get
            {
                lock (_lock)
                {
                    return _timers.Count(timer => timer.Due is not null);
                }
            }
        }

        public void Advance(TimeSpan by)
        {
            List<ManualTimer> due;
            lock (_lock)
            {
                _now += by;
                due = _timers.Where(timer => timer.Due <= _now).ToList();
                foreach (var timer in due)
                {
                    timer.Due = timer.Period > TimeSpan.Zero ? _now + timer.Period : null;
                }
            }
            foreach (var timer in due)
            {
                timer.Callback(timer.State);
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            lock (_lock)
            {
                _timers.Add(timer);
            }
            return timer;
        }

        private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            public readonly TimerCallback Callback = callback;
            public readonly object? State = state;
            public DateTimeOffset? Due;
            public TimeSpan Period;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock._lock)
                {
                    Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._now + dueTime;
                    Period = period == Timeout.InfiniteTimeSpan ? TimeSpan.Zero : period;
                }
                return true;
            }

            public void Dispose()
            {
                lock (clock._lock)
                {
                    Due = null;
                    clock._timers.Remove(this);
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>
    /// <see cref="ActivityMiddleware"/> with <see cref="ReaderActivityMiddleware"/> behind it, as in the host; the request is signed in
    /// (a test identity) unless <paramref name="signedIn"/> is false
    /// </summary>
    private sealed class Pipeline(RequestDelegate inner, ServerActivity activity, bool signedIn = true)
    {
        public Task InvokeAsync(HttpContext context)
        {
            if (signedIn && context.User.Identity?.IsAuthenticated != true)
            {
                context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "reader@example.org")], "test"));
            }
            var reader = new ReaderActivityMiddleware(inner, activity);
            return new ActivityMiddleware(reader.InvokeAsync, activity, new RequestTracker(Microsoft.Extensions.Logging.Abstractions.NullLogger<RequestTracker>.Instance)).InvokeAsync(context);
        }
    }

    private static ServerActivity Activity(ManualClock clock, int quietMilliseconds = 2000) =>
        new(new StripWolfOptions { InteractiveQuietMilliseconds = quietMilliseconds }, clock);

    /// <summary>Waits until the waiting workers have armed their timers again (they do so on a pool thread)</summary>
    private static async Task UntilTimersAsync(ManualClock clock, int count)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (clock.PendingTimers < count)
        {
            Assert.True(DateTime.UtcNow < deadline, "the waiting workers did not arm their timers");
            await Task.Delay(5, Ct);
        }
    }

    [Fact]
    public void A_request_is_interactive_while_it_runs_and_for_the_quiet_period_after_it()
    {
        var clock = new ManualClock();
        var activity = Activity(clock);
        Assert.False(activity.IsInteractive);

        var request = activity.BeginRequest(interactive: true);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(activity.IsInteractive);
        Assert.Equal(TimeSpan.FromSeconds(2), activity.InteractiveRemaining);

        request.Dispose();
        clock.Advance(TimeSpan.FromMilliseconds(1500));
        Assert.Equal(TimeSpan.FromMilliseconds(500), activity.InteractiveRemaining);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        Assert.False(activity.IsInteractive);

        // background work counts for the idle trimmer, never as interactive
        using (activity.Begin())
        {
            Assert.True(activity.IsBusy);
            Assert.False(activity.IsInteractive);
        }
    }

    [Fact]
    public void Zero_turns_yielding_off_and_the_setting_defaults_to_two_seconds()
    {
        Assert.Equal(2000, new StripWolfOptions().InteractiveQuietMilliseconds);
        var clock = new ManualClock();
        var activity = Activity(clock, quietMilliseconds: 0);
        using var request = activity.BeginRequest(interactive: true);
        Assert.False(activity.IsInteractive);
        Assert.Equal(3, new BackgroundThrottle(activity, clock, 3).Allowed);
    }

    [Fact]
    public async Task Health_probes_and_event_streams_count_neither_as_activity_nor_as_interactive()
    {
        var activity = Activity(new ManualClock());
        activity.TakePending();
        bool? busy = null, interactive = null;
        var middleware = new Pipeline(_ =>
        {
            busy = activity.IsBusy;
            interactive = activity.IsInteractive;
            return Task.CompletedTask;
        }, activity);

        foreach (var path in new[] { "/health", "/alive", "/api/stripwolf/v1/events" })
        {
            await middleware.InvokeAsync(new DefaultHttpContext { Request = { Path = path } });
            Assert.Equal((false, false), (busy, interactive));
        }
        Assert.False(activity.HasPending);

        await middleware.InvokeAsync(new DefaultHttpContext { Request = { Method = "GET", Path = "/api/stripwolf/v1/books/0A/pages/1" } });
        Assert.Equal((true, true), (busy, interactive));
        Assert.True(activity.HasPending);
    }

    [Fact]
    public async Task Writes_count_as_activity_but_not_as_interactive()
    {
        var clock = new ManualClock();
        var activity = Activity(clock);
        activity.TakePending();
        bool? busy = null, interactive = null;
        var middleware = new Pipeline(_ =>
        {
            busy = activity.IsBusy;
            interactive = activity.IsInteractive;
            return Task.CompletedTask;
        }, activity);

        foreach (var method in new[] { "POST", "PATCH", "PUT", "DELETE" })
        {
            await middleware.InvokeAsync(new DefaultHttpContext { Request = { Method = method, Path = "/api/stripwolf/v1/libraries" } });
            Assert.Equal((true, false), (busy, interactive));
            Assert.False(activity.IsInteractive);
        }
        Assert.True(activity.HasPending);
        Assert.Equal(4, new BackgroundThrottle(activity, clock, 4).Allowed);

        // the browser reloading a page after a live update is a read nobody waits for
        var refresh = new DefaultHttpContext { Request = { Method = "GET", Path = "/api/stripwolf/v1/series/list" } };
        refresh.Request.Headers["X-StripWolf-Refresh"] = "live";
        await middleware.InvokeAsync(refresh);
        Assert.Equal((true, false), (busy, interactive));
        Assert.False(activity.IsInteractive);

        await middleware.InvokeAsync(new DefaultHttpContext { Request = { Method = "HEAD", Path = "/api/stripwolf/v1/books/0A/file" } });
        Assert.True(activity.IsInteractive);
    }

    [Theory]
    [InlineData("/api/stripwolf/v1/admin/tasks/progress")]
    [InlineData("/api/stripwolf/v1/admin/libraries/stats")]
    [InlineData("/api/stripwolf/v1/admin/conversions")]
    [InlineData("/api/stripwolf/v1/books/0A/conversion")]
    [InlineData("/api/stripwolf/v1/pairing/0P")]
    [InlineData("/api/stripwolf/v1/admin/imports/folders")]
    [InlineData("/api/stripwolf/v1/admin/imports/7/cover")]
    public async Task Watching_a_scan_does_not_slow_it_down(string path)
    {
        var clock = new ManualClock();
        var activity = Activity(clock);
        bool? interactive = null;
        var middleware = new Pipeline(_ =>
        {
            interactive = activity.IsInteractive;
            return Task.CompletedTask;
        }, activity);

        // the libraries page polls these while a scan runs, without the refresh header (or from another client)
        await middleware.InvokeAsync(new DefaultHttpContext { Request = { Method = "GET", Path = path, QueryString = new("?libraries=true") } });
        Assert.False(interactive);
        Assert.False(activity.IsInteractive);
        Assert.True(activity.HasPending);
        Assert.Equal(4, new BackgroundThrottle(activity, clock, 4).Allowed);
    }

    [Fact]
    public async Task Requests_of_nobody_signed_in_do_not_slow_a_scan_down()
    {
        var clock = new ManualClock();
        var activity = Activity(clock);
        bool? interactive = null;
        var middleware = new Pipeline(_ =>
        {
            interactive = activity.IsInteractive;
            return Task.CompletedTask;
        }, activity, signedIn: false);

        // an uptime checker or a scanner from the internet fetching the login page is not a reader
        var probe = new DefaultHttpContext { Request = { Method = "GET", Path = "/index.html" } };
        probe.Request.Headers.UserAgent = "Go-http-client/1.1";
        await middleware.InvokeAsync(probe);
        Assert.False(interactive);
        Assert.False(activity.IsInteractive);
        Assert.True(activity.HasPending);
        Assert.Null(activity.LastInteractive);
    }

    [Fact]
    public async Task The_admin_pages_do_not_slow_a_scan_down()
    {
        var clock = new ManualClock();
        var activity = Activity(clock);
        var middleware = new Pipeline(_ => Task.CompletedTask, activity);

        // everything the browser asks for on an admin page carries the header, its images the query parameter
        var page = new DefaultHttpContext { Request = { Method = "GET", Path = "/api/stripwolf/v1/admin/duplicates" } };
        page.Request.Headers["X-StripWolf-Refresh"] = "admin";
        await middleware.InvokeAsync(page);
        Assert.False(activity.IsInteractive);
        await middleware.InvokeAsync(new DefaultHttpContext
        {
            Request = { Method = "GET", Path = "/api/stripwolf/v1/books/0A/pages/3/thumbnail", QueryString = new("?refresh=admin") },
        });
        Assert.False(activity.IsInteractive);
        Assert.Null(activity.LastInteractive);

        // the Komga API keeps Komga's query parameters: there a "refresh" is a reader's request like any other
        await middleware.InvokeAsync(new DefaultHttpContext
        {
            Request = { Method = "GET", Path = "/api/v1/books/0A/pages/3", QueryString = new("?refresh=admin") },
        });
        Assert.True(activity.IsInteractive);
    }

    [Fact]
    public async Task A_slowed_down_scan_names_its_latest_reader_until_the_quiet_period_ends()
    {
        var clock = new ManualClock();
        var activity = Activity(clock);
        var throttle = new BackgroundThrottle(activity, clock, 4);
        var middleware = new Pipeline(_ => Task.CompletedTask, activity);
        Assert.Null(throttle.Reader);

        var app = new DefaultHttpContext { Request = { Method = "GET", Path = "/api/v1/books/0A/pages/3", QueryString = new("?zero_based=true") } };
        app.Request.Headers.UserAgent = "Mihon/0.17 (Android 15)";
        await middleware.InvokeAsync(app);
        Assert.Equal(new InteractiveSource("anonymous", "reader@example.org", "Mihon/0.17", "GET /api/v1/books/0A/pages/3"), throttle.Reader);

        // browsers all claim to be Mozilla: no agent
        var browser = new DefaultHttpContext { Request = { Method = "GET", Path = "/api/stripwolf/v1/series/0S" } };
        browser.Request.Headers.UserAgent = "Mozilla/5.0 (X11; Linux x86_64)";
        await middleware.InvokeAsync(browser);
        Assert.Equal(new InteractiveSource("anonymous", "reader@example.org", null, "GET /api/stripwolf/v1/series/0S"), activity.LastInteractive);

        // a long request (a book download) is named while it still runs
        InteractiveSource? during = null;
        var download = new Pipeline(_ =>
        {
            during = throttle.Reader;
            return Task.CompletedTask;
        }, activity);
        await download.InvokeAsync(new DefaultHttpContext { Request = { Method = "GET", Path = "/api/v1/books/0B/file" } });
        Assert.Equal("GET /api/v1/books/0B/file", during?.Request);

        // a long path is shortened
        await middleware.InvokeAsync(new DefaultHttpContext { Request = { Method = "GET", Path = "/" + new string('a', 400) } });
        Assert.Equal(160, activity.LastInteractive!.Request.Length);

        clock.Advance(TimeSpan.FromMilliseconds(2100));
        Assert.Null(throttle.Reader);
    }

    [Theory]
    [InlineData("/api/stripwolf/v1/libraries")]
    [InlineData("/api/stripwolf/v1/books/0A/pages")]
    [InlineData("/api/stripwolf/v1/administration")]
    [InlineData("/api/stripwolf/v1/series/admin")]
    [InlineData("/api/v1/libraries/stats")]
    [InlineData("/api/stripwolf/v1/pairing")]
    public void Only_the_monitoring_reads_are_exempt(string path) => Assert.False(ActivityMiddleware.IsMonitoring(path));

    [Fact]
    public async Task A_scan_uses_every_worker_while_nobody_reads()
    {
        var clock = new ManualClock();
        var throttle = new BackgroundThrottle(Activity(clock), clock, 4);
        var turns = new List<BackgroundThrottle.Turn>();
        for (var i = 0; i < 4; i++)
        {
            var turn = throttle.EnterAsync(Ct);
            Assert.True(turn.IsCompleted);
            turns.Add(await turn);
        }
        var fifth = throttle.EnterAsync(Ct);
        Assert.False(fifth.IsCompleted);

        turns[0].Dispose();
        using var next = await fifth.AsTask().WaitAsync(Wait, Ct);
        Assert.Equal(4, throttle.Running);
        turns.ForEach(turn => turn.Dispose());
    }

    [Fact]
    public async Task While_someone_reads_one_book_at_a_time_and_full_speed_again_after_the_quiet_period()
    {
        var clock = new ManualClock();
        var activity = Activity(clock);
        var throttle = new BackgroundThrottle(activity, clock, 4);
        var request = activity.BeginRequest(interactive: true);

        var first = await throttle.EnterAsync(Ct);
        var second = throttle.EnterAsync(Ct);
        var third = throttle.EnterAsync(Ct);
        Assert.False(second.IsCompleted);
        Assert.False(third.IsCompleted);

        // the reader is done with this page; 1.9 s later the server still counts as in use
        request.Dispose();
        await UntilTimersAsync(clock, 2);
        clock.Advance(TimeSpan.FromMilliseconds(1900));
        await UntilTimersAsync(clock, 2);
        Assert.False(second.IsCompleted);
        Assert.False(third.IsCompleted);

        // quiet again: the waiting workers go on, next to the running one
        clock.Advance(TimeSpan.FromMilliseconds(150));
        using var b = await second.AsTask().WaitAsync(Wait, Ct);
        using var c = await third.AsTask().WaitAsync(Wait, Ct);
        Assert.Equal(3, throttle.Running);
        first.Dispose();
    }

    [Fact]
    public async Task Constant_requests_slow_the_scan_down_but_never_stop_it()
    {
        var clock = new ManualClock();
        var activity = Activity(clock);
        var throttle = new BackgroundThrottle(activity, clock, 4);
        // a client that polls without pause: a request is always in flight
        using var polling = activity.BeginRequest(interactive: true);

        for (var book = 0; book < 20; book++)
        {
            var turn = throttle.EnterAsync(Ct);
            var waiting = throttle.EnterAsync(Ct);
            using (await turn.AsTask().WaitAsync(Wait, Ct))
            {
                Assert.Equal(1, throttle.Running);
                Assert.False(waiting.IsCompleted);
            }
            // the next book starts as soon as the one before it is done
            (await waiting.AsTask().WaitAsync(Wait, Ct)).Dispose();
        }
        Assert.Equal(0, throttle.Running);
    }

    [Fact]
    public async Task Background_threads_run_below_normal_priority_and_end_when_idle()
    {
        var threads = new BackgroundThreads(2);
        Assert.Equal(0, threads.ThreadCount);

        var (name, nice, pool) = await threads.Run(() => (Thread.CurrentThread.Name, ReadNice(), Thread.CurrentThread.IsThreadPoolThread), Ct);

        Assert.Equal("StripWolf background", name);
        Assert.False(pool);
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(BackgroundThreads.Nice, nice);
        }
        Assert.InRange(threads.ThreadCount, 1, 2);

        // more work than threads queues up, and every item runs
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => threads.Run(() =>
        {
            Thread.Sleep(2);
            return i;
        }, Ct)));
        Assert.Equal(Enumerable.Range(0, 20), results);
        Assert.InRange(threads.ThreadCount, 1, 2);
    }

    [Fact]
    public async Task Parallel_work_inside_background_work_does_not_wait_for_the_background_queue()
    {
        // ImageSharp runs its row processing with Parallel.For on TaskScheduler.Current: with the background scheduler current, its
        // parts would queue behind other background work while the calling thread waits for them (a scan was 17 % slower)
        var threads = new BackgroundThreads(1);
        var (current, sum) = await threads.Run(() =>
        {
            var total = 0;
            Parallel.For(0, 16, i =>
            {
                Thread.Sleep(1);
                Interlocked.Add(ref total, i);
            });
            return (TaskScheduler.Current, total);
        }, Ct).WaitAsync(Wait, Ct);

        Assert.Same(TaskScheduler.Default, current);
        Assert.Equal(120, sum);
    }

    /// <summary>The calling thread's nice value from /proc (Linux), else 0</summary>
    private static int ReadNice()
    {
        if (!OperatingSystem.IsLinux())
        {
            return 0;
        }
        var stat = File.ReadAllText("/proc/thread-self/stat");
        // the fields after the command name in parentheses: state is field 3, nice field 19
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        return int.Parse(fields[19 - 3], System.Globalization.CultureInfo.InvariantCulture);
    }
}
