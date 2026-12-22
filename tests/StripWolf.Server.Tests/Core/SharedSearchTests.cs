using StripWolf.Server.Application.Identification;

namespace StripWolf.Server.Tests.Core;

/// <summary>The waiting books the server's own search and the helpers take from (<see cref="SharedSearch"/>)</summary>
public class SharedSearchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<IBookQueue> List(params string[] books) => Task.FromResult<IBookQueue>(new BookList(books));

    [Fact]
    public async Task A_book_has_one_owner_until_it_is_done()
    {
        var search = new SharedSearches(TimeProvider.System).Of(SearchKind.Barcode, "library");
        await search.FillAsync(() => List("a", "b"), Ct);
        Assert.Equal("a", search.Take());
        // read again meanwhile: the database still names the book the server searches
        await search.FillAsync(() => List("a", "b"), Ct);
        Assert.Equal("b", search.TakeForHelper());
        Assert.Null(search.Take());
        Assert.Null(search.TakeForHelper());
        Assert.False(search.TryTake("a"));

        search.Done("a");
        search.Return("b");
        Assert.Equal("b", search.Take());
        Assert.Null(search.Take());
    }

    [Fact]
    public async Task A_book_done_while_the_list_is_read_does_not_come_again()
    {
        var search = new SharedSearches(TimeProvider.System).Of(SearchKind.Text, "library");
        await search.FillAsync(() => List("a", "b"), Ct);
        Assert.Equal("a", search.Take());
        await search.FillAsync(() =>
        {
            // the list was read before the result was stored
            var stale = List("a", "b");
            search.Done("a");
            return stale;
        }, Ct);
        Assert.Equal("b", search.Take());
        Assert.Null(search.Take());

        // a later list is the truth again: the book's file changed
        search.Done("b");
        await search.FillAsync(() => List("a"), Ct);
        Assert.Equal("a", search.Take());
    }

    [Fact]
    public async Task A_book_no_helper_can_read_waits_for_the_server_even_in_a_new_list()
    {
        var search = new SharedSearches(TimeProvider.System).Of(SearchKind.Barcode, "library");
        await search.FillAsync(() => List("a", "b"), Ct);
        Assert.Equal("a", search.TakeForHelper());
        search.LeaveToServer("a");
        await search.FillAsync(() => List("a", "b"), Ct);
        Assert.Equal("b", search.TakeForHelper());
        Assert.Null(search.TakeForHelper());
        Assert.Equal("a", search.Take());
    }

    [Fact]
    public async Task A_list_is_read_again_only_when_it_is_old_enough()
    {
        var clock = new MonotonicClock();
        var search = new SharedSearches(clock).Of(SearchKind.Barcode, "library");
        Assert.True(await search.FillAsync(() => List(), Ct, TimeSpan.FromMinutes(1)));
        Assert.True(search.WasEmpty);
        Assert.False(await search.FillAsync(() => List("a"), Ct, TimeSpan.FromMinutes(1)));
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(await search.FillAsync(() => List("a"), Ct, TimeSpan.FromMinutes(1)));
        Assert.False(search.WasEmpty);
        Assert.Equal(1, search.Count);
    }

    [Fact]
    public async Task A_failed_read_keeps_the_list()
    {
        var search = new SharedSearches(TimeProvider.System).Of(SearchKind.Barcode, "library");
        await search.FillAsync(() => List("a"), Ct);
        await Assert.ThrowsAsync<IOException>(() => search.FillAsync(() => throw new IOException(), Ct));
        Assert.Equal("a", search.Take());
    }
}

/// <summary>A clock whose timestamps move only by hand</summary>
internal sealed class MonotonicClock : TimeProvider
{
    private long _ticks = TimeSpan.TicksPerDay;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public override DateTimeOffset GetUtcNow() => new(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) + TimeSpan.FromTicks(GetTimestamp()));

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}
