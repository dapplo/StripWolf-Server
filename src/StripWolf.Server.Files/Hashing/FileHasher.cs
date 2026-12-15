using System.Buffers;
using System.IO.Hashing;

namespace StripWolf.Server.Files.Hashing;

/// <summary>File hashes as Komga computes them: XXH3 128-bit, seed 0, as lowercase hex of the canonical (big-endian) digest.</summary>
public static class FileHasher
{
    /// <summary>
    /// Bytes per read. Large on purpose: a NAS disk serves a scan's parallel file reads one request at a time, and every switch
    /// between files costs a seek, so few large requests beat many small ones. On a disk limited in requests per second (the NAS
    /// model in docs/benchmarks.md, "Scanning from a slow disk") the first scan of 1,000 books took 75 s with 128 KiB and 44 s with
    /// 1 MiB at the same memory; 4 MiB gained one more second for 40 MiB more resident memory.
    /// </summary>
    public const int ReadSize = 1024 * 1024;

    /// <summary>Hashes a file, streaming it (constant memory).</summary>
    public static async Task<string> ComputeXxh128Async(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            BufferSize = 0,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        });
        return await ComputeXxh128Async(stream, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Hashes a file with synchronous reads (for a dedicated background thread) of <paramref name="readSize"/> bytes (0 or less:
    /// <see cref="ReadSize"/>).
    /// </summary>
    public static string ComputeXxh128(string path, CancellationToken cancellationToken = default, int readSize = 0)
    {
        readSize = readSize > 0 ? readSize : ReadSize;
        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            BufferSize = 0,
            Options = FileOptions.SequentialScan,
        });
        var hash = new XxHash128();
        var buffer = ArrayPool<byte>.Shared.Rent(readSize);
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, readSize)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.Append(buffer.AsSpan(0, read));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return Convert.ToHexStringLower(hash.GetCurrentHash());
    }

    /// <summary>Hashes a stream from its current position to its end.</summary>
    public static async Task<string> ComputeXxh128Async(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var hash = new XxHash128();
        // pooled: a fresh array per file would land on the large object heap
        var buffer = ArrayPool<byte>.Shared.Rent(ReadSize);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, ReadSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                hash.Append(buffer.AsSpan(0, read));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return Convert.ToHexStringLower(hash.GetCurrentHash());
    }

    /// <summary>
    /// Reads a file once from start to end in <see cref="ReadSize"/> reads without hashing it, so the work that follows (the
    /// analysis and the cover of a scan) finds it in the operating system's cache instead of asking the disk for every page.
    /// Returns the bytes read. <paramref name="readSize"/>: bytes per read (0 or less: <see cref="ReadSize"/>).
    /// </summary>
    public static long ReadThrough(string path, CancellationToken cancellationToken = default, int readSize = 0)
    {
        readSize = readSize > 0 ? readSize : ReadSize;
        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            BufferSize = 0,
            Options = FileOptions.SequentialScan,
        });
        var buffer = ArrayPool<byte>.Shared.Rent(readSize);
        try
        {
            long total = 0;
            int read;
            while ((read = stream.Read(buffer, 0, readSize)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                total += read;
            }
            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Hashes bytes in memory (same format as the file hash).</summary>
    public static string ComputeXxh128(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(XxHash128.Hash(data));
}
