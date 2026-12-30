namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// Lets a book's stored CBZ (a smaller copy, or the conversion of a PDF, EPUB or solid archive) take the place of its original once that
/// is gone (docs/architecture.md, "Replacing the originals"): the CBZ moves from the hidden folder of the converted CBZs to the
/// original's folder, or in a library the server only reads to the same folder in the write folder, and the book gets its size and time. The next comparison with the files (<see cref="LibraryScanner"/>) then finds
/// the book moved there, with its id, read progress, details and lists.
/// </summary>
public sealed class OriginalReplacement(
    IBookRepository books,
    IConversionRepository conversions,
    IFileWriteRepository writes,
    ILooseBookRepository looseBooks,
    IComicFiles comicFiles,
    ArchiveCache archives,
    CacheFolders caches,
    ILogger<OriginalReplacement> logger)
{
    /// <summary>
    /// Records the copies that were moved to the place of their original by a server that was killed before it could note it. Runs before
    /// a library's files are compared with the database, which would take such a file for a new book.
    /// </summary>
    public async Task FinishMovesAsync(Library library, CancellationToken cancellationToken)
    {
        foreach (var copy in (await ListOrphansAsync(library, cancellationToken)).Where(copy => !File.Exists(copy.File)))
        {
            await TakePlaceAsync(library, copy, cancellationToken);
        }
    }

    /// <summary>The smaller copies of a library whose original is not there any more; none while its write folder is away</summary>
    public async Task<List<ReplacingCopy>> ListOrphansAsync(Library library, CancellationToken cancellationToken) =>
        LibraryRoots.WriteFolder(library) is { } write && Directory.Exists(write)
            ? (await conversions.ListReplacingAsync(library.Id, cancellationToken)).Where(copy => copy.Current && !File.Exists(copy.Url)).ToList()
            : [];

    /// <summary>
    /// Moves the copy to its new place and records it; returns the path, or null when it cannot (the reason is logged, the copy stays
    /// where it is and the next scan tries again). A server that was killed between the move and the record finds the moved file by the
    /// original's name noted in it.
    /// </summary>
    public async Task<string?> TakePlaceAsync(Library library, ReplacingCopy copy, CancellationToken cancellationToken)
    {
        try
        {
            var info = await books.GetFileInfoAsync(copy.BookId, LibraryAccess.System, cancellationToken);
            var pages = await books.GetPageInfosAsync(copy.BookId, LibraryAccess.System, cancellationToken);
            if (info is null || pages is null || Path.GetDirectoryName(copy.Url) is not { } originalFolder)
            {
                return null;
            }
            var folders = LibraryFolders.Of(library);
            // where the original was when the server may write there, else at the same place in the write folder
            var inRoot = !folders.InWrite(originalFolder);
            var destination = inRoot && library.Writable ? library with { WritePath = null } : library;
            var relative = Path.GetRelativePath(inRoot ? folders.Root : folders.Write!, originalFolder).Replace('\\', '/');
            using var lease = LibraryFiles.OpenSeriesFolder(destination, relative == "." ? "" : relative);
            var originalName = Path.GetFileName(copy.Url);
            var places = StoredCbzs.StoredNames(originalName).Select(name => LibraryFiles.ResolveFile(destination, lease.Path, name));
            // put there by a server that was killed before it could note it
            var target = places.TakeWhile(File.Exists).FirstOrDefault(file => comicFiles.ReadOriginalMark(file) == originalName
                && (!File.Exists(copy.File) || new FileInfo(file).Length == new FileInfo(copy.File).Length));
            string? copied = null;
            if (target is null)
            {
                if (!File.Exists(copy.File))
                {
                    return null;
                }
                target = places.FirstOrDefault(file => !File.Exists(file)) ?? throw new IOException("Every name for the file is taken");
                copied = await LibraryFiles.CopyIntoAsync(destination, copy.File, target, cancellationToken);
            }

            // a library that hashes no files has no hash to keep; one put there before is read for it
            var hash = info.FileHash.Length == 0 ? "" : copied ?? await Task.Run(() => comicFiles.ComputeHash(target, cancellationToken), cancellationToken);
            comicFiles.ForgetCachedFile(target);
            var file = new FileInfo(target);
            var names = copy.Smaller
                ? ConvertedPages.Read(comicFiles, target, pages, CancellationToken.None).ToDictionary(page => page.Number, page => page.FileName)
                : pages.ToDictionary(page => page.Number, page => ConvertedPages.ConvertedEntryName(info, page.Number, page.MediaType));
            await writes.TakeOriginalsPlaceAsync(copy.BookId, hash, file.Length, file.LastWriteTimeUtc, names, CancellationToken.None);
            // a book put in another series by hand stays in it
            if ((await looseBooks.JoinsAsync(library.Id, CancellationToken.None)).TryGetValue(copy.Url, out var series))
            {
                await looseBooks.RenameJoinAsync(library.Id, copy.Url, target, series, CancellationToken.None);
            }
            caches.Pages.RemoveByPrefix(copy.BookId + "-");
            archives.Invalidate(copy.File);
            if (File.Exists(copy.File))
            {
                // the book has its new file already: what cannot be deleted now is cleaned up as a leftover after a later scan
                LibraryFiles.Delete(library, copy.File);
            }
            logger.LogInformation("Book {BookId}: its original is gone, its CBZ takes its place as {File}", copy.BookId, target);
            return target;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Book {BookId}: its CBZ could not take the place of its original: {Reason}", copy.BookId, exception.Message);
            return null;
        }
    }
}
