namespace StripWolf.Server.Application.Persistence;

/// <summary>A page (1-based) whose bytes in the book's file are damaged, and what went wrong when it was read</summary>
public sealed record DamagedPage(int Number, string Reason);

/// <summary>Port: see the adapter <c>DamagedPageRepository</c></summary>
public interface IDamagedPageRepository
{
    /// <summary>True when a page of the book is known to be damaged</summary>
    Task<bool> AnyAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>Records a damaged page; one that is recorded already stays as it is</summary>
    Task RecordAsync(string bookId, DamagedPage page, CancellationToken cancellationToken = default);

    /// <summary>Replaces what is known about the book: the damaged pages of a complete read, none when every page can be read</summary>
    Task ReplaceAsync(string bookId, IReadOnlyCollection<DamagedPage> pages, CancellationToken cancellationToken = default);
}
