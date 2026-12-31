namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/libraries/attention</c>: how many things wait for an admin on each page about the libraries, in all
/// and per library (the numbers on the tabs of the browser's Libraries page)
/// </summary>
/// <param name="All">Over every library the admin sees</param>
/// <param name="Libraries">
/// Library id to its counts, every visible library. A group of duplicates or a repeated page in two libraries counts for both, so
/// the libraries can add up to more than <paramref name="All"/>.
/// </param>
public sealed record LibrariesAttentionDto(LibraryAttentionDto All, IReadOnlyDictionary<string, LibraryAttentionDto> Libraries);

/// <summary>What waits for an admin</summary>
/// <param name="Ignored">Files that need a look or could not be read (<c>GET admin/ignored/summary</c>: <c>needsALook</c> + <c>failed</c>)</param>
/// <param name="Duplicates">Groups of duplicates without a kept copy (<c>GET admin/duplicates?decided=false</c>)</param>
/// <param name="RepeatedPages">Repeated page images no one decided on (<c>GET admin/page-hashes/unknown</c>)</param>
/// <param name="LooseBooks">Loose books that are in no series (<c>GET admin/loose-books</c>)</param>
/// <param name="MissingBooks">Series of which a remote server has a book to retrieve (<c>GET admin/missing-books</c>)</param>
/// <param name="Conversions">Conversions that failed (<c>GET admin/conversions</c>: <c>failures</c>)</param>
/// <param name="Imports">Files in the import folders that need a decision (<c>GET admin/imports</c>)</param>
/// <param name="RemoteImports">Books picked on a remote server whose download failed (<c>GET admin/imports/remote</c>)</param>
/// <param name="Sync">Series of remote servers that need a decision; 0 per library, as they belong to none yet</param>
/// <param name="Files">Books in the write folder of a writable library, which can move into it (<c>GET admin/libraries/write-folder</c>)</param>
public sealed record LibraryAttentionDto(
    int Ignored,
    int Duplicates,
    int RepeatedPages,
    int LooseBooks,
    int MissingBooks,
    int Conversions,
    int Imports,
    int RemoteImports,
    int Sync,
    int Files = 0);
