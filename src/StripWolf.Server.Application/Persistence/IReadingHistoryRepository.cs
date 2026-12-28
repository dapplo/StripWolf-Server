namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ReadingHistoryRepository</c></summary>
public interface IReadingHistoryRepository
{
    /// <summary>What the user read and when, newest first</summary>
    Task<ResultPage<ReadingHistoryEntry>> ListAsync(string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>Removes one entry of the user, or all of them with <paramref name="id"/> null; returns how many. Read progress stays.</summary>
    Task<int> DeleteAsync(string userId, string? id, CancellationToken cancellationToken = default);
}
