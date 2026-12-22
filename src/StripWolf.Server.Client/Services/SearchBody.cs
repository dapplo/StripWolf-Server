using System.Buffers;
using System.Text;
using System.Text.Json;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Builds Komga search bodies (<c>{"condition":{"allOf":[...]},"fullTextSearch":"..."}</c>) with a <see cref="Utf8JsonWriter"/>:
/// no reflection, values are always written as JSON strings (never concatenated).
/// Each group is an <c>anyOf</c> of <c>is</c> leaves of one field (e.g. several genres); groups are combined with <c>allOf</c>.
/// </summary>
public sealed class SearchBody
{
    private readonly List<(string Field, string Operator, IReadOnlyList<string> Values)> _groups = [];
    private string? _fullText;
    private bool _withoutTrash;

    /// <summary>field is <c>value</c> (any of <paramref name="values"/>); an empty list adds nothing</summary>
    public SearchBody AnyOf(string field, IReadOnlyList<string>? values)
    {
        if (values is { Count: > 0 })
        {
            _groups.Add((field, "is", values));
        }
        return this;
    }

    public SearchBody Is(string field, string? value) => value is null ? this : AnyOf(field, [value]);

    public SearchBody IsNot(string field, string value)
    {
        _groups.Add((field, "isNot", [value]));
        return this;
    }

    /// <summary>
    /// The sort title starts with <paramref name="letter"/> ("é" counts as E: the server compares folded titles); '#': with none of
    /// A to Z; null adds nothing
    /// </summary>
    public SearchBody TitleLetter(string? letter)
    {
        if (letter == "#")
        {
            for (var c = 'a'; c <= 'z'; c++)
            {
                _groups.Add(("titleSort", "doesNotBeginWith", [c.ToString()]));
            }
        }
        else if (letter is not null)
        {
            _groups.Add(("titleSort", "beginsWith", [letter]));
        }
        return this;
    }

    /// <summary>Leaves out what waits in the trash (<c>deleted isFalse</c>): series and books whose files are gone</summary>
    public SearchBody WithoutTrash()
    {
        _withoutTrash = true;
        return this;
    }

    public SearchBody FullText(string? text)
    {
        _fullText = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        return this;
    }

    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartObject("condition");
            w.WriteStartArray("allOf");
            if (_withoutTrash)
            {
                w.WriteStartObject();
                w.WriteStartObject("deleted");
                w.WriteString("operator", "isFalse");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            foreach (var (field, op, values) in _groups)
            {
                if (values.Count == 1)
                {
                    WriteLeaf(w, field, op, values[0]);
                    continue;
                }
                w.WriteStartObject();
                w.WriteStartArray("anyOf");
                foreach (var value in values)
                {
                    WriteLeaf(w, field, op, value);
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
            if (_fullText is not null)
            {
                w.WriteString("fullTextSearch", _fullText);
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteLeaf(Utf8JsonWriter w, string field, string op, string value)
    {
        w.WriteStartObject();
        w.WriteStartObject(field);
        if (field == "ageRating")
        {
            // Komga's age-ratings referential answers strings ("12", "None"); the condition wants a number, or isNull for "None"
            if (int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var age))
            {
                w.WriteString("operator", op);
                w.WriteNumber("value", age);
            }
            else
            {
                w.WriteString("operator", op == "is" ? "isNull" : "isNotNull");
            }
        }
        else
        {
            w.WriteString("operator", op);
            w.WriteString("value", value);
        }
        w.WriteEndObject();
        w.WriteEndObject();
    }
}
