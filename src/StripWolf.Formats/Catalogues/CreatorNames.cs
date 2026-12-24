using System.Text;
using StripWolf.Formats.Naming;

namespace StripWolf.Formats.Catalogues;

/// <summary>
/// The names of writers, artists and other contributors as people write them. Catalogues add notes that tell namesakes apart or stand
/// for a missing first name ("Adam Kubert [10434]", "Bruno (strips) Marchand", "... Franquin", "Hermann (is Hermann Huppen.)"): with
/// them, one person has several names and their books are not found together.
/// </summary>
public static class CreatorNames
{
    /// <summary>
    /// The name without bracketed notes and dots for a missing part, accents composed, white space folded; a name that is nothing
    /// else ("(anonymous)") stays as it is, trimmed
    /// </summary>
    public static string Clean(string name)
    {
        var text = UnicodeComposition.Compose(name).Trim();
        var bare = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            // an opening bracket without its closing one is part of the name
            if (text[i] is '(' or '[' && text.IndexOf(text[i] == '(' ? ')' : ']', i) is var end and > 0)
            {
                bare.Append(' ');
                i = end;
                continue;
            }
            bare.Append(text[i]);
        }
        var words = bare.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(word => word is not ("..." or "\u2026")).ToList();
        var clean = string.Join(' ', words);
        return clean.Any(char.IsLetterOrDigit) ? clean : text;
    }
}
