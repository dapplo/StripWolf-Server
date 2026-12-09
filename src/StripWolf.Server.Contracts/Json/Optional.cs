using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace StripWolf.Server.Contracts.Json;

/// <summary>
/// A PATCH field that distinguishes "absent" (<see cref="IsSet"/> false: keep the current value) from an explicit value,
/// including an explicit JSON <c>null</c> (<see cref="IsSet"/> true, <see cref="Value"/> null: clear the value).
/// Komga does the same with its <c>isSet("field")</c> tracking.
/// </summary>
/// <remarks>
/// AOT-safe: each property declares <c>[JsonConverter(typeof(OptionalConverter&lt;T&gt;))]</c> with a closed generic type,
/// so the source generator instantiates the converter directly (no <c>MakeGenericType</c>). The element type
/// <typeparamref name="T"/> must be registered in the same <see cref="JsonSerializerContext"/>.
/// Properties also carry <c>[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]</c> so an unset value
/// is omitted when a client (the Blazor UI) serializes a patch.
/// </remarks>
public readonly struct Optional<T> : IEquatable<Optional<T>>
{
    private readonly T _value;

    public Optional(T value)
    {
        _value = value;
        IsSet = true;
    }

    /// <summary>true when the property was present in the JSON (even with null)</summary>
    public bool IsSet { get; }

    /// <summary>The value; default when not set</summary>
    public T Value => _value;

    /// <summary>The value when set, otherwise <paramref name="current"/></summary>
    public T Or(T current) => IsSet ? _value : current;

    public static implicit operator Optional<T>(T value) => new(value);

    public static Optional<T> Unset => default;

    public bool Equals(Optional<T> other) => IsSet == other.IsSet && EqualityComparer<T>.Default.Equals(_value, other._value);

    public override bool Equals(object? obj) => obj is Optional<T> other && Equals(other);

    public override int GetHashCode() => IsSet ? HashCode.Combine(true, _value) : 0;

    public static bool operator ==(Optional<T> left, Optional<T> right) => left.Equals(right);

    public static bool operator !=(Optional<T> left, Optional<T> right) => !left.Equals(right);

    public override string ToString() => IsSet ? $"Set({_value})" : "Unset";
}

/// <summary>JSON converter for <see cref="Optional{T}"/>; see the remarks there</summary>
public sealed class OptionalConverter<T> : JsonConverter<Optional<T>>
{
    public override bool HandleNull => true;

    public override Optional<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return new Optional<T>(default!);
        }
        var typeInfo = (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
        return new Optional<T>(JsonSerializer.Deserialize(ref reader, typeInfo)!);
    }

    public override void Write(Utf8JsonWriter writer, Optional<T> value, JsonSerializerOptions options)
    {
        if (!value.IsSet || value.Value is null)
        {
            writer.WriteNullValue();
            return;
        }
        var typeInfo = (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
        JsonSerializer.Serialize(writer, value.Value, typeInfo);
    }
}
