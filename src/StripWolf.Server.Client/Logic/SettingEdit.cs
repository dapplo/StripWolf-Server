using System.Globalization;
using StripWolf.Formats.Catalogues;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

/// <summary>What a number of a setting counts; the page writes it behind the number</summary>
public enum SettingUnit
{
    None,
    Seconds,
    Minutes,
    Hours,
    Days,
    Weeks,
    Months,
    Celsius,
    Percent,
    Gigabytes,
    Kilobytes,
    Pixels,
    KilobytesPerSecond,
}

/// <summary>
/// One server setting on the Settings page while it is edited: its box, whether it is switched on, and what is wrong with it before
/// anything is sent. The rules (range, "off" value, what it needs) come with the setting from the server.
/// </summary>
public sealed class SettingEdit
{
    private bool _on;

    /// <param name="setting">The setting as the server gave it</param>
    public SettingEdit(ServerSettingDto setting)
    {
        Setting = setting;
        if (setting.Kind is "integer" or "bytes")
        {
            Number = new NumberEdit(setting.Min, setting.Max, setting.Off is null ? null : Parse(setting.Off), Parse(setting.Suggested), FactorOf(setting));
            Number.Load(Parse(setting.Value));
        }
        else
        {
            _on = setting.Off is null || setting.Value != setting.Off;
            Text = setting.Kind == "secret" ? "" : _on ? setting.Value : setting.Suggested ?? "";
        }
    }

    public ServerSettingDto Setting { get; }

    /// <summary>The number being edited; null for every other kind</summary>
    public NumberEdit? Number { get; }

    /// <summary>The text in the box, for every kind but numbers</summary>
    public string Text { get; set; } = "";

    /// <summary>Not switched off: the checkbox of a setting with an "off" value, or the yes of a yes/no setting</summary>
    public bool On
    {
        get => Number?.On ?? (Setting.Kind == "boolean" ? Text == "true" : _on);
        set
        {
            if (Number is not null)
            {
                Number.On = value;
            }
            else if (Setting.Kind == "boolean")
            {
                Text = value ? "true" : "false";
            }
            else
            {
                _on = value;
            }
        }
    }

    /// <summary>The value as the server takes it; null when a number box holds no number</summary>
    public string? Wire => Number is not null
        ? Number.Value?.ToString(CultureInfo.InvariantCulture)
        : Setting.Off is { } off && !On ? off : Text;

    /// <summary>It differs from the saved value (an empty secret box keeps the saved key)</summary>
    public bool Changed => Number?.Changed ?? (Setting.Kind == "secret" ? Text.Length > 0 : Wire != Setting.Value);

    /// <summary>What a number of <paramref name="setting"/> counts, from the words its key ends with</summary>
    public static SettingUnit UnitOf(ServerSettingDto setting) => setting.Kind == "bytes" ? SettingUnit.Gigabytes : setting.Key switch
    {
        var key when key.EndsWith("Milliseconds", StringComparison.Ordinal) || key.EndsWith("Seconds", StringComparison.Ordinal) => SettingUnit.Seconds,
        var key when key.EndsWith("Minutes", StringComparison.Ordinal) => SettingUnit.Minutes,
        var key when key.EndsWith("Hours", StringComparison.Ordinal) => SettingUnit.Hours,
        var key when key.EndsWith("Days", StringComparison.Ordinal) => SettingUnit.Days,
        var key when key.EndsWith("Weeks", StringComparison.Ordinal) => SettingUnit.Weeks,
        var key when key.EndsWith("Months", StringComparison.Ordinal) => SettingUnit.Months,
        var key when key.EndsWith("Celsius", StringComparison.Ordinal) => SettingUnit.Celsius,
        var key when key.EndsWith("Percent", StringComparison.Ordinal) => SettingUnit.Percent,
        var key when key.EndsWith("Kilobytes", StringComparison.Ordinal) => SettingUnit.Kilobytes,
        "PdfRenderLongEdge" or "Ocr:DetectionSide" => SettingUnit.Pixels,
        _ => SettingUnit.None,
    };

    /// <summary>How many of the server's units one shown unit is: GB for bytes, seconds for milliseconds</summary>
    private static decimal FactorOf(ServerSettingDto setting) =>
        setting.Kind == "bytes" ? 1024m * 1024 * 1024 : setting.Key.EndsWith("Milliseconds", StringComparison.Ordinal) ? 1000 : 1;

    /// <summary>
    /// The part of a catalogue list (<c>sourceList</c>, or the lists of a <c>sourceMap</c>) that names no catalogue, or the line that is
    /// no "ISBN prefix: catalogues"; null when all is well
    /// </summary>
    public string? UnknownSource()
    {
        if (Setting.Kind == "sourceList")
        {
            return Unknown(Text);
        }
        if (Setting.Kind != "sourceMap")
        {
            return null;
        }
        foreach (var line in Text.Split(['\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = line.IndexOfAny([':', '=']);
            if (colon < 0 || IsbnSourceGroups.NormalizePrefix(line[..colon].Trim()) is null)
            {
                return line;
            }
            if (Unknown(line[(colon + 1)..]) is { } unknown)
            {
                return unknown;
            }
        }
        return null;

        static string? Unknown(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(name => !name.Equals("NONE", StringComparison.OrdinalIgnoreCase) && !LookupSources.All.Contains(name.ToUpperInvariant()));
    }

    /// <summary>A time slot needs two different times</summary>
    public bool BadTimeRange => Setting.Kind == "timeRange" && On && !(Text.Split('-') is [{ Length: > 0 } from, { Length: > 0 } to] && from != to);

    /// <summary>An address that is no plain http(s) address</summary>
    public bool BadUrl => Setting.Kind == "url" && Text.Trim().Length > 0 && !PairingAddress.TryNormalize(Text, out _, out _);

    private static long Parse(string? value) => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 0;
}
