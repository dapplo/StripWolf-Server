namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>RecentSeenRepository</c></summary>
public interface IRecentSeenRepository
{
    /// <summary>Up to when the user has marked the recent lists as seen (UTC), or null when never</summary>
    Task<DateTime?> GetAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Sets it; null forgets it</summary>
    Task SetAsync(string userId, DateTime? until, CancellationToken cancellationToken = default);
}
