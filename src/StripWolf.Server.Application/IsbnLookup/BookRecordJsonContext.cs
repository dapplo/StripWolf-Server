using StripWolf.Server.Domain.Lookup;
using System.Text.Json.Serialization;

namespace StripWolf.Server.Application.IsbnLookup;

/// <summary>Source-generated JSON for the cache (<c>isbn_lookup.record</c>)</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BookRecord))]
public sealed partial class BookRecordJsonContext : JsonSerializerContext;
