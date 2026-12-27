namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// Lets a book's smaller copy take the place of an original that is gone (deleted by an admin, here or by hand in the library): the CBZ
/// moves from the hidden folder of the converted CBZs to where a book of the library belongs, the original's folder in the write
/// folder, and the book gets its size and time. The next comparison with the files (<see cref="LibraryScanner"/>) then finds
/// the book moved there, with its id, read progress, details and lists.
/// </summary>
public sealed class SmallerCopies(
    IBookRepository books,
    IConversionRepository conversions,
    IFileWriteRepository writes,
    ILooseBookRepository looseBooks,
    IComicFiles comicFiles,
    ArchiveCache archives,
    CacheFolders caches,
    ILogger<SmallerCopies> logger)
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
    public async Task<List<SmallerCopy>> ListOrphansAsync(Library library, CancellationToken cancellationToken) =>
        LibraryRoots.WriteFolder(library) is { } write && Directory.Exists(write)
            ? (await conversions.ListSmallerAsync(library.Id, cancellationToken)).Where(copy => copy.Current && !File.Exists(copy.Url)).ToList()
            : [];

    /// <summary>
    /// Moves the copy to its new place and records it; returns the path, or null when it cannot (the reason is logged, the copy stays
    /// where it is and the next scan tries again). A server that was killed between the move and the record finds the moved file by the
    /// original's name noted in it.
    /// </summary>
    public async Task<string?> TakePlaceAsync(Library library, SmallerCopy copy, CancellationToken cancellationToken)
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
            var relative = Path.GetRelativePath(folders.InWrite(originalFolder) ? folders.Write! : folders.Root, originalFolder).Replace('\\', '/');
            using var lease = LibraryFiles.OpenSeriesFolder(library, relative == "." ? "" : relative);
            var originalName = Path.GetFileName(copy.Url);
            var places = ConversionService.StoredNames(originalName).Select(name => LibraryFiles.ResolveFile(library, lease.Path, name));
            string target;
            if (File.Exists(copy.File))
            {
                target = places.FirstOrDefault(file => !File.Exists(file)) ?? throw new IOException("Every name for the file is taken");
                LibraryFiles.MoveInto(library, copy.File, target, overwrite: false);
                archives.Invalidate(copy.File);
            }
            else if (places.TakeWhile(File.Exists).FirstOrDefault(file => comicFiles.ReadOriginalMark(file) == originalName) is { } moved)
            {
                target = moved;
            }
            else
            {
                return null;
            }

            // a library that hashes no files has no hash to keep
            var hash = info.FileHash.Length == 0 ? "" : await Task.Run(() => comicFiles.ComputeHash(target, cancellationToken), cancellationToken);
            comicFiles.ForgetCachedFile(target);
            var file = new FileInfo(target);
            await writes.TakeOriginalsPlaceAsync(copy.BookId, hash, file.Length, file.LastWriteTimeUtc,
                pages.ToDictionary(page => page.Number, page => ConversionService.PageEntryName(page.Number, page.MediaType)), CancellationToken.None);
            // a book put in another series by hand stays in it
            if ((await looseBooks.JoinsAsync(library.Id, CancellationToken.None)).TryGetValue(copy.Url, out var series))
            {
                await looseBooks.RenameJoinAsync(library.Id, copy.Url, target, series, CancellationToken.None);
            }
            caches.Pages.RemoveByPrefix(copy.BookId + "-");
            logger.LogInformation("Book {BookId}: its original is gone, the smaller copy takes its place as {File}", copy.BookId, target);
            return target;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Book {BookId}: the smaller copy could not take the place of its original: {Reason}", copy.BookId, exception.Message);
            return null;
        }
    }
}
