using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StripWolf.Server.Contracts.Json;

/// <summary>
/// Komga's timestamp format: <c>yyyy-MM-dd'T'HH:mm:ss'Z'</c>, always UTC with seconds precision.
/// Reading accepts any ISO-8601 timestamp (with or without fraction or offset) and converts it to UTC.
/// </summary>
public sealed class KomgaDateTimeConverter : JsonConverter<DateTime>
{
    /// <summary>The exact output format</summary>
    public const string Format = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("Expected a timestamp string");
        }
        var text = reader.GetString()!;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value))
        {
            throw new JsonException("Invalid timestamp");
        }
        return value.UtcDateTime;
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(ToKomgaString(value));
    }

    /// <summary>Formats a timestamp like Komga (a local or unspecified kind is treated as UTC)</summary>
    public static string ToKomgaString(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
        return utc.ToString(Format, CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Release dates: <c>yyyy-MM-dd</c>, as Komga's <c>LocalDate</c>
/// </summary>
public sealed class KomgaDateOnlyConverter : JsonConverter<DateOnly>
{
    public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String
            || !DateOnly.TryParseExact(reader.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            throw new JsonException("Expected a date in the format yyyy-MM-dd");
        }
        return value;
    }

    public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options)
    {
        Span<byte> buffer = stackalloc byte[10];
        value.TryFormat(buffer, out var written, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        writer.WriteStringValue(buffer[..written]);
    }
}

/// <summary>
/// The timestamp of Spring Boot's error body (<c>java.util.Date</c> through Jackson): <c>2024-05-17T12:00:00.000+00:00</c>
/// </summary>
public sealed class SpringErrorTimestampConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String
            || !DateTimeOffset.TryParse(reader.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value))
        {
            throw new JsonException("Invalid timestamp");
        }
        return value;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'+00:00'", CultureInfo.InvariantCulture));
    }
}

