using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace StripWolf.Server.Application.Security;

/// <summary>
/// PBKDF2-HMAC-SHA256 password hashes in the format <c>pbkdf2-sha256$iterations$salt$hash</c> (salt and hash in base64,
/// 16-byte salt, 32-byte hash). Verification compares in constant time and reads the iteration count from the stored hash.
/// </summary>
public sealed class PasswordHasher(StripWolfOptions options)
{
    private const string Prefix = "pbkdf2-sha256";
    private const int SaltLength = 16;
    private const int HashLength = 32;
    private const int MinIterations = 1_000;
    private const int MaxIterations = 10_000_000;

    private readonly int _iterations = Math.Clamp(options.PasswordIterations, MinIterations, MaxIterations);
    private readonly Lazy<string> _dummy = new(() => new PasswordHasher(options).Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))));

    /// <summary>Hashes a new password</summary>
    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, _iterations, HashAlgorithmName.SHA256, HashLength);
        return string.Join('$', Prefix, _iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    /// <summary>
    /// Checks a password against a stored hash (false for malformed hashes). An empty one (a user who has not chosen a password yet,
    /// <see cref="UserAdministration.NoPassword"/>) costs the same work as a wrong password, so timing does not tell such accounts.
    /// </summary>
    public bool Verify(string password, string stored)
    {
        if (stored.Length == 0)
        {
            VerifyDummy(password);
            return false;
        }
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != Prefix
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations)
            || iterations is < MinIterations or > MaxIterations)
        {
            return false;
        }
        byte[] salt, expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }
        if (expected.Length == 0)
        {
            return false;
        }
        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>Runs a verification against a dummy hash, so an unknown email takes as long as a wrong password</summary>
    public void VerifyDummy(string password) => Verify(password, _dummy.Value);
}
