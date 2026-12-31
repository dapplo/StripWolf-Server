namespace StripWolf.Server.Domain;

/// <summary>Things counted in all and per library; one that belongs to two libraries counts for both, so they can add up to more than all</summary>
/// <param name="All">How many there are</param>
/// <param name="Libraries">Library id to count; libraries without any are left out</param>
public sealed record LibraryTally(int All, IReadOnlyDictionary<string, int> Libraries)
{
    /// <summary>A tally of things that belong to one library each</summary>
    public static LibraryTally Of(IReadOnlyDictionary<string, int> libraries) => new(libraries.Values.Sum(), libraries);
}

/// <summary>What waits for an admin, by the page that handles it (<c>GET admin/libraries/attention</c>)</summary>
/// <param name="Ignored">Files that need a look or could not be read (ignored files)</param>
/// <param name="Duplicates">Groups of duplicates without a kept copy</param>
/// <param name="RepeatedPages">Repeated page images no one decided on</param>
/// <param name="LooseBooks">Loose books that are in no series</param>
/// <param name="MissingBooks">Series of which a remote server has a book that was not retrieved yet</param>
/// <param name="Conversions">Conversions that failed</param>
/// <param name="Imports">Files in the import folders that need a decision</param>
/// <param name="RemoteImports">Books picked on a remote server whose download failed</param>
/// <param name="Sync">Series of remote servers that need a decision; they belong to no library yet</param>
/// <param name="Files">Books in the write folder of a writable library, which can move into it</param>
public sealed record LibraryAttention(
    LibraryTally Ignored,
    LibraryTally Duplicates,
    LibraryTally RepeatedPages,
    LibraryTally LooseBooks,
    LibraryTally MissingBooks,
    LibraryTally Conversions,
    LibraryTally Imports,
    LibraryTally RemoteImports,
    int Sync,
    LibraryTally Files);
