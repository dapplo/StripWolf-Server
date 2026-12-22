using System.Globalization;
using Microsoft.Data.Sqlite;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>Value conversions between .NET and the stored representation</summary>
internal static class Db
{
    /// <summary>Stored timestamp format: fixed width, UTC, milliseconds, so text order is time order</summary>
    public const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    public const string DateFormat = "yyyy-MM-dd";

    public static string Ts(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
        return utc.ToString(TimestampFormat, CultureInfo.InvariantCulture);
    }

    public static DateTime ParseTs(string text)
    {
        return DateTime.ParseExact(text, TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    }

    public static string Date(DateOnly value) => value.ToString(DateFormat, CultureInfo.InvariantCulture);

    /// <summary>Reads the rows (library id, count) of <paramref name="command"/>; the row without a library id holds the count of them all</summary>
    public static LibraryTally Tally(SqliteCommand command)
    {
        var all = 0;
        var libraries = new Dictionary<string, int>(StringComparer.Ordinal);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0))
            {
                all = reader.GetInt32(1);
            }
            else
            {
                libraries[reader.GetString(0)] = reader.GetInt32(1);
            }
        }
        return new LibraryTally(all, libraries);
    }

    public static SqliteCommand P(this SqliteCommand command, string name, object? value)
    {
        command.Parameters.AddWithValue(name, value switch
        {
            null => DBNull.Value,
            bool b => b ? 1 : 0,
            DateTime d => Ts(d),
            DateOnly d => Date(d),
            float f => (double)f,
            _ => value,
        });
        return command;
    }

    public static string Str(this SqliteDataReader reader, int i) => reader.IsDBNull(i) ? "" : reader.GetString(i);

    public static string? StrOrNull(this SqliteDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetString(i);

    public static bool Bool(this SqliteDataReader reader, int i) => !reader.IsDBNull(i) && reader.GetInt64(i) != 0;

    public static int Int(this SqliteDataReader reader, int i) => reader.IsDBNull(i) ? 0 : reader.GetInt32(i);

    public static int? IntOrNull(this SqliteDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetInt32(i);

    public static long Long(this SqliteDataReader reader, int i) => reader.IsDBNull(i) ? 0 : reader.GetInt64(i);

    public static long? LongOrNull(this SqliteDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetInt64(i);

    public static float Float(this SqliteDataReader reader, int i) => reader.IsDBNull(i) ? 0 : (float)reader.GetDouble(i);

    public static DateTime Time(this SqliteDataReader reader, int i) => reader.IsDBNull(i) ? DateTime.UnixEpoch : ParseTs(reader.GetString(i));

    public static DateTime? TimeOrNull(this SqliteDataReader reader, int i) => reader.IsDBNull(i) ? null : ParseTs(reader.GetString(i));

    public static DateOnly? DateOrNull(this SqliteDataReader reader, int i)
    {
        return reader.IsDBNull(i) || !DateOnly.TryParseExact(reader.GetString(i), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? null : d;
    }

    /// <summary>Executes a scalar query and returns a long (0 when null)</summary>
    public static long ScalarLong(this SqliteCommand command)
    {
        var value = command.ExecuteScalar();
        return value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    public static string? ScalarString(this SqliteCommand command)
    {
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : (string)value;
    }

    /// <summary>A JSON array of strings for <c>json_each(@ids)</c> parameters (ids are safe, but this escapes anyway)</summary>
    public static string JsonArray(IEnumerable<string> values)
    {
        var builder = new System.Text.StringBuilder("[");
        var first = true;
        foreach (var value in values)
        {
            if (!first)
            {
                builder.Append(',');
            }
            first = false;
            builder.Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case < ' ': builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); break;
                    default: builder.Append(c); break;
                }
            }
            builder.Append('"');
        }
        return builder.Append(']').ToString();
    }
}
