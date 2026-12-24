namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// <c>GET /api/stripwolf/v1/settings</c> (admins): the server-wide settings admins may change in the browser, on top of the
/// container's configuration (docs/stripwolf-api.md, "Server settings")
/// </summary>
/// <param name="Settings">Every setting, in the order the browser shows them</param>
/// <param name="RestartNeeded">At least one saved value takes effect only after the server is restarted</param>
/// <param name="ServerTime">The server's time of day now, <c>HH:mm</c> in its time zone: the clock a <c>timeRange</c> setting follows</param>
/// <param name="ServerTimeZone">That time zone as an offset from UTC, <c>+01:00</c></param>
public sealed record ServerSettingsDto(IReadOnlyList<ServerSettingDto> Settings, bool RestartNeeded, string? ServerTime = null, string? ServerTimeZone = null);

/// <summary>One server setting</summary>
/// <param name="Key">The configuration key below <c>StripWolf:</c>, e.g. <c>ScanWorkers</c> or <c>IsbnLookup:GoogleBooksApiKey</c> (environment variable <c>StripWolf__ScanWorkers</c>)</param>
/// <param name="Group">The section: <c>scanning</c>, <c>conversions</c>, <c>reading</c>, <c>uploads</c>, <c>accounts</c>, <c>apps</c>, <c>memory</c>, <c>isbnLookup</c>, <c>ocr</c></param>
/// <param name="Kind">How the value is written: <c>integer</c>, <c>bytes</c>, <c>boolean</c>, <c>text</c>, <c>url</c>, <c>secret</c>, <c>timeRange</c> (a stretch of every day, <c>HH:mm-HH:mm</c> in the server's time zone, empty: none), <c>sourceList</c> (comma separated catalogues), <c>sourceMap</c> (lines <c>978-3: DNB, OPENLIBRARY</c>), <c>choice</c> (one of <paramref name="Choices"/>)</param>
/// <param name="Apply">When a change takes effect: <c>live</c> (at once) or <c>restart</c> (at the next start)</param>
/// <param name="Min">The smallest number allowed (numbers), besides <paramref name="Off"/></param>
/// <param name="Max">The largest number allowed (numbers), the longest text (texts)</param>
/// <param name="Value">The value now: the override when there is one, else the container's; always empty for a secret</param>
/// <param name="Source">Where it comes from: <c>default</c> (built in), <c>container</c> (the container's configuration) or <c>override</c> (saved in the browser)</param>
/// <param name="ContainerValue">The value without an override (the container's or the built-in default); empty for a secret</param>
/// <param name="ContainerSet">The container sets a value of its own (for a secret: any value)</param>
/// <param name="RunningValue">The value the running server uses; differs from <paramref name="Value"/> while a restart is needed; empty for a secret</param>
/// <param name="ValueSet">The value is not empty (the only thing a secret tells)</param>
/// <param name="RestartNeeded">The saved value takes effect only after a restart</param>
/// <param name="Choices">The allowed values of a <c>choice</c>, in the order to offer them; null for every other kind</param>
/// <param name="Off">The value that switches the setting off or leaves it to the server (<c>0</c>, <c>100</c> for the processor limit, empty for a time slot), allowed besides <paramref name="Min"/> to <paramref name="Max"/>; null when it cannot be switched off</param>
/// <param name="Suggested">The value to propose when it is switched on; null when it cannot be switched off</param>
/// <param name="Needs">The key of the setting that must be switched on for this one to count; null: it always counts</param>
/// <param name="NotAbove">The key of the setting whose number this one's must not exceed while both are switched on; null: none</param>
public sealed record ServerSettingDto(
    string Key,
    string Group,
    string Kind,
    string Apply,
    long Min,
    long Max,
    string Value,
    string Source,
    string ContainerValue,
    bool ContainerSet,
    string RunningValue,
    bool ValueSet,
    bool RestartNeeded,
    IReadOnlyList<string>? Choices = null,
    string? Off = null,
    string? Suggested = null,
    string? Needs = null,
    string? NotAbove = null);

/// <summary>
/// <c>PUT /api/stripwolf/v1/settings</c> (admins): saves values and resets others to the container's, all or nothing (400 with the
/// reason when a key is unknown or a value invalid)
/// </summary>
/// <param name="Values">Key → new value, as text (numbers invariant, sizes in bytes, booleans <c>true</c>/<c>false</c>); an empty text clears a text, url or secret</param>
/// <param name="Reset">Keys whose saved value is removed, so the container's value applies again</param>
public sealed record ServerSettingsUpdateDto(Dictionary<string, string?>? Values, List<string>? Reset);
