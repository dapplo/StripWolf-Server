namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The page to go back to after signing in (<c>login?returnUrl=</c>, untrusted: anyone can send a sign-in link). Only a path of
/// this app is accepted: no scheme, no host, no leading slash, backslash or dot, and no whitespace, control or non-ASCII character (the browser and <see cref="Uri"/> drop leading tabs and
/// spaces, so <c>%09//evil.example</c> would otherwise become <c>//evil.example</c>, another site).
/// </summary>
public static class ReturnPath
{
    private const int MaxLength = 2048;

    /// <summary>The return path, or "" (the home page) when it is missing or not a plain relative path of this app</summary>
    public static string Safe(string? returnUrl)
    {
        if (string.IsNullOrEmpty(returnUrl) || returnUrl.Length > MaxLength || returnUrl[0] is '/' or '\\' or '.'
            || returnUrl.StartsWith("login", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }
        foreach (var c in returnUrl)
        {
            // whitespace, control and non-ASCII characters, backslashes and characters no URL holds unencoded
            if (c <= ' ' || c >= '\u007f' || c is '\\' or '"' or '<' or '>' or '`' or '{' or '}' or '|' or '^')
            {
                return "";
            }
        }
        // a ':' before the first '/', '?' or '#' would be a scheme (javascript:, data:, https:)
        var end = returnUrl.AsSpan().IndexOfAny('/', '?', '#');
        if (returnUrl.AsSpan(0, end < 0 ? returnUrl.Length : end).Contains(':'))
        {
            return "";
        }
        // a relative path never names another host; the check above already makes this hold, this keeps it true if it changes
        return Uri.TryCreate(new Uri("http://app.invalid/"), returnUrl, out var resolved) && resolved.Host == "app.invalid" ? returnUrl : "";
    }
}
