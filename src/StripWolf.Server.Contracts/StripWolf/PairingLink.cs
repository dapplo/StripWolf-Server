using System.Diagnostics.CodeAnalysis;

namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// The pairing codes as a client takes them (docs/stripwolf-api.md, "Pairing"): from a <see cref="PairingLink"/> or typed by a person.
/// Base URLs are checked with <see cref="PairingAddress.TryNormalize"/>.
/// </summary>
public static class PairingCodeRules
{
    /// <summary>
    /// Characters of the long code in the QR code (256 bits as base64url without padding)
    /// </summary>
    public const int LongCodeLength = 43;

    /// <summary>
    /// Checks a pairing code: the long code of the QR code (43 characters of base64url, taken as it is) or a short code
    /// (8 characters of <see cref="PairingAddress.ShortCodeAlphabet"/>; case, spaces and dashes don't matter, it is given as upper case
    /// without separators).
    /// </summary>
    public static bool TryNormalizeCode(string? input, [NotNullWhen(true)] out string? code)
    {
        code = null;
        var text = input?.Trim() ?? string.Empty;
        if (text.Length == LongCodeLength && text.All(IsBase64UrlCharacter))
        {
            code = text;
            return true;
        }

        // A short code as typed: "gvk8 y68r", "GVK8-Y68R". Anything longer than a generously separated short code is no code.
        if (text.Length is 0 or > 2 * PairingAddress.ShortCodeLength)
        {
            return false;
        }

        var shortCode = new System.Text.StringBuilder(PairingAddress.ShortCodeLength);
        foreach (var character in text)
        {
            if (character is ' ' or '-')
            {
                continue;
            }

            var upper = char.ToUpperInvariant(character);
            if (!PairingAddress.ShortCodeAlphabet.Contains(upper, StringComparison.Ordinal) || shortCode.Length == PairingAddress.ShortCodeLength)
            {
                return false;
            }
            shortCode.Append(upper);
        }

        if (shortCode.Length != PairingAddress.ShortCodeLength)
        {
            return false;
        }

        code = shortCode.ToString();
        return true;
    }

    /// <summary>
    /// True for an http (not https) address: the pairing code and the API key would travel unencrypted.
    /// </summary>
    public static bool IsPlainHttp(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp;

    /// <summary>
    /// The host (and port, when it is not the default one) of a base URL, for showing it prominently.
    /// </summary>
    public static string GetDisplayHost(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            return baseUrl;
        }

        // IdnHost: a homograph (e.g. a Cyrillic "а" in a Latin name) shows up as xn--..., not as the name it imitates
        var host = uri.HostNameType == UriHostNameType.Dns ? uri.IdnHost : uri.Host;
        return uri.IsDefaultPort ? host : $"{host}:{uri.Port}";
    }

    /// <summary>
    /// Whether two base URLs name the same server (normalized, scheme and host are case insensitive).
    /// </summary>
    public static bool IsSameBaseUrl(string? first, string? second)
    {
        if (!PairingAddress.TryNormalize(first, out var normalizedFirst, out _) || !PairingAddress.TryNormalize(second, out var normalizedSecond, out _))
        {
            return false;
        }

        return string.Equals(normalizedFirst, normalizedSecond, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBase64UrlCharacter(char character)
    {
        return character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';
    }
}

/// <summary>
/// A pairing link from a StripWolf Server QR code: <c>stripwolf://pair?url=&lt;percent-encoded base url&gt;&amp;code=&lt;code&gt;</c>.
/// The link is untrusted input (anyone can make a QR code or a web page with such a link): it is parsed strictly, and the
/// app never connects without the user confirming the server address first.
/// </summary>
/// <param name="BaseUrl">The normalized server address</param>
/// <param name="Code">The normalized pairing code</param>
public sealed record PairingLink(string BaseUrl, string Code)
{
    /// <summary>
    /// The URI scheme of StripWolf links
    /// </summary>
    public const string Scheme = "stripwolf";

    /// <summary>
    /// Longest accepted link: the longest base URL, percent-encoded (3 characters each), plus the code and the rest
    /// </summary>
    public const int MaxLength = 2048;

    /// <summary>
    /// True when the text looks like a StripWolf link (<c>stripwolf:...</c>), valid or not. Used to keep such links away from
    /// the file handling.
    /// </summary>
    public static bool IsStripWolfUri(string? text)
    {
        return text is not null && text.TrimStart().StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parses a pairing link. Only <c>stripwolf://pair</c> with exactly the parameters <c>url</c> and <c>code</c> (each once,
    /// both valid) is accepted: no user info, port, path, fragment, other parameters, control characters or white space.
    /// </summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out PairingLink? link)
    {
        link = null;
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character) || character > '~')
            {
                return false;
            }
        }

        // Parsed by hand: System.Uri accepts (and silently repairs) more than a pairing link may contain
        const string prefix = Scheme + "://pair";
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = text[prefix.Length..];
        if (rest.StartsWith('/'))
        {
            // stripwolf://pair/?url=... (some scanners add the slash)
            rest = rest[1..];
        }

        if (!rest.StartsWith('?') || rest.Contains('#', StringComparison.Ordinal))
        {
            return false;
        }

        string? url = null;
        string? code = null;
        foreach (var parameter in rest[1..].Split('&'))
        {
            var separator = parameter.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                return false;
            }

            var name = parameter[..separator];
            string value;
            try
            {
                value = Uri.UnescapeDataString(parameter[(separator + 1)..]);
            }
            catch (Exception)
            {
                return false;
            }

            // Decoded white space or control characters (%0A, %20...): the server never writes them
            if (value.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
            {
                return false;
            }

            switch (name)
            {
                case "url" when url is null:
                    url = value;
                    break;
                case "code" when code is null:
                    code = value;
                    break;
                default:
                    // An unknown or repeated parameter
                    return false;
            }
        }

        if (!PairingAddress.TryNormalize(url, out var baseUrl, out _) || !PairingCodeRules.TryNormalizeCode(code, out var normalizedCode))
        {
            return false;
        }

        link = new PairingLink(baseUrl, normalizedCode);
        return true;
    }

    /// <summary>
    /// Never shows the code (it is a secret until it is redeemed)
    /// </summary>
    public override string ToString() => $"PairingLink {{ BaseUrl = {BaseUrl} }}";
}
