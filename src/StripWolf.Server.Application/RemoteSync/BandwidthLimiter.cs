using System.Security.Cryptography;
using System.Text;

namespace StripWolf.Server.Application.RemoteSync;

/// <summary>
/// A speed limit shared by every transfer that goes through it (a token bucket of one second): <see cref="WaitAsync"/> before
/// sending or after receiving a chunk delays the caller so the total stays at <see cref="BytesPerSecond"/>. 0 is no limit. The limit
/// can change at any time; waiting transfers pick it up with their next chunk.
/// </summary>
public sealed class BandwidthLimiter(TimeProvider clock)
{
    private readonly Lock _lock = new();
    private long _bytesPerSecond;
    private double _tokens;
    private long _last = clock.GetTimestamp();

    /// <summary>Chunk size transfers should use: small enough that a slow limit stays smooth</summary>
    public int ChunkBytes => _bytesPerSecond is > 0 and < 256 * 1024 ? 16 * 1024 : 64 * 1024;

    public long BytesPerSecond
    {
        get => Interlocked.Read(ref _bytesPerSecond);
        set
        {
            lock (_lock)
            {
                _bytesPerSecond = Math.Max(0, value);
                _tokens = Math.Min(_tokens, _bytesPerSecond);
            }
        }
    }

    /// <summary>Waits until <paramref name="bytes"/> may pass</summary>
    public async ValueTask WaitAsync(int bytes, CancellationToken cancellationToken)
    {
        TimeSpan delay;
        lock (_lock)
        {
            if (_bytesPerSecond <= 0)
            {
                return;
            }
            var now = clock.GetTimestamp();
            _tokens = Math.Min(_bytesPerSecond, _tokens + (clock.GetElapsedTime(_last, now).TotalSeconds * _bytesPerSecond));
            _last = now;
            _tokens -= bytes;
            if (_tokens >= 0)
            {
                return;
            }
            // in debt: wait until the bucket is back at zero
            delay = TimeSpan.FromSeconds(-_tokens / _bytesPerSecond);
        }
        await Task.Delay(delay, clock, cancellationToken);
    }
}

/// <summary>The speed limits of syncs: downloads from remotes, and book files this server sends to other servers</summary>
public sealed class SyncBandwidth(TimeProvider clock)
{
    /// <summary>Downloads of this server's syncs (all remotes together)</summary>
    public BandwidthLimiter Download { get; } = new(clock);

    /// <summary>Book files sent through the sync source API (all callers together)</summary>
    public BandwidthLimiter Upload { get; } = new(clock);

    public void Apply(SyncSettings settings)
    {
        Download.BytesPerSecond = settings.DownloadBytesPerSecond;
        Upload.BytesPerSecond = settings.UploadBytesPerSecond;
    }

    /// <summary>Copies <paramref name="source"/> to <paramref name="target"/> at most at <paramref name="limiter"/>'s speed; <paramref name="progress"/> gets each chunk's size</summary>
    public static async Task<long> CopyAsync(Stream source, Stream target, BandwidthLimiter limiter, Action<int>? progress, CancellationToken cancellationToken)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(64 * 1024);
        long total = 0;
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(0, limiter.ChunkBytes), cancellationToken);
                if (read == 0)
                {
                    return total;
                }
                await limiter.WaitAsync(read, cancellationToken);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                total += read;
                progress?.Invoke(read);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

/// <summary>
/// Seals the API keys of sync remotes for the database: AES-256-GCM with a key derived from the server secret
/// (<see cref="ServerSecret.RemoteKeyKey"/>), a random nonce per key, the remote's id as associated data (a sealed key copied to another
/// remote's row does not open). Losing <c>secret.key</c> loses the remote keys too; they are then entered again.
/// </summary>
public sealed class RemoteKeySealer(ServerSecret secret)
{
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    public byte[] Seal(string remoteId, string apiKey)
    {
        var plain = Encoding.UTF8.GetBytes(apiKey);
        var sealedKey = new byte[NonceBytes + plain.Length + TagBytes];
        var nonce = sealedKey.AsSpan(0, NonceBytes);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(secret.RemoteKeyKey, TagBytes);
        aes.Encrypt(nonce, plain, sealedKey.AsSpan(NonceBytes, plain.Length), sealedKey.AsSpan(NonceBytes + plain.Length), Encoding.UTF8.GetBytes(remoteId));
        CryptographicOperations.ZeroMemory(plain);
        return sealedKey;
    }

    /// <summary>The key, null when it cannot be opened (another server secret, or tampered)</summary>
    public string? Open(string remoteId, byte[] sealedKey)
    {
        if (sealedKey.Length < NonceBytes + TagBytes)
        {
            return null;
        }
        var length = sealedKey.Length - NonceBytes - TagBytes;
        var plain = new byte[length];
        try
        {
            using var aes = new AesGcm(secret.RemoteKeyKey, TagBytes);
            aes.Decrypt(sealedKey.AsSpan(0, NonceBytes), sealedKey.AsSpan(NonceBytes, length), sealedKey.AsSpan(NonceBytes + length), plain, Encoding.UTF8.GetBytes(remoteId));
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException)
        {
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>The last four characters of a key, to recognize it</summary>
    public static string Hint(string apiKey) => apiKey.Length <= 4 ? "" : apiKey[^4..];
}
