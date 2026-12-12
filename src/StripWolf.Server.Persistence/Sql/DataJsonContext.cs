using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using System.Text.Json.Serialization;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>JSON of the few columns stored as JSON arrays (library exclusions and naming languages)</summary>
[JsonSerializable(typeof(IReadOnlyList<string>))]
internal sealed partial class DataJsonContext : JsonSerializerContext;
