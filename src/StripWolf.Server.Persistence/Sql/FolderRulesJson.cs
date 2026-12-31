using System.Text.Json;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>The form of <c>library.folder_rules</c>: the kinds by name</summary>
internal sealed record FolderRulesJson(string Top, Dictionary<string, string> Folders)
{
    public static string Write(FolderRules rules) => JsonSerializer.Serialize(
        new FolderRulesJson(EnumNames.Of(rules.Top), rules.Folders.ToDictionary(folder => folder.Key, folder => EnumNames.Of(folder.Value), StringComparer.Ordinal)),
        DataJsonContext.Default.FolderRulesJson);

    /// <summary>The stored rules; an empty column is a library whose folders nobody described</summary>
    public static FolderRules Read(string json) => json.Length == 0 || JsonSerializer.Deserialize(json, DataJsonContext.Default.FolderRulesJson) is not { } stored
        ? FolderRules.Default
        : new FolderRules(EnumNames.ParseFolderKind(stored.Top), stored.Folders.ToDictionary(folder => folder.Key, folder => EnumNames.ParseFolderKind(folder.Value), StringComparer.Ordinal));
}
