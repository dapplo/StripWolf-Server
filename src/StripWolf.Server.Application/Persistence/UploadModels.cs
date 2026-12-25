

namespace StripWolf.Server.Application.Persistence;

/// <summary>A stored upload session (table <c>upload</c>); the bytes are in a temp file named after <see cref="Id"/></summary>
public sealed record UploadSessionRow(
    string Id,
    string UserId,
    string LibraryId,
    string? Series,
    string FileName,
    long Size,
    string? Xxh128,
    string? ReplacesBookId,
    long Received,
    DateTime Created,
    DateTime LastModified,
    string? Placement = null);


/// <summary>Outcome of <see cref="IUploadRepository.CreateAsync"/></summary>
public enum UploadCreateResult
{
    Created,

    /// <summary>The user has the maximum number of open sessions</summary>
    TooManyForUser,

    /// <summary>The server has the maximum number of open sessions</summary>
    TooManyInTotal,
}


/// <summary>Where a book's file lives and how it relates to uploads (see <see cref="IUploadRepository.GetFileStateAsync"/>)</summary>
public sealed record BookFileState(
    string BookId,
    string SeriesId,
    string LibraryId,
    bool Writable,
    string Url,
    string? UploadedBy,
    DateTime? UploadedDate,
    string? Supersedes,
    string? SupersededBy,
    int PageCount,
    bool Converted = false,
    string SeriesUrl = "");
