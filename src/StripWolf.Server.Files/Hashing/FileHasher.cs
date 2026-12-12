using System.Buffers;
using System.IO.Hashing;

namespace StripWolf.Server.Files.Hashing;

/// <summary>File hashes as Komga computes them: XXH3 128-bit, seed 0, as lowercase hex of the canonical (big-endian) digest.</summary>
public static class FileHasher
{
    private const int BufferSize = 128 * 1024;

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

    /// <summary>Hashes a file with synchronous reads (for a dedicated background thread).</summary>
    public static string ComputeXxh128(string path, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            BufferSize = 0,
            Options = FileOptions.SequentialScan,
        });
        var hash = new XxHash128();
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, BufferSize)) > 0)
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
        // pooled: a fresh 128 KiB array per file would land on the large object heap
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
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

    /// <summary>Hashes bytes in memory (same format as the file hash).</summary>
    public static string ComputeXxh128(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(XxHash128.Hash(data));
}
