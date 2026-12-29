namespace StripWolf.Server.Application.Conversion;

/// <summary>Whether the volumes a conversion writes to have room for its CBZ</summary>
public sealed class ConversionSpace(
    IBookRepository books,
    ILibraryRepository libraries,
    ServerPaths paths,
    StripWolfOptions options,
    DiskSpace disk,
    ILogger<ConversionSpace> logger)
{
    /// <summary>A rendered PDF page is expected to take at most this much in the CBZ (<see cref="EstimateBytes"/>)</summary>
    private const long PdfPageEstimateBytes = 1024 * 1024;

    /// <summary>True when <paramref name="exception"/> (or one it wraps) says the disk or the user's quota is full</summary>
    internal static bool IsDiskFull(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            // ENOSPC and EDQUOT on Linux (their errno is the HResult), ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL on Windows
            if (current is IOException { HResult: 28 or 122 or unchecked((int)0x80070070) or unchecked((int)0x80070027) })
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The space a book's CBZ is expected to take: about the source file's size (archives and EPUBs keep their page images, ACBF
    /// loses its base64), for a PDF at least <see cref="PdfPageEstimateBytes"/> per rendered page; doubled for each time the book ran
    /// out of space before
    /// </summary>
    internal static long EstimateBytes(BookFileInfo info, int diskFullTries = 0)
    {
        var bytes = Math.Max(0, info.FileSize);
        if (PdfPages.IsPdf(info))
        {
            bytes = Math.Max(bytes, info.PageCount * PdfPageEstimateBytes);
        }
        return bytes << Math.Min(diskFullTries, 8);
    }

    /// <summary>
    /// The folder with the least room for the job's CBZ among the ones it writes to (the converted cache for cache conversions, the
    /// conversion temp folder and the write folder for library conversions), and whether it has less than the CBZ plus
    /// StripWolf:ConversionReserveBytes. Null when the book is gone (the run reports that). Never throws but for cancellation.
    /// </summary>
    internal async Task<(ConversionPause Pause, bool Short)?> CheckAsync(QueuedConversion job, CancellationToken cancellationToken)
    {
        try
        {
            var info = await books.GetFileInfoAsync(job.BookId, LibraryAccess.System, cancellationToken);
            if (info is null)
            {
                return null;
            }
            var needed = EstimateBytes(info, job.DiskFullTries) + Math.Max(0, options.ConversionReserveBytes);
            var folders = new List<string>(2);
            if (job.Kind is ConversionKinds.Library or ConversionKinds.Smaller)
            {
                folders.Add(paths.ConversionTempPath);
                var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken);
                if (library is not null && LibraryRoots.WriteFolder(library) is { } write && Directory.Exists(write))
                {
                    folders.Add(write);
                }
            }
            else
            {
                folders.Add(paths.ConvertedPath);
            }
            (ConversionPause Pause, bool Short)? tightest = null;
            foreach (var folder in folders)
            {
                var free = disk.Available(folder);
                if (tightest is null || free < tightest.Value.Pause.FreeBytes)
                {
                    tightest = (new ConversionPause(folder, free, needed, DateTime.UtcNow), free < needed);
                }
            }
            return tightest;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogDebug("The free space for converting book {BookId} could not be checked: {Reason}", job.BookId, exception.Message);
            return null;
        }
    }

    /// <summary>The pause of the conversions when the free space could not be checked: for the conversion temp folder</summary>
    internal ConversionPause TempFolder() => new(paths.ConversionTempPath, disk.Available(paths.ConversionTempPath), 0, DateTime.UtcNow);
}
