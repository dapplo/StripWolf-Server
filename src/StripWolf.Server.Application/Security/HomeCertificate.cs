using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace StripWolf.Server.Application.Security;

/// <summary>
/// Proves to the StripWolf app that a home address (<c>192.168.1.20:8342</c>) is this server, before the app sends its API key there
/// (docs/api-auth.md, "Home address"). No authority certifies such an address, so the certificate is self-signed and the app
/// compares its key with <see cref="KeyHash"/>, which it got from the server's public address. The key is derived from the server
/// secret: it stays the same across restarts and restored backups, and there is no other file to keep.
/// </summary>
public sealed class HomeCertificate : IDisposable
{
    private static readonly BigInteger Order = BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <param name="secret">The server secret the key is derived from</param>
    /// <param name="offered">false: the server does not answer TLS on its plain HTTP addresses</param>
    /// <param name="logger">Told when this computer cannot make the certificate</param>
    public HomeCertificate(ServerSecret secret, bool offered, ILogger<HomeCertificate> logger)
    {
        if (!offered)
        {
            return;
        }
        try
        {
            using var key = CreateKey(secret.HomeKeySeed);
            Certificate = CreateCertificate(key);
            KeyHash = Convert.ToHexStringLower(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));
        }
        catch (CryptographicException exception)
        {
            // e.g. a Windows service account without a key store; everything but the app's home address works without it
            logger.LogWarning(exception, "The StripWolf app cannot use a home address of this server: its certificate could not be made");
        }
    }

    /// <summary>The certificate with its private key, null when the server answers plain HTTP only</summary>
    public X509Certificate2? Certificate { get; }

    /// <summary>SHA-256 of the public key (SubjectPublicKeyInfo) as 64 lowercase hex characters, null without a certificate; not a secret</summary>
    public string? KeyHash { get; }

    public void Dispose() => Certificate?.Dispose();

    private static X509Certificate2 CreateCertificate(ECDsa key)
    {
        // The app compares the key only; the dates just have to be valid
        var request = new CertificateRequest("CN=StripWolf Server", key, HashAlgorithmName.SHA256);
        var certificate = request.CreateSelfSigned(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2099, 12, 31, 0, 0, 0, TimeSpan.Zero));
        if (!OperatingSystem.IsWindows())
        {
            return certificate;
        }
        // Windows' TLS cannot use a key that exists in memory only
        using (certificate)
        {
            return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
        }
    }

    /// <summary>
    /// The P-256 key of a seed: a private key is a number from 1 to the order of the curve - 1. The seed is 128 bits longer than
    /// that, so taking the remainder favours no number (FIPS 186-5, A.2.1).
    /// </summary>
    private static ECDsa CreateKey(byte[] seed)
    {
        var number = (new BigInteger(seed, isUnsigned: true, isBigEndian: true) % (Order - 1)) + 1;
        var bytes = number.ToByteArray(isUnsigned: true, isBigEndian: true);
        var d = new byte[32];
        bytes.CopyTo(d, d.Length - bytes.Length);
        // Without Q the public key is computed from D
        return ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = d });
    }
}
