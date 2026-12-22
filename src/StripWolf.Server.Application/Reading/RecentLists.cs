using System.Globalization;

namespace StripWolf.Server.Application.Reading;

/// <summary>
/// The recently added books, recently added series and recently updated series of the StripWolf API. An admin can clear them for
/// everyone: from then on they only hold what was added or updated later. Only the moment is saved (setting
/// <see cref="SettingName"/>), no book or series changes, so <see cref="RestoreAsync"/> brings the full lists back. The Komga API's
/// lists stay as Komga's.
/// </summary>
public sealed class RecentLists(IServerSettingRepository settings, TimeProvider clock)
{
    /// <summary>The setting that holds when the lists were cleared (round-trip UTC time); not set while they hold everything</summary>
    public const string SettingName = "recent_lists_cleared";

    /// <summary>When the lists were cleared (UTC), or null while they hold everything</summary>
    public async Task<DateTime?> ClearedAsync(CancellationToken cancellationToken = default) =>
        DateTime.TryParse(await settings.GetAsync(SettingName, cancellationToken), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var cleared)
            ? cleared.ToUniversalTime()
            : null;

    /// <summary>Clears the lists now, returns the moment (UTC)</summary>
    public async Task<DateTime> ClearAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await settings.SetAsync(SettingName, now.ToString("O", CultureInfo.InvariantCulture), cancellationToken);
        return now;
    }

    /// <summary>The lists hold everything again</summary>
    public Task RestoreAsync(CancellationToken cancellationToken = default) => settings.SetAsync(SettingName, null, cancellationToken);
}
