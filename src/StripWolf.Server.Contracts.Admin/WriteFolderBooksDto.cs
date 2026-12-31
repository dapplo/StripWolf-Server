namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/libraries/write-folder</c>: the books of a library that lie in its write folder.
/// <c>POST /api/stripwolf/v1/admin/libraries/{id}/write-folder/move</c> moves them to the same folder under its root, when the library is writable.
/// </summary>
/// <param name="LibraryId">The library</param>
/// <param name="LibraryName">Its name</param>
/// <param name="Books">Books in the write folder</param>
/// <param name="Bytes">The size of their files</param>
/// <param name="Running">They are being moved, or that waits for a scan of the library</param>
public sealed record WriteFolderBooksDto(string LibraryId, string LibraryName, int Books, long Bytes, bool Running);
