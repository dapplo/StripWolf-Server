using System.IO.Hashing;

namespace StripWolf.Server.Core.Hashing;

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

    /// <summary>Hashes a stream from its current position to its end.</summary>
    public static async Task<string> ComputeXxh128Async(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var hash = new XxHash128();
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hash.Append(buffer.AsSpan(0, read));
        }

        return Convert.ToHexStringLower(hash.GetCurrentHash());
    }

    /// <summary>Hashes bytes in memory (same format as the file hash).</summary>
    public static string ComputeXxh128(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(XxHash128.Hash(data));
}
