namespace StripWolf.Server.Domain;

/// <summary>
/// A PATCH field that distinguishes "absent" (<see cref="IsSet"/> false: keep the current value) from an explicit value,
/// including an explicit JSON <c>null</c> (<see cref="IsSet"/> true, <see cref="Value"/> null: clear the value).
/// Komga does the same with its <c>isSet("field")</c> tracking. The API adapters read and write it from JSON.
/// </summary>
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

