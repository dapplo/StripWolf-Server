using StripWolf.Server.Domain;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ChangeFeedRepository</c></summary>
public interface IChangeFeedRepository
{
    /// <summary>The latest sequence number of the change log</summary>
    Task<long> LatestAsync(CancellationToken cancellationToken = default);

    /// <summary>The changes after <paramref name="after"/>, at most <paramref name="maxRows"/> rows of the change log</summary>
    Task<ChangeFeedBatch> ReadAsync(long after, int maxRows, CancellationToken cancellationToken = default);

    /// <summary>
    /// Which of these series and books <paramref name="access"/> sees (libraries, content restrictions, ignored files), the same
    /// rules as every list. Deleted ones are not checked here: the caller decides by library.
    /// </summary>
    Task<(HashSet<string> Series, HashSet<string> Books)> VisibleAsync(LibraryAccess access, IReadOnlyCollection<string> seriesIds, IReadOnlyCollection<string> bookIds, CancellationToken cancellationToken = default);
}
