using System.Text.Json;
using System.Text.Json.Serialization;
using StripWolf.Helpers;

namespace StripWolf.Server.HelperMode;

/// <summary>Keeps a helper's settings as <c>helper.json</c> in its data folder, readable by its user only: it holds the key</summary>
internal sealed class HelperSettingsFile(string folder) : IHelperStore
{
    public const string FileName = "helper.json";

    private readonly string _file = Path.Combine(folder, FileName);

    public HelperSettings? Load()
    {
        try
        {
            var settings = JsonSerializer.Deserialize(File.ReadAllBytes(_file), HelperSettingsContext.Default.HelperSettings);
            return settings is { Server.Length: > 0, Key.Length: > 0, Folders: not null } ? settings : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(HelperSettings settings)
    {
        Directory.CreateDirectory(folder);
        var temp = _file + ".tmp";
        File.Delete(temp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using (var stream = new FileStream(temp, options))
        {
            JsonSerializer.Serialize(stream, settings, HelperSettingsContext.Default.HelperSettings);
        }
        File.Move(temp, _file, overwrite: true);
    }

    public void Delete()
    {
        if (Directory.Exists(folder))
        {
            File.Delete(_file);
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(HelperSettings))]
internal sealed partial class HelperSettingsContext : JsonSerializerContext;
