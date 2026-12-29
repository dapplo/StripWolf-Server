namespace StripWolf.Server.Application.FileDetails;

/// <summary>Where the server may write into a book's file (<see cref="WriteTargets"/>)</summary>
public enum WriteTargetState
{
    /// <summary>A CBZ in a writable library or its write folder: the book's own file is written</summary>
    Writable,

    /// <summary>Another format whose library keeps a CBZ of it in the write folder: that CBZ is written</summary>
    Converted,

    /// <summary>The same, but that CBZ is not made yet: a conversion makes it (and takes the book's details and panels into it)</summary>
    Convert,

    /// <summary>That CBZ is being made</summary>
    Converting,

    /// <summary>A CBZ the server may not change (a read-only library without a write folder holding it)</summary>
    ReadOnly,

    /// <summary>Not a CBZ (or not analyzed) and no CBZ of it kept: nothing to write into</summary>
    Format,

    /// <summary>The file is not there</summary>
    Missing,
}

/// <summary>The file to write for a book, as <see cref="WriteTargets.ResolveAsync"/> found it</summary>
/// <param name="State">Where the server may write</param>
/// <param name="Library">The book's library (null when unknown or unavailable)</param>
/// <param name="Path">The file to write (with <see cref="WriteTargetState.Writable"/>, <see cref="WriteTargetState.Converted"/> and
/// <see cref="WriteTargetState.ReadOnly"/>)</param>
public sealed record WriteTarget(WriteTargetState State, Library? Library, string? Path);

/// <summary>
/// Which file the server may write into for a book (its panels, docs/panels.md; its details, docs/comicinfo.md "Writing details into
/// the files"): a CBZ where the server may change files (the library's write folder, or a writable library), else the CBZ its
/// library keeps of another format in the write folder. Nothing else is ever written: originals of other formats stay as they are.
/// </summary>
public sealed class WriteTargets(ILibraryRepository libraries, ConversionTargets targets, ConversionQueue queue, StoredCbzs storedCbzs)
{
    public async Task<WriteTarget> ResolveAsync(BookFileInfo info, CancellationToken cancellationToken)
    {
        if (info.MediaStatus != "READY")
        {
            return new WriteTarget(WriteTargetState.Format, null, null);
        }
        if (await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) is not { Unavailable: false } library
            || LibraryRoots.ResolveBookPath(info.Url, library) is not { } path || !File.Exists(path))
        {
            return new WriteTarget(WriteTargetState.Missing, null, null);
        }
        if (PageFiles.FormatOf(info) == BookFormat.Cbz)
        {
            return new WriteTarget(LibraryFiles.CanDelete(library, path) ? WriteTargetState.Writable : WriteTargetState.ReadOnly, library, path);
        }
        if (!await targets.StoresCbzAsync(info, cancellationToken))
        {
            return new WriteTarget(WriteTargetState.Format, library, null);
        }
        if (queue.IsConverting(info.Id))
        {
            return new WriteTarget(WriteTargetState.Converting, library, null);
        }
        return await storedCbzs.CurrentAsync(info, cancellationToken) is { } stored && LibraryFiles.CanDelete(library, stored)
            ? new WriteTarget(WriteTargetState.Converted, library, stored)
            : new WriteTarget(WriteTargetState.Convert, library, null);
    }
}
