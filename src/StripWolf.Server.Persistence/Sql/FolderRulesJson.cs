using System.Text.Json;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>The form of <c>library.folder_rules</c>: the kinds by name</summary>
/// <param name="Top">Only in rows an older version wrote: what the folders at the top stood for at every depth</param>
/// <param name="Levels">Null in those rows</param>
internal sealed record FolderRulesJson(string? Top, Dictionary<string, string> Folders, Dictionary<int, List<string>>? Levels = null)
{
    public static string Write(FolderRules rules) => JsonSerializer.Serialize(
        new FolderRulesJson(null, rules.Folders.ToDictionary(folder => folder.Key, folder => EnumNames.Of(folder.Value), StringComparer.Ordinal),
            rules.Levels.ToDictionary(depth => depth.Key, depth => depth.Value.Select(EnumNames.Of).ToList())),
        DataJsonContext.Default.FolderRulesJson);

    /// <summary>The stored rules; an empty column is a library whose folders nobody described</summary>
    public static FolderRules Read(string json)
    {
        if (json.Length == 0 || JsonSerializer.Deserialize(json, DataJsonContext.Default.FolderRulesJson) is not { } stored)
        {
            return FolderRules.Default;
        }
        var folders = stored.Folders.ToDictionary(folder => folder.Key, folder => EnumNames.ParseFolderKind(folder.Value), StringComparer.Ordinal);
        return stored.Levels is { } levels
            ? new FolderRules(levels.ToDictionary(depth => depth.Key, IReadOnlyList<FolderKind> (depth) => depth.Value.Select(EnumNames.ParseFolderKind).ToList()), folders)
            : FolderRules.ForTop(EnumNames.ParseFolderKind(stored.Top), folders);
    }
}
