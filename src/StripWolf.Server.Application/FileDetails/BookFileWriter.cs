namespace StripWolf.Server.Application.FileDetails;

/// <summary>
/// Rewrites a book's file as a whole (<see cref="LibraryFiles.Replace"/>: a temp file in the same folder, then one atomic rename), one
/// file at a time, and records the write so the book stays the same book: its own CBZ keeps the book's file hash (clients do not see
/// a replaced file, duplicates still match it) and takes the new size and time without a new analysis
/// (<see cref="IFileWriteRepository.RecordWriteAsync"/>); a CBZ kept of another format keeps its stamp. Used for panels
/// (docs/panels.md) and details (docs/comicinfo.md, "Writing details into the files"); the pages never change.
/// </summary>
public sealed class BookFileWriter(
    IComicFiles comicFiles,
    IFileWriteRepository writes,
    ConversionService conversions,
    ArchiveCache archives,
    ILogger<BookFileWriter> logger)
{
    /// <summary>One file rewrite at a time: each reads and writes a whole book</summary>
    private static readonly SemaphoreSlim FileWrites = new(1, 1);

    /// <summary>
    /// Writes <paramref name="target"/> (<see cref="WriteTargetState.Writable"/> or <see cref="WriteTargetState.Converted"/>) with what
    /// <paramref name="write"/> writes and records it. <paramref name="detailsWritten"/>: the file now holds the book's details. Throws
    /// what <see cref="LibraryFiles.Replace"/> and <paramref name="write"/> throw; the file is then as it was.
    /// </summary>
    public async Task<T> RewriteAsync<T>(BookFileInfo info, WriteTarget target, Func<Stream, T> write, bool detailsWritten, CancellationToken cancellationToken)
    {
        if (target is not { State: WriteTargetState.Writable or WriteTargetState.Converted, Library: { } library, Path: { } path })
        {
            throw new InvalidOperationException("The book's file cannot be written: " + target.State);
        }
        await FileWrites.WaitAsync(cancellationToken);
        try
        {
            var (result, hash) = await Task.Run(() =>
            {
                T written = default!;
                LibraryFiles.Replace(library, path, output => written = write(output));
                // the file as written, read back once (it is still in the operating system's cache): its hash tells a later read of
                // it from a file someone else puts there
                return (written, target.State == WriteTargetState.Writable ? comicFiles.ComputeHash(path, cancellationToken) : "");
            }, cancellationToken);
            comicFiles.ForgetCachedFile(path);
            archives.Invalidate(path);
            if (target.State == WriteTargetState.Writable)
            {
                var file = new FileInfo(path);
                await writes.RecordWriteAsync(info.Id, hash, file.Length, file.LastWriteTimeUtc, detailsWritten, cancellationToken);
            }
            else
            {
                // the stored CBZ belongs to the book as it is: only its size changed
                await conversions.RecordStoredSizeAsync(info, path, cancellationToken);
                if (detailsWritten)
                {
                    await writes.MarkDetailsCheckedAsync(info.Id, cancellationToken);
                }
            }
            logger.LogDebug("Book {BookId}: rewrote {Path}", info.Id, path);
            return result;
        }
        finally
        {
            FileWrites.Release();
        }
    }
}
