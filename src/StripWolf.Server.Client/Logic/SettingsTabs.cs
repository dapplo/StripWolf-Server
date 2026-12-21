namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The tabs of the Settings page: the server's setting groups (<c>ServerSettingDefinitions</c>) gathered into a few tabs, so the page
/// shows one subject at a time, and the search that finds a setting in any tab
/// </summary>
public static class SettingsTabs
{
    public const string Scanning = "scanning";
    public const string Catalogues = "catalogues";
    public const string Reading = "reading";
    public const string Accounts = "accounts";
    public const string Server = "server";
    public const string Database = "database";

    /// <summary>The tabs in the order the page shows them</summary>
    public static IReadOnlyList<string> All { get; } = [Scanning, Catalogues, Reading, Accounts, Server, Database];

    /// <summary>The tab a setting group goes in; a group this client does not know yet goes to <see cref="Server"/></summary>
    public static string Of(string group) => group switch
    {
        "scanning" or "ocr" => Scanning,
        "isbnLookup" => Catalogues,
        "reading" or "conversions" or "uploads" => Reading,
        "accounts" or "apps" => Accounts,
        "backups" => Database,
        _ => Server,
    };

    /// <summary>The tab named in the address, or the first one</summary>
    public static string Parse(string? tab) => All.FirstOrDefault(known => string.Equals(known, tab, StringComparison.OrdinalIgnoreCase)) ?? Scanning;

    /// <summary>
    /// Whether a setting matches what was typed in the search box: every word must be in one of its texts (the label, the hint, the
    /// group's name, the key or the environment variable), case ignored; an empty search matches everything
    /// </summary>
    public static bool Matches(string search, params string[] texts)
    {
        foreach (var word in search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!texts.Any(text => text.Contains(word, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }
        return true;
    }
}
