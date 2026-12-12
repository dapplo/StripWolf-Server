using StripWolf.Server.Domain;


namespace StripWolf.Server.Application.Persistence;

/// <summary>
/// One copy to clean up (<see cref="DuplicateRepository.CleanupAsync"/>): a book of a decided group that is not the kept copy
/// </summary>
/// <param name="Reason">The group's reason (<see cref="DuplicateReasons"/>)</param>
/// <param name="Key">The group's file hash or ISBN</param>
/// <param name="BookId">The book</param>
/// <param name="LibraryName">Its library</param>
/// <param name="Path">The file's full path as the server sees it (inside a container: the mounted path)</param>
/// <param name="RelativePath">The path inside the library root</param>
/// <param name="Size">File size in bytes</param>
/// <param name="Format">CBZ, CBR, PDF ...</param>
/// <param name="KeptPath">The full path of the copy that is kept</param>
/// <param name="Writable">The server may delete the file: it lies in its library's write folder, or the library is writable</param>
public sealed record DuplicateCleanupRow(string Reason, string Key, string BookId, string LibraryName, string Path, string RelativePath, long Size,
    string Format, string KeptPath, bool Writable);
