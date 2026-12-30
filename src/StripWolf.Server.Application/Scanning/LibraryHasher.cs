using System.Diagnostics;

namespace StripWolf.Server.Application.Scanning;

/// <summary>The checksums of a library's files, read when nothing else is left to do</summary>
public sealed class LibraryHasher(
    ILibraryRepository libraries,
    IScanRepository scans,
    IBookRepository books,
    BookProcessor processor,
    ServerActivity activity,
    BackgroundPause pause,
    UnfinishedWork unfinished,
    TimeProvider clock,
    ILogger<LibraryHasher> logger)
{
    /// <summary>How often a long run writes its progress to the log</summary>
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(30);

    /// <summary>The longest pause between two files that the hashing makes while someone reads</summary>
    private static readonly TimeSpan MaxHashGap = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Hashes the files that have no hash yet (low priority, after everything else), one at a time; while someone reads, it pauses
    /// after each file as long as the file took (at most <see cref="MaxHashGap"/>)
    /// </summary>
    public async Task HashAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is null || library.Unavailable || !library.HashFiles)
        {
            return;
        }
        var pending = (await scans.ListBookFilesAsync(libraryId, cancellationToken)).Where(book => !book.Deleted && book.FileHash.Length == 0).ToList();
        if (pending.Count == 0)
        {
            return;
        }
        logger.LogInformation("Hashing {Count} files of library {Library}", pending.Count, library.Name);
        var progress = Stopwatch.StartNew();
        var done = 0;
        foreach (var row in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await pause.WaitAsync(cancellationToken);
            if (await books.GetFileInfoAsync(row.Id, LibraryAccess.System, cancellationToken) is { } info)
            {
                var took = Stopwatch.StartNew();
                await processor.HashAsync(info, library, cancellationToken);
                // while someone reads, the disk is theirs at least half the time: a whole-file read competes with their page reads
                // on the same disks (the low I/O priority helps only where the kernel's I/O scheduler honours it)
                if (activity.IsInteractive)
                {
                    await Task.Delay(Min(took.Elapsed, MaxHashGap), clock, cancellationToken);
                }
            }
            if (++done < pending.Count && progress.Elapsed > ProgressInterval)
            {
                logger.LogInformation("Library {Library}: hashed {Done} of {Total} files", library.Name, done, pending.Count);
                progress.Restart();
            }
        }
        logger.LogInformation("Hashed {Count} files of library {Library}", pending.Count, library.Name);
        // files with a hash now may have results in an uploaded identification file
        await unfinished.QueueAsync(library, cancellationToken, task => task is ApplyIdentificationFileTask);
    }

    /// <summary>Whether <see cref="HashAsync"/> would find files without a hash (<see cref="UnfinishedWork"/>)</summary>
    public async Task<bool> HasFilesToHashAsync(Library library, CancellationToken cancellationToken) =>
        library is { Unavailable: false, HashFiles: true }
        && (await scans.ListBookFilesAsync(library.Id, cancellationToken)).Any(book => !book.Deleted && book.FileHash.Length == 0);

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
