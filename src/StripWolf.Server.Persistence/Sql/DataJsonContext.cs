using System.Text.Json.Serialization;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>JSON of the few columns stored as JSON arrays (library exclusions and naming languages, the folder rules of a library, import clues and targets, the sampled pages of a PDF)</summary>
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(FolderRulesJson))]
[JsonSerializable(typeof(List<StripWolf.Server.Domain.ImportClue>))]
[JsonSerializable(typeof(StripWolf.Server.Domain.ImportTarget))]
[JsonSerializable(typeof(StripWolf.Server.Domain.ImportQualityComparison))]
[JsonSerializable(typeof(IReadOnlyList<StripWolf.Server.Domain.ContentSample>))]
internal sealed partial class DataJsonContext : JsonSerializerContext;
