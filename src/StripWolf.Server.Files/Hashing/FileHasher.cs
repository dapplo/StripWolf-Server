using System.Buffers;
using StripWolf.Archives;

namespace StripWolf.Server.Files.Hashing;

/// <summary>File hashes (<see cref="FileHashes"/>, shared with the app in Dapplo.StripWolf.Archives) and the read-through that warms the cache.</summary>
public static class FileHasher
{
    /// <inheritdoc cref="FileHashes.ReadSize"/>
    public const int ReadSize = FileHashes.ReadSize;

    /// <inheritdoc cref="FileHashes.ComputeXxh128Async(string, CancellationToken)"/>
    public static Task<string> ComputeXxh128Async(string path, CancellationToken cancellationToken = default) =>
        FileHashes.ComputeXxh128Async(path, cancellationToken);

    /// <inheritdoc cref="FileHashes.ComputeXxh128(string, CancellationToken, int)"/>
    public static string ComputeXxh128(string path, CancellationToken cancellationToken = default, int readSize = 0) =>
        FileHashes.ComputeXxh128(path, cancellationToken, readSize);

    /// <inheritdoc cref="FileHashes.ComputeXxh128Async(Stream, CancellationToken)"/>
    public static Task<string> ComputeXxh128Async(Stream stream, CancellationToken cancellationToken = default) =>
        FileHashes.ComputeXxh128Async(stream, cancellationToken);

    /// <inheritdoc cref="FileHashes.ComputeXxh128(ReadOnlySpan{byte})"/>
    public static string ComputeXxh128(ReadOnlySpan<byte> data) => FileHashes.ComputeXxh128(data);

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

}
