using System.Globalization;

namespace StripWolf.Server.Application.Reading;

/// <summary>
/// From when on the StripWolf API's recent lists (recently added books, recently added series, recently updated series) show books
/// and series: each user marks them as seen (<see cref="MarkSeenAsync"/>), and an admin can clear them for everyone
/// (<see cref="ClearAsync"/>); the later moment counts. Only these moments are saved, no book or series changes, so both can be
/// taken back. The Komga API's lists stay as Komga's.
/// </summary>
public sealed class RecentLists(IServerSettingRepository settings, IRecentSeenRepository seen, TimeProvider clock)
{
    /// <summary>The setting that holds when an admin cleared the lists (round-trip UTC time); not set while they are not cleared</summary>
    public const string SettingName = "recent_lists_cleared";

    /// <summary>The user's lists only hold what is newer than this (UTC); null: everything</summary>
    public async Task<DateTime?> SinceAsync(string userId, CancellationToken cancellationToken = default) =>
        (await StateAsync(userId, cancellationToken)).Since;

    /// <summary>From when on the user's lists show books and series, and up to when they marked them as seen</summary>
    public async Task<RecentState> StateAsync(string userId, CancellationToken cancellationToken = default)
    {
        // read before the lists: what is added from here on is newer than this answer
        var now = clock.GetUtcNow().UtcDateTime;
        var cleared = await ClearedAsync(cancellationToken);
        var mine = await seen.GetAsync(userId, cancellationToken);
        return new RecentState(cleared is null || mine > cleared ? mine : cleared, mine, now);
    }

    /// <summary>The user has seen what came up to <paramref name="until"/> (at most now)</summary>
    public Task MarkSeenAsync(string userId, DateTime until, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return seen.SetAsync(userId, until < now ? until : now, cancellationToken);
    }

    /// <summary>The user's lists show everything again (after an admin's clearing: everything since then)</summary>
    public Task ForgetSeenAsync(string userId, CancellationToken cancellationToken = default) => seen.SetAsync(userId, null, cancellationToken);

    /// <summary>When an admin cleared the lists for everyone (UTC), or null</summary>
    public async Task<DateTime?> ClearedAsync(CancellationToken cancellationToken = default) =>
        DateTime.TryParse(await settings.GetAsync(SettingName, cancellationToken), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var cleared)
            ? cleared.ToUniversalTime()
            : null;

    /// <summary>Clears the lists for everyone now, returns the moment (UTC)</summary>
    public async Task<DateTime> ClearAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await settings.SetAsync(SettingName, now.ToString("O", CultureInfo.InvariantCulture), cancellationToken);
        return now;
    }

    /// <summary>Takes the clearing back</summary>
    public Task RestoreAsync(CancellationToken cancellationToken = default) => settings.SetAsync(SettingName, null, cancellationToken);
}

/// <summary>A user's state of the recent lists</summary>
/// <param name="Since">The lists only hold what is newer (UTC); null: everything</param>
/// <param name="Seen">Up to when the user marked them as seen (UTC), null when never</param>
/// <param name="Now">The server's time before the state was read (UTC)</param>
public sealed record RecentState(DateTime? Since, DateTime? Seen, DateTime Now);
