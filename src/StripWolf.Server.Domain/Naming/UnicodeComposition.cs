using System.Text;

namespace StripWolf.Server.Domain.Naming;

/// <summary>
/// A small NFC composer for names. With invariant globalization (how the server runs) <see cref="string.Normalize()"/> returns its
/// input unchanged, so a name typed as "e" + U+0301 (macOS, NFD) and one typed as "é" would be two different folders. This composes
/// every base + combining mark pair of Latin, Greek and Cyrillic (repeatedly, so a letter with two marks works when the marks come
/// in canonical order). Other scripts are left as they are.
/// </summary>
internal static partial class UnicodeComposition
{
    private static readonly Dictionary<int, char> Map = Build();

    /// <summary>The composed form of <paramref name="text"/> (see the class remarks for what is covered)</summary>
    public static string Compose(string text)
    {
        if (!NeedsWork(text))
        {
            return text;
        }
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (builder.Length > 0 && c is >= '̀' and <= 'ͯ' && Map.TryGetValue((builder[^1] << 16) | c, out var composed))
            {
                builder[^1] = composed;
                continue;
            }
            builder.Append(c);
        }
        return builder.ToString();
    }

    private static bool NeedsWork(string text)
    {
        foreach (var c in text)
        {
            if (c is >= '̀' and <= 'ͯ')
            {
                return true;
            }
        }
        return false;
    }

    private static Dictionary<int, char> Build()
    {
        var map = new Dictionary<int, char>(Pairs.Length / 3);
        for (var i = 0; i + 2 < Pairs.Length; i += 3)
        {
            map[(Pairs[i] << 16) | Pairs[i + 1]] = Pairs[i + 2];
        }
        return map;
    }
}
