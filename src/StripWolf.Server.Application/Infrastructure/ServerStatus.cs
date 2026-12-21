using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// What the server process uses (<c>GET /api/stripwolf/v1/server</c>): memory, processor time, the database and the folders under
/// <c>DataPath</c>. Nothing here touches the database; the two disk caches know their size; the thumbnail and upload folders are
/// walked at most once a minute (thousands of covers on a slow disk), so pressing "Refresh" repeatedly costs nothing.
/// </summary>
public sealed class ServerStatus(ServerPaths paths, IDatabaseMaintenance database, CacheFolders caches, IdleTrimmer trimmer, TimeProvider clock,
    IComicFiles comicFiles, TemperatureGuard? heat = null)
{
    private static readonly TimeSpan FolderSizesValid = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RecentCpuWindow = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private FolderSizes? _folders;
    private (DateTimeOffset At, TimeSpan Cpu)? _lastCpuSample;

    private sealed record FolderSizes(DateTimeOffset MeasuredAt, long ThumbnailsBytes, int ThumbnailsFiles, long UploadsBytes);

    public ServerStatusReport Get()
    {
        var now = clock.GetUtcNow();
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        var startedAt = new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
        var uptime = now - startedAt;
        if (uptime < TimeSpan.Zero)
        {
            uptime = TimeSpan.Zero;
        }
        var processors = Environment.ProcessorCount;
        var cpu = process.TotalProcessorTime;
        double? recentPercent = null;
        double? recentSeconds = null;
        lock (_lock)
        {
            if (_lastCpuSample is { } last && now - last.At is var window && window > TimeSpan.FromSeconds(1) && window <= RecentCpuWindow)
            {
                recentPercent = Percent(cpu - last.Cpu, window, processors);
                recentSeconds = window.TotalSeconds;
            }
            _lastCpuSample = (now, cpu);
        }

        var gc = GC.GetGCMemoryInfo();
        var trimmedAt = trimmer.LastTrimAt;
        var memory = new ServerMemory(
            WorkingSetBytes: process.WorkingSet64,
            PeakWorkingSetBytes: SafePeak(process),
            ManagedHeapBytes: GC.GetTotalMemory(false),
            ManagedCommittedBytes: gc.TotalCommittedBytes,
            SqliteBytes: database.NativeMemoryUsed,
            AvailableBytes: gc.TotalAvailableMemoryBytes,
            Threads: process.Threads.Count,
            Trims: trimmer.Trims,
            LastTrimAt: trimmedAt?.UtcDateTime,
            WorkingSetAfterTrimBytes: trimmedAt is null ? null : trimmer.WorkingSetAfterTrim,
            IdleTrimSeconds: (int)trimmer.Delay.TotalSeconds,
            Container: ContainerMemoryReader.Read() is { } container ? container with { DatabaseCachedBytes = DatabaseCached() } : null);

        var folders = GetFolderSizes(now);
        var databaseFile = database.FilePath ?? "";
        var (free, total) = VolumeSpace(paths.DataPath);
        var storage = new ServerStorage(
            DataPath: paths.DataPath,
            DatabaseFile: databaseFile,
            DatabaseBytes: FileSize(databaseFile),
            DatabaseWalBytes: databaseFile.Length == 0 ? 0 : FileSize(databaseFile + "-wal") + FileSize(databaseFile + "-shm"),
            ThumbnailsBytes: folders.ThumbnailsBytes,
            ThumbnailsFiles: folders.ThumbnailsFiles,
            PageCacheBytes: caches.Pages.TotalBytes,
            PageCacheMaxBytes: caches.Pages.MaxBytes,
            ConvertedCacheBytes: caches.Converted.TotalBytes,
            ConvertedCacheMaxBytes: caches.Converted.MaxBytes,
            UploadsBytes: folders.UploadsBytes,
            FreeBytes: free,
            TotalBytes: total,
            MeasuredAt: folders.MeasuredAt.UtcDateTime);

        return new ServerStatusReport(
            Version: ServerVersion.Current,
            Runtime: RuntimeInformation.FrameworkDescription,
            Os: RuntimeInformation.OSDescription,
            Architecture: RuntimeInformation.ProcessArchitecture.ToString(),
            NativeAot: !RuntimeFeature.IsDynamicCodeSupported,
            StartedAt: startedAt.UtcDateTime,
            UptimeSeconds: Math.Round(uptime.TotalSeconds),
            Processors: processors,
            Cpu: new ServerCpu(Math.Round(cpu.TotalSeconds, 1), Percent(cpu, uptime, processors), recentPercent, recentSeconds is { } s ? Math.Round(s) : null),
            Memory: memory,
            Storage: storage,
            Temperature: heat?.Report);
    }

    /// <summary>The cached bytes of the database file and its write-ahead log (no disk reads); null when they cannot be told</summary>
    private long? DatabaseCached()
    {
        if (database.FilePath is not { Length: > 0 } file || comicFiles.CachedBytes(file) is not { } main)
        {
            return null;
        }
        return main + (File.Exists(file + "-wal") ? comicFiles.CachedBytes(file + "-wal") ?? 0 : 0);
    }

    /// <summary>Gives memory back now ("Free memory now"), like the idle trim</summary>
    public Task TrimAsync(CancellationToken cancellationToken) => trimmer.TrimAsync(cancellationToken);

    private FolderSizes GetFolderSizes(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_folders is { } cached && now - cached.MeasuredAt < FolderSizesValid && now >= cached.MeasuredAt)
            {
                return cached;
            }
        }
        var (thumbnailBytes, thumbnailFiles) = FolderSize(paths.ThumbnailsPath);
        var (uploadBytes, _) = FolderSize(paths.UploadsPath);
        var measured = new FolderSizes(now, thumbnailBytes, thumbnailFiles, uploadBytes);
        lock (_lock)
        {
            _folders = measured;
        }
        return measured;
    }

    /// <summary>Bytes and number of the files in a folder and its subfolders; links are not followed, unreadable entries skipped</summary>
    internal static (long Bytes, int Files) FolderSize(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return (0, 0);
        }
        var enumeration = new FileSystemEnumerable<long>(folder, static (ref entry) => entry.Length, new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false,
        })
        {
            ShouldIncludePredicate = static (ref entry) => !entry.IsDirectory,
        };
        long bytes = 0;
        var files = 0;
        try
        {
            foreach (var length in enumeration)
            {
                bytes += length;
                files++;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // a folder vanished during the walk: what was counted so far is good enough for a status page
        }
        return (bytes, files);
    }

    private static long FileSize(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    private static (long Free, long Total) VolumeSpace(string folder)
    {
        try
        {
            var drive = new DriveInfo(folder);
            return (drive.AvailableFreeSpace, drive.TotalSize);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (0, 0);
        }
    }

    private static long SafePeak(Process process)
    {
        try
        {
            return process.PeakWorkingSet64;
        }
        catch (Exception exception) when (exception is PlatformNotSupportedException or InvalidOperationException)
        {
            return 0;
        }
    }

    private static double Percent(TimeSpan cpu, TimeSpan wall, int processors) =>
        wall <= TimeSpan.Zero ? 0 : Math.Round(Math.Clamp(cpu.TotalSeconds / wall.TotalSeconds / Math.Max(1, processors) * 100, 0, 100), 1);
}
