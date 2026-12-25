using System.Security.Cryptography;
using System.Text;

namespace StripWolf.Server.Application.Security;

/// <summary>
/// The server secret: 64 random bytes in <c>DataPath/secret.key</c> (created with mode 600 on first start). Purpose-specific keys
/// are derived from it with HKDF-SHA256, so the API key hashes and the session token MACs use different keys.
/// Losing the file invalidates every API key and session (users then create new keys).
/// </summary>
public sealed class ServerSecret
{
    private const int SecretLength = 64;

    public ServerSecret(ServerPaths paths, ILogger<ServerSecret> logger)
    {
        var master = LoadOrCreate(paths.SecretFile, logger);
        ApiKeyKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, info: Encoding.ASCII.GetBytes("stripwolf api-key v1"));
        SessionKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, info: Encoding.ASCII.GetBytes("stripwolf session v1"));
        PairingKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, info: Encoding.ASCII.GetBytes("stripwolf pairing v1"));
        RemoteKeyKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, info: Encoding.ASCII.GetBytes("stripwolf remote-key v1"));
        AccountSetupKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, info: Encoding.ASCII.GetBytes("stripwolf account-setup v1"));
        HomeKeySeed = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 48, info: Encoding.ASCII.GetBytes("stripwolf home-key v1"));
        CryptographicOperations.ZeroMemory(master);
    }

    /// <summary>HMAC key for API key hashes (deterministic, so a key can be looked up by its hash)</summary>
    public byte[] ApiKeyKey { get; }

    /// <summary>HMAC key for session tokens</summary>
    public byte[] SessionKey { get; }

    /// <summary>HMAC key for pairing code hashes</summary>
    public byte[] PairingKey { get; }

    /// <summary>HMAC key for the codes of setup links (a new user, or a user an admin lets choose a new password)</summary>
    public byte[] AccountSetupKey { get; }

    /// <summary>AES-256-GCM key that seals the API keys of sync remotes (they are sent to the remote, so they cannot be hashed)</summary>
    public byte[] RemoteKeyKey { get; }

    /// <summary>What the private key of the <see cref="HomeCertificate"/> is made from</summary>
    public byte[] HomeKeySeed { get; }

    private static byte[] LoadOrCreate(string file, ILogger logger)
    {
        if (File.Exists(file))
        {
            var existing = File.ReadAllBytes(file);
            if (existing.Length == SecretLength)
            {
                return existing;
            }
            throw new InvalidOperationException($"The server secret {file} is damaged ({existing.Length} bytes instead of {SecretLength}). Delete it to create a new one (all API keys and sessions become invalid).");
        }

        var secret = RandomNumberGenerator.GetBytes(SecretLength);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using (var stream = new FileStream(file, options))
        {
            stream.Write(secret);
            stream.Flush(true);
        }
        logger.LogInformation("Created a new server secret in {File}", file);
        return secret;
    }
}
