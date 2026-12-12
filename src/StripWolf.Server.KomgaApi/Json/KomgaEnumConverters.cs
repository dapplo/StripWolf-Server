using System.Text.Json;
using System.Text.Json.Serialization;
using StripWolf.Server.KomgaApi.Dtos;

namespace StripWolf.Server.KomgaApi.Json;

/// <summary>
/// Enums as Komga's upper-case names, read case-insensitively (Komga's Jackson accepts any case); numbers are rejected.
/// Table-driven so it needs no reflection.
/// </summary>
public abstract class KomgaEnumConverter<T>(params (T Value, string Name)[] names) : JsonConverter<T>
    where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            foreach (var (value, name) in names)
            {
                if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase))
                {
                    return value;
                }
            }
        }
        throw new JsonException($"Expected one of {string.Join(", ", names.Select(n => n.Name))}");
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        foreach (var (candidate, name) in names)
        {
            if (EqualityComparer<T>.Default.Equals(candidate, value))
            {
                writer.WriteStringValue(name);
                return;
            }
        }
        throw new JsonException($"Unknown {typeof(T).Name} value {value}");
    }
}
