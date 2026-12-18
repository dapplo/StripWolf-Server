using System.Security.Cryptography;

namespace StripWolf.Server.Application.Reading;

/// <summary>A CBZ to send with the server's details in its ComicInfo.xml (<see cref="CbzDownloads.OpenWithDetailsAsync"/>)</summary>
/// <param name="Content">The CBZ's bytes (read-only, seekable; the caller disposes it)</param>
/// <param name="Version">Short hex text that changes with the ComicInfo.xml, for the download's ETag</param>
/// <param name="DetailsModified">When the book's or its series' details last changed (UTC)</param>
public sealed record CbzWithDetails(Stream Content, string Version, DateTime DetailsModified);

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
        var book = await books.GetAsync(info.Id, "", LibraryAccess.System, cancellationToken);
        if (book is null)
        {
            return null;
        }
        var seriesOfBook = await series.GetAsync(info.SeriesId, "", LibraryAccess.System, cancellationToken);
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken);
        var patch = comicFiles.PrepareComicInfoPatch(path);
        if (patch is null)
        {
            logger.LogDebug("Book {BookId}: the CBZ cannot be sent with details, it is sent as it is", info.Id);
            return null;
        }
        ComicInfo? file = null;
        if (patch.ComicInfo is { } own)
        {
            file = ComicInfoParser.Parse(own);
            if (file is null)
            {
                // a ComicInfo.xml that cannot be read is left as it is: replacing it would lose what a person may still read in it
                return null;
            }
        }
        var fileTitles = new[] { info.Name, BookNameParser.Parse(info.Name, NamingRules.For(library?.NamingLanguages)).DisplayTitle };
        var changes = DownloadComicInfo.Changes(file, book.Metadata, seriesOfBook?.Metadata, fileTitles, library?.ImportComicInfoSeriesAppendVolume ?? true);
        if (changes.Count == 0)
        {
            return null;
        }
        var comicInfo = ComicInfoRewriter.SetElements(patch.ComicInfo ?? [], changes);
        if (comicInfo is null)
        {
            return null;
        }
        try
        {
            var modified = seriesOfBook is { } s && s.Metadata.LastModified > book.Metadata.LastModified ? s.Metadata.LastModified : book.Metadata.LastModified;
            return new CbzWithDetails(patch.Open(comicInfo), Convert.ToHexStringLower(SHA256.HashData(comicInfo).AsSpan(0, 8)), modified);
        }
        catch (IOException exception)
        {
            logger.LogDebug("Book {BookId}: the CBZ changed while it was prepared ({Reason}), it is sent as it is", info.Id, exception.Message);
            return null;
        }
    }
}
