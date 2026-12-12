using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using Microsoft.Data.Sqlite;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>Collects the parameters of a dynamically composed statement; SQL text only ever receives the generated names</summary>
internal sealed class SqlParams
{
    private readonly List<KeyValuePair<string, object?>> _values = [];

    /// <summary>Adds a value and returns its placeholder (<c>$p0</c>, <c>$p1</c>, ...)</summary>
    public string Add(object? value)
    {
        var name = "$p" + _values.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _values.Add(new(name, value));
        return name;
    }

    public void ApplyTo(SqliteCommand command)
    {
        foreach (var (name, value) in _values)
        {
            command.P(name, value);
        }
    }
}
