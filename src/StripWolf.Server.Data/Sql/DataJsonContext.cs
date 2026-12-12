using System.Text.Json.Serialization;

namespace StripWolf.Server.Data.Sql;

/// <summary>JSON of the few columns stored as JSON arrays (library exclusions and naming languages)</summary>
[JsonSerializable(typeof(IReadOnlyList<string>))]
internal sealed partial class DataJsonContext : JsonSerializerContext;
