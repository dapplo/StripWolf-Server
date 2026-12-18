using System.Security.Cryptography;

namespace StripWolf.Server.Application.Reading;

/// <summary>A CBZ to send with the server's details in its ComicInfo.xml (<see cref="CbzDownloads.OpenWithDetailsAsync"/>)</summary>
/// <param name="Content">The CBZ's bytes (read-only, seekable; the caller disposes it)</param>
/// <param name="Version">Short hex text that changes with the ComicInfo.xml, for the download's ETag</param>
/// <param name="DetailsModified">When the book's or its series' details last changed (UTC)</param>
public sealed record CbzWithDetails(Stream Content, string Version, DateTime DetailsModified);

/// <summary>What <see cref="CbzDownloads.PrepareAsync"/> found</summary>
public enum CbzDetailsState
{
    /// <summary>The file lacks some of the book's details: <see cref="CbzDetails.Changes"/> says which, the patch is ready</summary>
    Changes,

    /// <summary>The file's ComicInfo.xml already says everything the server knows</summary>
    UpToDate,

    /// <summary>The ZIP cannot be patched safely (ZIP64, prepended data, an odd ComicInfo.xml entry, see <see cref="ICbzComicInfoPatch"/>)</summary>
    CannotPatch,

    /// <summary>The file's ComicInfo.xml cannot be read: it is left as it is</summary>
    UnreadableComicInfo,

    /// <summary>The book or its file is gone</summary>
    Gone,
}

/// <summary>A CBZ compared with the book's details (<see cref="CbzDownloads.PrepareAsync"/>)</summary>
/// <param name="State">What was found</param>
/// <param name="Patch">The prepared CBZ (with <see cref="CbzDetailsState.Changes"/>)</param>
/// <param name="ComicInfo">The ComicInfo.xml with the details (with <see cref="CbzDetailsState.Changes"/>)</param>
/// <param name="Changes">The ComicInfo.xml elements that get a value or lose theirs</param>
/// <param name="DetailsModified">When the book's or its series' details last changed (UTC)</param>
public sealed record CbzDetails(CbzDetailsState State, ICbzComicInfoPatch? Patch, byte[]? ComicInfo, IReadOnlyList<ComicInfoElement> Changes,
    DateTime DetailsModified)
{
    public static CbzDetails Of(CbzDetailsState state) => new(state, null, null, [], default);
}

/// <summary>
/// CBZ downloads with the book's details (docs/comicinfo.md, "ComicInfo.xml in downloads"): what the server knows about a book and
/// its series and the file's ComicInfo.xml does not say yet (<see cref="DownloadComicInfo"/>) is written into the ComicInfo.xml of the
/// sent CBZ. The file on disk is never changed: the bytes are put together while they are sent (<see cref="ICbzComicInfoPatch"/>).
/// </summary>
public sealed class CbzDownloads(
    IComicFiles comicFiles,
    IBookRepository books,
    ISeriesRepository series,
    ILibraryRepository libraries,
    ILogger<CbzDownloads> logger)
{
    /// <summary>
    /// The CBZ at <paramref name="path"/> (the book's own file or the CBZ the server made of it) with the book's details in its
    /// ComicInfo.xml; null when the file already says everything the server knows, or cannot be patched (then the file is sent as it is).
    /// </summary>
    public async Task<CbzWithDetails?> OpenWithDetailsAsync(BookFileInfo info, string path, CancellationToken cancellationToken)
    {
        var details = await PrepareAsync(info, path, cancellationToken);
        if (details.State != CbzDetailsState.Changes)
        {
            if (details.State is CbzDetailsState.CannotPatch or CbzDetailsState.UnreadableComicInfo)
            {
                logger.LogDebug("Book {BookId}: the CBZ cannot be sent with details ({State}), it is sent as it is", info.Id, details.State);
            }
            return null;
        }
        try
        {
            return new CbzWithDetails(details.Patch!.Open(details.ComicInfo!), Convert.ToHexStringLower(SHA256.HashData(details.ComicInfo!).AsSpan(0, 8)),
                details.DetailsModified);
        }
        catch (IOException exception)
        {
            logger.LogDebug("Book {BookId}: the CBZ changed while it was prepared ({Reason}), it is sent as it is", info.Id, exception.Message);
            return null;
        }
    }

    /// <summary>
    /// Compares the ComicInfo.xml of the CBZ at <paramref name="path"/> with the book's details (<see cref="DownloadComicInfo"/>) and,
    /// when they differ, prepares the CBZ with them (<see cref="CbzDetails"/>): for a download, and for writing them into the file
    /// (<see cref="FileDetails.FileDetailsService"/>)
    /// </summary>
    public async Task<CbzDetails> PrepareAsync(BookFileInfo info, string path, CancellationToken cancellationToken)
    {
        var book = await books.GetAsync(info.Id, "", LibraryAccess.System, cancellationToken);
        if (book is null)
        {
            return CbzDetails.Of(CbzDetailsState.Gone);
        }
        var seriesOfBook = await series.GetAsync(info.SeriesId, "", LibraryAccess.System, cancellationToken);
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken);
        var patch = comicFiles.PrepareComicInfoPatch(path);
        if (patch is null)
        {
            return CbzDetails.Of(File.Exists(path) ? CbzDetailsState.CannotPatch : CbzDetailsState.Gone);
        }
        ComicInfo? file = null;
        if (patch.ComicInfo is { } own)
        {
            file = ComicInfoParser.Parse(own);
            if (file is null)
            {
                // a ComicInfo.xml that cannot be read is left as it is: replacing it would lose what a person may still read in it
                return CbzDetails.Of(CbzDetailsState.UnreadableComicInfo);
            }
        }
        var fileTitles = new[] { info.Name, BookNameParser.Parse(info.Name, NamingRules.For(library?.NamingLanguages)).DisplayTitle };
        var changes = DownloadComicInfo.Changes(file, book.Metadata, seriesOfBook?.Metadata, fileTitles, library?.ImportComicInfoSeriesAppendVolume ?? true);
        if (changes.Count == 0)
        {
            return CbzDetails.Of(CbzDetailsState.UpToDate);
        }
        var comicInfo = ComicInfoRewriter.SetElements(patch.ComicInfo ?? [], changes);
        if (comicInfo is null)
        {
            return CbzDetails.Of(CbzDetailsState.UnreadableComicInfo);
        }
        var modified = seriesOfBook is { } s && s.Metadata.LastModified > book.Metadata.LastModified ? s.Metadata.LastModified : book.Metadata.LastModified;
        return new CbzDetails(CbzDetailsState.Changes, patch, comicInfo, changes, modified);
    }
}
