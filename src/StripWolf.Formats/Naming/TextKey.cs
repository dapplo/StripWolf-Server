using System.Text;

namespace StripWolf.Formats.Naming;

/// <summary>
/// Folding of titles for sorting and accent/case-insensitive matching (Komga's <c>stripAccents</c> + ignore case):
/// lower case, Latin diacritics removed, ligatures expanded. Implemented with a table because the server runs with
/// invariant globalization (no Unicode decomposition available). Stored next to the titles (<c>*_key</c> columns); also compares
/// catalogue search results with books (<see cref="StripWolf.Formats.Catalogues.SearchText"/>).
/// </summary>
public static class TextKey
{
    private static readonly Dictionary<char, string> Map = Build();

    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }
        StringBuilder? builder = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var lower = char.ToLowerInvariant(c);
            if (lower < 128 || !Map.TryGetValue(lower, out var replacement))
            {
                if (builder is null && lower == c)
                {
                    continue;
                }
                builder ??= new StringBuilder(text.Length).Append(text, 0, i);
                builder.Append(lower);
                continue;
            }
            builder ??= new StringBuilder(text.Length).Append(text, 0, i);
            builder.Append(replacement);
        }
        return builder?.ToString() ?? text;
    }

    private static Dictionary<char, string> Build()
    {
        var map = new Dictionary<char, string>();
        void Add(string chars, string to)
        {
            foreach (var c in chars)
            {
                map[c] = to;
            }
        }
        Add("àáâãäåāăąǎȁȃȧạảấầẩẫậắằẳẵặ", "a");
        Add("æ", "ae");
        Add("çćĉċč", "c");
        Add("ďđ", "d");
        Add("èéêëēĕėęěȅȇẹẻẽếềểễệ", "e");
        Add("ĝğġģ", "g");
        Add("ĥħ", "h");
        Add("ìíîïĩīĭįıǐȉȋịỉ", "i");
        Add("ĳ", "ij");
        Add("ĵ", "j");
        Add("ķ", "k");
        Add("ĺļľŀł", "l");
        Add("ñńņňŉ", "n");
        Add("òóôõöøōŏőǒȍȏọỏốồổỗộớờởỡợơ", "o");
        Add("œ", "oe");
        Add("ŕŗř", "r");
        Add("śŝşšș", "s");
        Add("ß", "ss");
        Add("ţťŧț", "t");
        Add("ùúûüũūŭůűųǔȕȗụủứừửữựư", "u");
        Add("ŵ", "w");
        Add("ýÿŷỳỵỷỹ", "y");
        Add("źżž", "z");
        Add("þ", "th");
        Add("ð", "d");
        Add("ﬀ", "ff");
        Add("ﬁ", "fi");
        Add("ﬂ", "fl");
        return map;
    }
}
