namespace StripWolf.Server.Application.Helpers;

/// <summary>The server a helper works for</summary>
/// <param name="Address">Its address, without a trailing slash</param>
/// <param name="Key">The helper's key</param>
public sealed record HelperConnection(string Address, string Key);

/// <summary>Port: the helper's side of the conversation with its server (docs/helpers.md), over HTTP</summary>
public interface IHelperServer
{
    /// <summary>Turns a code of the server's admin page into a key</summary>
    /// <exception cref="HelperServerException">The code is not valid, or the server cannot be reached.</exception>
    Task<HelperPairAnswer> PairAsync(string address, HelperPairRequest request, CancellationToken cancellationToken);

    /// <summary>The folders of the libraries on the server</summary>
    /// <exception cref="HelperServerException">The server cannot be reached or does not know the helper.</exception>
    Task<HelperFolders> FoldersAsync(HelperConnection connection, CancellationToken cancellationToken);

    /// <summary>Hands in results and asks for books</summary>
    /// <exception cref="HelperServerException">The server cannot be reached or does not know the helper.</exception>
    Task<HelperWorkAnswer> WorkAsync(HelperConnection connection, HelperWorkRequest request, CancellationToken cancellationToken);

    /// <summary>A page of a book the helper has (positioned at the start; the caller disposes it), null when the server cannot read it</summary>
    /// <exception cref="HelperServerException">The server cannot be reached or does not know the helper.</exception>
    Task<PooledBufferStream?> ReadPageAsync(HelperConnection connection, string bookId, int page, CancellationToken cancellationToken);

    /// <summary>The helper stops for good: the server forgets it</summary>
    /// <exception cref="HelperServerException">The server cannot be reached or does not know the helper.</exception>
    Task LeaveAsync(HelperConnection connection, CancellationToken cancellationToken);
}

/// <summary>What went wrong with the server</summary>
public enum HelperServerProblem
{
    /// <summary>No answer, or not one of a StripWolf Server: worth trying again</summary>
    Unreachable,

    /// <summary>The server does not know the helper (any more): it was removed, or the code is wrong</summary>
    NotAllowed,

    /// <summary>The server has no helpers: it is older than this program</summary>
    TooOld,
}

/// <summary>The server did not do what a helper asked for; the message is for people</summary>
public sealed class HelperServerException(HelperServerProblem problem, string message, Exception? inner = null) : Exception(message, inner)
{
    public HelperServerProblem Problem => problem;
}
