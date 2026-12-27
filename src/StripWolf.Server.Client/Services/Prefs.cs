using System.Text.Json;
using System.Text.Json.Serialization;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Preferences in localStorage (nothing sensitive): the reader's global default and one entry per series, and per signed-in user
/// whether series folders and book files are shown, what the home page shows, whether the book page shows its cover as a 3D book and
/// whether advertisements are skipped
/// </summary>
public sealed class Prefs(Interop interop)
{
    private const string DefaultsKey = "sw.reader.defaults";
    private const string SeriesPrefix = "sw.reader.series.";
    private const string FileLocationsPrefix = "sw.fileLocations.";
    private const string ExpertFiltersPrefix = "sw.findBooks.expert.";
    private const string HomeLayoutPrefix = "sw.home.";
    private const string HomeLibrariesPrefix = "sw.homeLibraries.";
    private const string BookCover3DPrefix = "sw.bookCover3d.";
    private const string FollowRightToLeftPrefix = "sw.reader.followRtl.";
    private const string SkipAdsPrefix = "sw.reader.skipAds.";
    private const string BookDirectionPrefix = "sw.reader.book.";
    private const string KeepScreenOnPrefix = "sw.reader.keepScreenOn.";
    private const string OfflinePrefix = "sw.offline.";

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

    /// <summary>Whether "Find books" shows its technical filters. Saved per user in this browser; off until the user turns it on.</summary>
    public async Task<bool> ShowExpertFiltersAsync(UserDto? user) =>
        user is not null && await interop.GetItemAsync(ExpertFiltersPrefix + user.Id) == "1";

    /// <summary>Saves the user's choice for <see cref="ShowExpertFiltersAsync"/> in this browser</summary>
    public Task SetShowExpertFiltersAsync(UserDto user, bool show) => interop.SetItemAsync(ExpertFiltersPrefix + user.Id, show ? "1" : "0");

    /// <summary>The rows of this user's home page and their order. Saved per user in this browser; every row until the user chooses.</summary>
    public async Task<HomeLayout> HomeLayoutAsync(UserDto? user) =>
        user is null ? HomeLayout.Default : HomeLayout.Parse(await interop.GetItemAsync(HomeLayoutPrefix + user.Id));

    /// <summary>Saves the user's choice for <see cref="HomeLayoutAsync"/> in this browser</summary>
    public Task SetHomeLayoutAsync(UserDto user, HomeLayout layout) => interop.SetItemAsync(HomeLayoutPrefix + user.Id, layout.ToString());

    /// <summary>The libraries this user's home page shows. Saved per user in this browser; every library until the user chooses.</summary>
    public async Task<HomeLibraries> HomeLibrariesAsync(UserDto? user) =>
        user is null ? HomeLibraries.All : HomeLibraries.Parse(await interop.GetItemAsync(HomeLibrariesPrefix + user.Id));

    /// <summary>Saves the user's choice for <see cref="HomeLibrariesAsync"/> in this browser</summary>
    public Task SetHomeLibrariesAsync(UserDto user, HomeLibraries libraries) => interop.SetItemAsync(HomeLibrariesPrefix + user.Id, libraries.ToString());

    /// <summary>
    /// Whether the book page shows the cover as a 3D book (standing upright, turned a little, with page edges, turning towards the
    /// reader under the mouse). Saved per user in this browser; on until the user turns it off.
    /// </summary>
    public async Task<bool> ShowBookCover3DAsync(UserDto? user) =>
        user is null || await interop.GetItemAsync(BookCover3DPrefix + user.Id) != "0";

    /// <summary>Saves the user's choice for <see cref="ShowBookCover3DAsync"/> in this browser</summary>
    public Task SetShowBookCover3DAsync(UserDto user, bool show) => interop.SetItemAsync(BookCover3DPrefix + user.Id, show ? "1" : "0");

    /// <summary>
    /// Whether the reader opens series whose metadata says right to left (manga) right to left. Saved per user in this browser; on
    /// until the user turns it off. A series with its own reader settings keeps them either way.
    /// </summary>
    public async Task<bool> FollowRightToLeftAsync(UserDto? user) =>
        user is null || await interop.GetItemAsync(FollowRightToLeftPrefix + user.Id) != "0";

    /// <summary>Saves the user's choice for <see cref="FollowRightToLeftAsync"/> in this browser</summary>
    public Task SetFollowRightToLeftAsync(UserDto user, bool follow) => interop.SetItemAsync(FollowRightToLeftPrefix + user.Id, follow ? "1" : "0");

    /// <summary>
    /// Whether pages typed Advertisement (such as a scanner's credit page) are left out: the reader skips them and the 3D book does not
    /// take one for its back cover. Saved per user in this browser; on until the user turns it off.
    /// </summary>
    public async Task<bool> SkipAdsAsync(UserDto? user) =>
        user is null || await interop.GetItemAsync(SkipAdsPrefix + user.Id) != "0";

    /// <summary>Saves the user's choice for <see cref="SkipAdsAsync"/> in this browser</summary>
    public Task SetSkipAdsAsync(UserDto user, bool skip) => interop.SetItemAsync(SkipAdsPrefix + user.Id, skip ? "1" : "0");

    /// <summary>
    /// How many minutes after the last page turn or touch the reader keeps the screen on (<see cref="KeepScreenOn"/>). Saved per user
    /// in this browser; 10 minutes until the user chooses.
    /// </summary>
    public async Task<int> KeepScreenOnMinutesAsync(UserDto? user) =>
        user is not null && int.TryParse(await interop.GetItemAsync(KeepScreenOnPrefix + user.Id), System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out var minutes)
            ? KeepScreenOn.Normalized(minutes)
            : KeepScreenOn.DefaultMinutes;

    /// <summary>Saves the user's choice for <see cref="KeepScreenOnMinutesAsync"/> in this browser</summary>
    public Task SetKeepScreenOnMinutesAsync(UserDto user, int minutes) =>
        interop.SetItemAsync(KeepScreenOnPrefix + user.Id, KeepScreenOn.Normalized(minutes).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// How much space (MB) the comics opened last may use on this device for reading offline (<see cref="OfflineReading"/>). Saved per
    /// user in this browser; 1 GB until the user chooses.
    /// </summary>
    public async Task<int> OfflineMegabytesAsync(UserDto? user) =>
        user is not null && int.TryParse(await interop.GetItemAsync(OfflinePrefix + user.Id), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var megabytes)
            ? OfflineReading.Normalized(megabytes)
            : OfflineReading.DefaultMegabytes;

    /// <summary>Saves the user's choice for <see cref="OfflineMegabytesAsync"/> in this browser</summary>
    public Task SetOfflineMegabytesAsync(UserDto user, int megabytes) =>
        interop.SetItemAsync(OfflinePrefix + user.Id, OfflineReading.Normalized(megabytes).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// The settings a book opens with (<see cref="ReaderSettings.ForBook"/>): the series' own settings or the defaults, the series'
    /// or the book's own reading direction, a direction picked in the reader for that book, and the user's
    /// <see cref="FollowRightToLeftAsync"/>
    /// </summary>
    public async Task<ReaderSettings> ReaderSettingsAsync(string seriesId, string seriesReadingDirection, string bookId, string bookReadingDirection,
        bool followRightToLeft)
    {
        var own = Parse(await interop.GetItemAsync(SeriesPrefix + seriesId))?.Normalized();
        var defaults = Parse(await interop.GetItemAsync(DefaultsKey)) ?? new ReaderSettings();
        ReaderDirection? chosen = bookReadingDirection.Length > 0
            && Enum.TryParse<ReaderDirection>(await interop.GetItemAsync(BookDirectionPrefix + bookId), out var direction) && Enum.IsDefined(direction)
            ? direction
            : null;
        return ReaderSettings.ForBook(own, defaults, seriesReadingDirection, bookReadingDirection, chosen, followRightToLeft).Normalized();
    }

    /// <summary>
    /// Saves for the series and makes mode, fit, background and cover option the new defaults. For a book with its own reading
    /// direction (<paramref name="bookId"/> set) the direction is remembered for that book and the series keeps
    /// <paramref name="seriesDirection"/>.
    /// </summary>
    public async Task SaveReaderSettingsAsync(string seriesId, ReaderSettings settings, string? bookId = null, ReaderDirection? seriesDirection = null)
    {
        if (bookId is not null)
        {
            await interop.SetItemAsync(BookDirectionPrefix + bookId, settings.Direction.ToString());
            settings = settings with { Direction = seriesDirection ?? ReaderDirection.LeftToRight };
        }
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
[JsonSerializable(typeof(List<OfflineBook>))]
[JsonSerializable(typeof(List<OfflineDescription>))]
internal sealed partial class ClientJsonContext : JsonSerializerContext;
