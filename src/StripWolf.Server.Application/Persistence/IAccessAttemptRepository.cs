namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>AccessAttemptRepository</c> (docs/access-log.md)</summary>
public interface IAccessAttemptRepository
{
    /// <summary>
    /// Adds increments to the day rows (creating the missing ones): counters are added, first and last seen widened, the user agent
    /// and account replaced when given, paths merged by method and path (at most <paramref name="maxPaths"/>, the counts of the
    /// others go to <see cref="AccessAttemptDay.UnlistedRequests"/>). <paramref name="signedIn"/> marks existing rows of these
    /// days and addresses as <see cref="AccessAttemptDay.SignedIn"/>.
    /// </summary>
    Task AddAsync(IReadOnlyList<AccessAttemptDay> increments, IReadOnlyCollection<(DateOnly Day, string Address)> signedIn, int maxPaths,
        CancellationToken cancellationToken = default);

    /// <summary>The day rows from <paramref name="since"/> on, newest last request first, at most <paramref name="limit"/></summary>
    Task<IReadOnlyList<AccessAttemptDay>> ListAsync(DateOnly since, int limit, CancellationToken cancellationToken = default);

    /// <summary>Deletes the rows of days before <paramref name="keepFrom"/>, then the oldest beyond <paramref name="maxRows"/>; the number deleted</summary>
    Task<int> PruneAsync(DateOnly keepFrom, int maxRows, CancellationToken cancellationToken = default);

    /// <summary>Deletes the rows of one address, or with null all rows; the number deleted</summary>
    Task<int> ClearAsync(string? address, CancellationToken cancellationToken = default);
}
