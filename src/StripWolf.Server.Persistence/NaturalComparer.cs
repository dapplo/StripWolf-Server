using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
namespace StripWolf.Server.Persistence;

/// <summary>
/// Natural order for book file names, like Komga's <c>natSortComparator</c> over the trimmed, accent-stripped name with
/// collapsed whitespace: case-insensitive, digit runs compared by value ("Issue 2" before "Issue 10").
/// </summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static NaturalComparer Instance { get; } = new();

    /// <summary>The normalized form used for comparing</summary>
    public static string Normalize(string name)
    {
        var folded = TextKey.Fold(name.Trim());
        var builder = new System.Text.StringBuilder(folded.Length);
        var space = false;
        foreach (var c in folded)
        {
            if (char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }
            if (space && builder.Length > 0)
            {
                builder.Append(' ');
            }
            space = false;
            builder.Append(c);
        }
        return builder.ToString();
    }

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                var si = i;
                var sj = j;
                while (si < x.Length && x[si] == '0') si++;
                while (sj < y.Length && y[sj] == '0') sj++;
                var ei = si;
                var ej = sj;
                while (ei < x.Length && char.IsAsciiDigit(x[ei])) ei++;
                while (ej < y.Length && char.IsAsciiDigit(y[ej])) ej++;
                var lengthDiff = (ei - si) - (ej - sj);
                if (lengthDiff != 0)
                {
                    return lengthDiff;
                }
                var cmp = string.CompareOrdinal(x, si, y, sj, ei - si);
                if (cmp != 0)
                {
                    return cmp;
                }
                // equal value: fewer leading zeros first
                var zeros = (si - i) - (sj - j);
                if (zeros != 0)
                {
                    return zeros;
                }
                i = ei;
                j = ej;
                continue;
            }
            var a = char.ToLowerInvariant(x[i]);
            var b = char.ToLowerInvariant(y[j]);
            if (a != b)
            {
                return a.CompareTo(b);
            }
            i++;
            j++;
        }
        return (x.Length - i) - (y.Length - j);
    }
}
