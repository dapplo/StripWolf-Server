using StripWolf.Formats.Catalogues;
using StripWolf.Server.Client.Services;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The server settings being edited in a form (the Settings page, the setup wizard): their boxes, how they depend on each other, what
/// is wrong with them and what is to be saved
/// </summary>
public sealed class SettingEdits
{
    private readonly Dictionary<string, SettingEdit> _edits = new(StringComparer.Ordinal);
    private IReadOnlyList<ServerSettingDto> _settings = [];

    public SettingEdit this[string key] => _edits[key];

    /// <summary>Takes the server's settings; the unsaved edits of other settings than <paramref name="saved"/> stay when asked to</summary>
    public void Load(ServerSettingsDto settings, IReadOnlyCollection<string>? saved = null)
    {
        var unsaved = saved is null ? [] : _edits.Values.Where(edit => edit.Changed && !saved.Contains(edit.Setting.Key)).ToList();
        _settings = settings.Settings;
        _edits.Clear();
        foreach (var setting in _settings)
        {
            _edits[setting.Key] = unsaved.FirstOrDefault(edit => edit.Setting.Key == setting.Key) ?? new SettingEdit(setting);
        }
    }

    /// <summary>A setting whose box differs from the saved value (an empty secret box keeps the saved key)</summary>
    public bool Changed(ServerSettingDto setting) => _edits.TryGetValue(setting.Key, out var edit) && edit.Changed;

    /// <summary>The label of the setting that must be switched on before this one counts, or null when it counts</summary>
    public string? NeedsFirst(ServerSettingDto setting) =>
        setting.Needs is { } key && _edits.TryGetValue(key, out var needed) && !needed.On ? Text.SettingLabel(key) : null;

    /// <summary>What is wrong with a changed value, what is allowed and why; empty when nothing is (a saved value is not reported: the server runs with it)</summary>
    public string Problem(SettingEdit edit)
    {
        var setting = edit.Setting;
        var other = setting.NotAbove is { } key ? _edits.GetValueOrDefault(key) : null;
        if (NeedsFirst(setting) is not null || (!edit.Changed && other?.Changed != true))
        {
            return "";
        }
        if (edit.Number is { } number)
        {
            var unit = SettingEdit.UnitOf(setting);
            if (edit.Changed && number.Problem != NumberProblem.None)
            {
                return Text.NumberProblem(number, unit, Text.SettingWhy(setting.Key));
            }
            return other?.Number is { On: true, Problem: NumberProblem.None, Value: { } most } upper && number is { On: true, Value: { } value } && value > most
                ? Text.SettingNotAbove(setting.Key, Text.SettingLabel(other.Setting.Key), Text.WithUnit(upper.Shown(most), unit))
                : "";
        }
        return edit.BadTimeRange ? Text.SettingsBadTimeRange
            : edit.BadUrl ? Text.SettingsBadUrl
            : edit.UnknownSource() is not { } unknown ? ""
            : setting.Kind == "sourceMap" ? Text.SettingsUnknownSourceLine(unknown, LookupSources.All) : Text.SettingsUnknownSource(unknown, LookupSources.All);
    }

    /// <summary>The settings that cannot be saved as they are, in the order of the server</summary>
    public List<ServerSettingDto> ToCorrect() => _settings.Where(setting => Problem(_edits[setting.Key]).Length > 0).ToList();

    /// <summary>
    /// The changed values as the server takes them. A number that is no number is left only where it does not count (its setting is
    /// switched off): the saved one stays.
    /// </summary>
    public Dictionary<string, string?> ToSave()
    {
        var changed = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var setting in _settings.Where(Changed))
        {
            if (_edits[setting.Key].Wire is { } value)
            {
                changed[setting.Key] = value;
            }
        }
        return changed;
    }
}
