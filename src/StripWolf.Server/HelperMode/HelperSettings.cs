using System.Text.Json;
using System.Text.Json.Serialization;
using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Application.Identification;

namespace StripWolf.Server.HelperMode;

/// <summary>What a helper remembers between two starts (<c>helper.json</c> in its data folder, readable by its user only: it holds the key)</summary>
/// <param name="Server">The server's address</param>
/// <param name="Key">The helper's key</param>
/// <param name="Folders">The server's folders and where they are here; an empty place: not on this computer</param>
/// <param name="Speed">One of <see cref="IdentificationSpeeds"/>, null: the default</param>
internal sealed record HelperSettings(string Server, string Key, HelperFolderPair[] Folders, string? Speed = null)
{
    public const string FileName = "helper.json";

    /// <summary>The stored settings, null when there are none (or they cannot be read)</summary>
    public static HelperSettings? Load(string folder)
    {
        try
        {
            var settings = JsonSerializer.Deserialize(File.ReadAllBytes(Path.Combine(folder, FileName)), HelperSettingsContext.Default.HelperSettings);
            return settings is { Server.Length: > 0, Key.Length: > 0, Folders: not null } ? settings : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, FileName);
        var temp = file + ".tmp";
        File.Delete(temp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using (var stream = new FileStream(temp, options))
        {
            JsonSerializer.Serialize(stream, this, HelperSettingsContext.Default.HelperSettings);
        }
        File.Move(temp, file, overwrite: true);
    }

    public static void Delete(string folder) => File.Delete(Path.Combine(folder, FileName));
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(HelperSettings))]
internal sealed partial class HelperSettingsContext : JsonSerializerContext;
