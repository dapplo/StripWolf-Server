using System.Net;
using System.Net.Sockets;

namespace StripWolf.Server.Domain;

/// <summary>Body of <c>POST /api/stripwolf/v1/pairing</c> (all fields optional)</summary>
/// <param name="DeviceName">A name for the device to connect (used when the app sends none)</param>
/// <param name="BaseUrl">The address the app should use, when not the server's default (validated, see <see cref="PairingAddress"/>)</param>
/// <param name="Purpose"><see cref="PairingPurposes.App"/> (default: the code gives the StripWolf app an API key) or
/// <see cref="PairingPurposes.Browser"/> (the code signs a browser in, <c>POST pairing/sign-in</c>)</param>
public sealed record PairingRequest(string? DeviceName = null, string? BaseUrl = null, string? Purpose = null);

/// <summary>What a pairing code is for (<see cref="PairingRequest.Purpose"/>); a code of one purpose never works for the other</summary>
public static class PairingPurposes
{
    /// <summary>Connects the StripWolf app: redeemed with <c>POST pairing/redeem</c> for a new API key</summary>
    public const string App = "app";

    /// <summary>Signs in a browser on another device: redeemed with <c>POST pairing/sign-in</c> for a session cookie</summary>
    public const string Browser = "browser";
}

/// <summary>A new pairing (answer of <c>POST /api/stripwolf/v1/pairing</c>; the codes are shown once)</summary>
/// <param name="Id">For <c>GET</c>/<c>DELETE pairing/{id}</c></param>
/// <param name="Code">The one-time code in the QR code (256 random bits, base64url)</param>
/// <param name="ShortCode">The same pairing for typing: 8 characters of <see cref="PairingAddress.ShortCodeAlphabet"/>, shown as XXXX-XXXX</param>
/// <param name="Expires">When both codes stop working</param>
/// <param name="Uri"><c>stripwolf://pair?url=&lt;base url&gt;&amp;code=&lt;code&gt;</c> for the app (the link it handles; its QR code
/// holds <see cref="PairingAddress.WebLink"/>, which leads to it), <c>&lt;base url&gt;/code#&lt;code&gt;</c> for a browser (what
/// its QR code holds; the code in the fragment never reaches a server or a log)</param>
/// <param name="BaseUrl">The server address the app or browser will use</param>
/// <param name="DeviceName">The device name given, or null</param>
/// <param name="Purpose"><see cref="PairingPurposes.App"/> or <see cref="PairingPurposes.Browser"/></param>
public sealed record Pairing(string Id, string Code, string ShortCode, DateTime Expires, string Uri, string BaseUrl, string? DeviceName,
    string Purpose = PairingPurposes.App);

/// <summary><c>GET /api/stripwolf/v1/pairing/{id}</c>: whether the app has connected</summary>
/// <param name="State"><c>pending</c>, <c>connected</c> or <c>expired</c></param>
/// <param name="DeviceName">The connected device's name (as used in the API key's comment)</param>
/// <param name="ApiKeyId">The API key the pairing created (revocable on the account page)</param>
/// <param name="ConnectedDate">When the app redeemed the code</param>
public sealed record PairingStatus(string Id, string State, DateTime Expires, string? DeviceName, string? ApiKeyId, DateTime? ConnectedDate);

/// <summary>Body of <c>POST /api/stripwolf/v1/pairing/redeem</c> (anonymous)</summary>
/// <param name="Code">The code from the QR code, or the short code as typed (case, spaces and dashes do not matter)</param>
/// <param name="DeviceName">The app's device name (for the API key's comment "StripWolf on &lt;device&gt;")</param>
public sealed record PairingRedeem(string? Code, string? DeviceName);

/// <summary>Body of <c>POST /api/stripwolf/v1/pairing/sign-in</c> (anonymous): signs this browser in with a one-time code</summary>
/// <param name="Code">The code from the QR code's link, or the short code as typed (case, spaces and dashes do not matter)</param>
/// <param name="DeviceName">A name for this device (shown to the user who made the code)</param>
/// <param name="RememberMe">true: a persistent cookie (<c>RememberMeDays</c>); false: until the browser closes (at most <c>SessionHours</c>)</param>
public sealed record PairingSignIn(string? Code, string? DeviceName = null, bool RememberMe = false);

/// <summary>The account a redeemed pairing connects to</summary>
public sealed record PairingUser(string Email);

/// <summary>Answer of a redeemed pairing: everything the app needs to connect (the API key is shown only here)</summary>
public sealed record PairingResult(string BaseUrl, string ApiKey, PairingUser User, string ServerName, string ServerVersion);

/// <summary>States of <see cref="PairingStatus.State"/></summary>
public static class PairingStates
{
    public const string Pending = "pending";
    public const string Connected = "connected";
    public const string Expired = "expired";
}

/// <summary>Warnings about a pairing address (<see cref="PairingAddress.Warnings"/>)</summary>
public static class PairingWarnings
{
    /// <summary>localhost or a loopback address: only this machine reaches it</summary>
    public const string Localhost = "LOCALHOST";

    /// <summary>A private, link-local or carrier-grade NAT address (or <c>.local</c>): reachable only from that network or VPN</summary>
    public const string PrivateNetwork = "PRIVATE_NETWORK";

    /// <summary>http: the API key would travel unencrypted</summary>
    public const string PlainHttp = "PLAIN_HTTP";
}

/// <summary>
/// The pairing address and link rules shared by the server and the browser: validation of a base URL, the warnings shown for it,
/// the <c>stripwolf://pair</c> link and the short code format.
/// </summary>
public static class PairingAddress
{
    /// <summary>Longest accepted base URL</summary>
    public const int MaxLength = 512;

    /// <summary>The 32 characters of short codes: digits and capitals without 0, 1, I and O (easily confused)</summary>
    public const string ShortCodeAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    /// <summary>Characters of a short code (8 × 5 bits = 40 bits)</summary>
    public const int ShortCodeLength = 8;

    /// <summary>
    /// Checks a base URL: absolute http or https, a host, no user name or password, no query or fragment, no white space, backslash
    /// or control character, at most
    /// <see cref="MaxLength"/> characters. Gives it without a trailing slash (a path such as <c>/comics</c> is kept).
    /// </summary>
    public static bool TryNormalize(string? input, out string normalized, out string? error)
    {
        normalized = "";
        error = null;
        var text = input?.Trim() ?? "";
        if (text.Length is 0 or > MaxLength)
        {
            error = $"The address must have 1 to {MaxLength} characters";
            return false;
        }
        foreach (var character in text)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character) || character == '\\')
            {
                error = "The address must not contain spaces, backslashes or control characters";
                return false;
            }
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host.Length == 0)
        {
            error = "The address must be an absolute http or https URL";
            return false;
        }
        if (uri.UserInfo.Length > 0 || text.Contains('@', StringComparison.Ordinal))
        {
            error = "The address must not contain a user name or password";
            return false;
        }
        if (text.Contains('?', StringComparison.Ordinal) || text.Contains('#', StringComparison.Ordinal))
        {
            error = "The address must not contain a query or fragment";
            return false;
        }
        normalized = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return true;
    }

    /// <summary>The warnings for a valid base URL (see <see cref="PairingWarnings"/>)</summary>
    public static IReadOnlyList<string> Warnings(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            return [];
        }
        var warnings = new List<string>();
        var host = uri.IdnHost.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host, out var loopback) && IPAddress.IsLoopback(loopback)))
        {
            warnings.Add(PairingWarnings.Localhost);
        }
        else if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var address) && IsPrivate(address)))
        {
            warnings.Add(PairingWarnings.PrivateNetwork);
        }
        if (uri.Scheme == Uri.UriSchemeHttp)
        {
            warnings.Add(PairingWarnings.PlainHttp);
        }
        return warnings;
    }

    /// <summary>The link in the QR code: <c>stripwolf://pair?url=&lt;base url, percent-encoded&gt;&amp;code=&lt;code&gt;</c></summary>
    public static string Link(string baseUrl, string code) => $"stripwolf://pair?url={Uri.EscapeDataString(baseUrl)}&code={Uri.EscapeDataString(code)}";

    /// <summary>The page the QR code leads to (<c>wwwroot/pair.html</c>), relative to the base URL</summary>
    public const string WebPage = "pair.html";

    /// <summary>
    /// What the QR code holds: <c>&lt;base url&gt;/pair.html#&lt;code&gt;</c>. Camera apps (Android's in particular) offer to open web
    /// links but not <c>stripwolf:</c> links; that static page opens <see cref="Link"/> in the app. The code is in the fragment, so
    /// it never reaches the server.
    /// </summary>
    public static string WebLink(string baseUrl, string code) => $"{baseUrl}/{WebPage}#{Uri.EscapeDataString(code)}";

    /// <summary>The browser client's page that signs in with a code</summary>
    public const string SignInPath = "code";

    /// <summary>
    /// The link in a browser sign-in QR code: <c>&lt;base url&gt;/code#&lt;code&gt;</c>. A camera app opens it in the browser; the
    /// code is in the fragment, so it is never sent to the server, kept in its logs or passed on as a referrer.
    /// </summary>
    public static string SignInLink(string baseUrl, string code) => $"{baseUrl}/{SignInPath}#{Uri.EscapeDataString(code)}";

    /// <summary>The browser client's page where a user chooses a password with a setup link (docs/api-auth.md, "Setup links")</summary>
    public const string SetupPath = "welcome";

    /// <summary>
    /// A setup link: <c>&lt;base url&gt;/welcome#&lt;code&gt;</c>. The code is in the fragment, so it is never sent to the server,
    /// kept in its logs or passed on as a referrer.
    /// </summary>
    public static string SetupLink(string baseUrl, string code) => $"{baseUrl}/{SetupPath}#{Uri.EscapeDataString(code)}";

    /// <summary>A short code as shown: XXXX-XXXX</summary>
    public static string Display(string shortCode) => shortCode.Length == ShortCodeLength ? shortCode[..4] + "-" + shortCode[4..] : shortCode;

    private static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127); // carrier-grade NAT, e.g. Tailscale
        }
        var bytes = address.GetAddressBytes();
        return (bytes[0] & 0xFE) == 0xFC || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal;
    }
}
