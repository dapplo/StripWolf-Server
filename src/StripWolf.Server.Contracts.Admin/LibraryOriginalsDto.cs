namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/conversions/originals</c>: the converted books of a library whose original is still there.
/// <c>POST …/originals/{libraryId}/replace</c> deletes those originals and puts the converted files in their place.
/// </summary>
/// <param name="LibraryId">The library</param>
/// <param name="LibraryName">Its name</param>
/// <param name="Books">Books whose original can be replaced</param>
/// <param name="SmallerCopies">Of those, the books made smaller</param>
/// <param name="OriginalBytes">The size of these originals</param>
/// <param name="ConvertedBytes">The size of the files that take their place</param>
/// <param name="ReadOnlyBooks">Converted books whose original the server may not delete, because the library is not writable</param>
/// <param name="Running">The originals are being replaced, or that waits for a scan of the library</param>
public sealed record LibraryOriginalsDto(string LibraryId, string LibraryName, int Books, int SmallerCopies, long OriginalBytes, long ConvertedBytes,
    int ReadOnlyBooks, bool Running);
