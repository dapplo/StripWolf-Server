namespace StripWolf.Server.Domain;

/// <summary>Where a book picked on a remote server stands (<see cref="RemoteImport.State"/>)</summary>
public static class RemoteImportStates
{
    /// <summary>Waits for its download (one at a time)</summary>
    public const string Queued = "QUEUED";

    public const string Downloading = "DOWNLOADING";

    /// <summary>In the import folder: from here on it is an import like any file put there (the Import page's list)</summary>
    public const string Downloaded = "DOWNLOADED";

    /// <summary>Could not be downloaded (<see cref="RemoteImport.Error"/>); an admin can try again</summary>
    public const string Failed = "FAILED";

    public static readonly IReadOnlyList<string> All = [Queued, Downloading, Downloaded, Failed];

    /// <summary>A person has to look at it: try again, or take it off the list</summary>
    public static readonly IReadOnlyList<string> ToDecide = [Failed];

    /// <summary>Still to be downloaded</summary>
    public static bool IsOpen(string state) => state is Queued or Downloading;
}

/// <summary>
/// A book an admin picked on a remote server to import (docs/imports.md, "Import from a remote server"). It is downloaded into the
/// import folder of <see cref="LibraryId"/>, into a folder named after its series, and imported from there like any file put there:
/// identified, converted, placed or offered for a decision, and undone the same way.
/// </summary>
public sealed record RemoteImport
{
    public long Id { get; init; }

    /// <summary>The remote server (<see cref="RemoteServer"/>)</summary>
    public string RemoteId { get; init; } = "";

    /// <summary>The book id on the remote</summary>
    public string RemoteBookId { get; init; } = "";

    /// <summary>The library whose import folder it goes into</summary>
    public string LibraryId { get; init; } = "";

    /// <summary>The series title on the remote</summary>
    public string Series { get; init; } = "";

    /// <summary>The series folder name on the remote (when the remote tells it), null for one-shots and when unknown</summary>
    public string? Folder { get; init; }

    /// <summary>The file name on the remote</summary>
    public string FileName { get; init; } = "";

    /// <summary>The size the remote lists, in bytes</summary>
    public long Size { get; init; }

    /// <summary>The remote's XXH3-128 of the file, "" when it has none</summary>
    public string Hash { get; init; } = "";

    /// <summary>The other checksums the remote knows the book by</summary>
    public IReadOnlyList<string> KnownHashes { get; init; } = [];

    /// <summary>The remote's ISBN of the book, "" when it has none</summary>
    public string Isbn { get; init; } = "";

    public bool Oneshot { get; init; }

    /// <summary>One of <see cref="RemoteImportStates"/></summary>
    public string State { get; init; } = RemoteImportStates.Queued;

    /// <summary>Why it failed, in English</summary>
    public string? Error { get; init; }

    /// <summary>Where it is written, relative to the import folder ('/' separated); set once the download starts</summary>
    public string? Path { get; init; }

    /// <summary>Bytes downloaded so far (while it downloads; the full size once downloaded)</summary>
    public long Bytes { get; init; }

    public DateTime CreatedDate { get; init; }

    public DateTime? EndedDate { get; init; }

    /// <summary>The book as the downloader reads it</summary>
    public RemoteBook ToRemoteBook() => new(RemoteBookId, "", "", Series, Folder, FileName, Size, Hash, Isbn, Oneshot, KnownHashes: KnownHashes);
}
