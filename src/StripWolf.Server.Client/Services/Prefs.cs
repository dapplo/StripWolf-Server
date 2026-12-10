using System.Text.Json;
using System.Text.Json.Serialization;
using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Client.Services;

/// <summary>Reader preferences in localStorage (nothing sensitive): the global default and one entry per series</summary>
public sealed class Prefs(Interop interop)
{
    private const string DefaultsKey = "sw.reader.defaults";
    private const string SeriesPrefix = "sw.reader.series.";

    /// <summary>The settings for a series: its own, else the defaults with the series' reading direction</summary>
    public async Task<ReaderSettings> ReaderSettingsAsync(string seriesId, string seriesReadingDirection)
    {
        var own = Parse(await interop.GetItemAsync(SeriesPrefix + seriesId));
        if (own is not null)
        {
            return own.Normalized();
        }
        var defaults = Parse(await interop.GetItemAsync(DefaultsKey)) ?? new ReaderSettings();
        return ReaderSettings.ForSeries(defaults, seriesReadingDirection).Normalized();
    }

    /// <summary>Saves for the series and makes mode, fit, background and cover option the new defaults</summary>
    public async Task SaveReaderSettingsAsync(string seriesId, ReaderSettings settings)
    {
        await interop.SetItemAsync(SeriesPrefix + seriesId, JsonSerializer.Serialize(settings, ClientJsonContext.Default.ReaderSettings));
        await interop.SetItemAsync(DefaultsKey, JsonSerializer.Serialize(settings with { Direction = ReaderDirection.LeftToRight }, ClientJsonContext.Default.ReaderSettings));
    }

    private static ReaderSettings? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize(json, ClientJsonContext.Default.ReaderSettings);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Source-generated JSON for the client's own local data</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ReaderSettings))]
internal sealed partial class ClientJsonContext : JsonSerializerContext;
