using System.Text.Json;
using System.Text.Json.Serialization;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Preferences in localStorage (nothing sensitive): the reader's global default and one entry per series, and per signed-in user
/// whether series folders and book files are shown and whether the book page shows its cover as a 3D book
/// </summary>
public sealed class Prefs(Interop interop)
{
    private const string DefaultsKey = "sw.reader.defaults";
    private const string SeriesPrefix = "sw.reader.series.";
    private const string FileLocationsPrefix = "sw.fileLocations.";
    private const string BookCover3DPrefix = "sw.bookCover3d.";

    /// <summary>
    /// Whether this user sees where series and books are stored (the series folder and the book file on the server). Saved per
    /// user in this browser; until the user chooses, on for admins and off for everyone else.
    /// </summary>
    public async Task<bool> ShowFileLocationsAsync(UserDto? user)
    {
        if (user is null)
        {
            return false;
        }
        return await interop.GetItemAsync(FileLocationsPrefix + user.Id) switch
        {
            "1" => true,
            "0" => false,
            _ => Capabilities.IsAdmin(user.Roles),
        };
    }

    /// <summary>Saves the user's choice for <see cref="ShowFileLocationsAsync"/> in this browser</summary>
    public Task SetShowFileLocationsAsync(UserDto user, bool show) => interop.SetItemAsync(FileLocationsPrefix + user.Id, show ? "1" : "0");

    /// <summary>
    /// Whether the book page shows the cover as a 3D book (standing upright, turned a little, with page edges, turning towards the
    /// reader under the mouse). Saved per user in this browser; on until the user turns it off.
    /// </summary>
    public async Task<bool> ShowBookCover3DAsync(UserDto? user) =>
        user is null || await interop.GetItemAsync(BookCover3DPrefix + user.Id) != "0";

    /// <summary>Saves the user's choice for <see cref="ShowBookCover3DAsync"/> in this browser</summary>
    public Task SetShowBookCover3DAsync(UserDto user, bool show) => interop.SetItemAsync(BookCover3DPrefix + user.Id, show ? "1" : "0");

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
[JsonSerializable(typeof(List<StripWolf.Server.Contracts.StripWolf.PanelDto>))]
internal sealed partial class ClientJsonContext : JsonSerializerContext;
