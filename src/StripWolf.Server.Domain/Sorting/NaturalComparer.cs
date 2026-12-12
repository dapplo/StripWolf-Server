namespace StripWolf.Server.Domain.Sorting;

/// <summary>
/// Natural, case-insensitive string order: runs of digits compare by their numeric value ("page2" &lt; "page10"),
/// everything else character by character ignoring case. Numbers of any length are supported (no overflow).
/// Strings that are equal in that sense (e.g. "Page01" and "page1") are ordered by fewer leading zeros, then ordinally,
/// so the order is total and sorting is deterministic.
/// Ported from StripWolf's <c>ComicPageComparer</c>; the same order as Komga's natural sort.
/// </summary>
public sealed class NaturalComparer : IComparer<string>
{
    /// <summary>The shared instance.</summary>
    public static NaturalComparer Instance { get; } = new();

    private NaturalComparer()
    {
    }

    /// <inheritdoc />
    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var result = CompareNatural(x, y, out var zeroTieBreak);
        if (result != 0)
        {
            return result;
        }

        return zeroTieBreak != 0 ? zeroTieBreak : string.CompareOrdinal(x, y);
    }

    /// <summary>Natural comparison without the final tie-breaks (0 when the strings are equal in natural order).</summary>
    internal static int CompareNatural(ReadOnlySpan<char> x, ReadOnlySpan<char> y, out int zeroTieBreak)
    {
        zeroTieBreak = 0;
        var xi = 0;
        var yi = 0;
        while (xi < x.Length && yi < y.Length)
        {
            var xc = x[xi];
            var yc = y[yi];
            if (char.IsAsciiDigit(xc) && char.IsAsciiDigit(yc))
            {
                var xStart = xi;
                var yStart = yi;
                while (xi < x.Length && char.IsAsciiDigit(x[xi]))
                {
                    xi++;
                }

                while (yi < y.Length && char.IsAsciiDigit(y[yi]))
                {
                    yi++;
                }

                var xRun = x[xStart..xi];
                var yRun = y[yStart..yi];
                var xTrimmed = xRun.TrimStart('0');
                var yTrimmed = yRun.TrimStart('0');

                // More significant digits means a larger number; equal length compares digit by digit
                if (xTrimmed.Length != yTrimmed.Length)
                {
                    return xTrimmed.Length.CompareTo(yTrimmed.Length);
                }

                var digits = xTrimmed.SequenceCompareTo(yTrimmed);
                if (digits != 0)
                {
                    return Math.Sign(digits);
                }

                if (zeroTieBreak == 0 && xRun.Length != yRun.Length)
                {
                    zeroTieBreak = xRun.Length.CompareTo(yRun.Length);
                }

                continue;
            }

            if (xc != yc)
            {
                var difference = char.ToLowerInvariant(xc).CompareTo(char.ToLowerInvariant(yc));
                if (difference != 0)
                {
                    return difference;
                }
            }

            xi++;
            yi++;
        }

        // The shorter remainder comes first
        return (x.Length - xi).CompareTo(y.Length - yi);
    }
}

/// <summary>
/// Natural order of archive entry paths, segment by segment (both <c>/</c> and <c>\</c> separate segments): "ch2/p10.jpg"
/// comes before "ch10/p1.jpg", and inside a folder the files are sorted naturally. At the same level a folder sorts before
/// a file with the same name. Ported from StripWolf's <c>ComicPageComparer</c>.
/// </summary>
public sealed class NaturalPathComparer : IComparer<string>
{
    /// <summary>The shared instance.</summary>
    public static NaturalPathComparer Instance { get; } = new();

    private static readonly char[] Separators = ['/', '\\'];

    private NaturalPathComparer()
    {
    }

    /// <inheritdoc />
    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var xRest = x.AsSpan();
        var yRest = y.AsSpan();
        var zeroTieBreak = 0;
        while (true)
        {
            var xSeparator = xRest.IndexOfAny(Separators);
            var ySeparator = yRest.IndexOfAny(Separators);
            var xSegment = xSeparator >= 0 ? xRest[..xSeparator] : xRest;
            var ySegment = ySeparator >= 0 ? yRest[..ySeparator] : yRest;

            var result = NaturalComparer.CompareNatural(xSegment, ySegment, out var segmentZeros);
            if (result != 0)
            {
                return result;
            }

            if (zeroTieBreak == 0)
            {
                zeroTieBreak = segmentZeros;
            }

            var xIsLast = xSeparator < 0;
            var yIsLast = ySeparator < 0;
            if (xIsLast || yIsLast)
            {
                if (xIsLast && yIsLast)
                {
                    break;
                }

                // Same name: the folder (more segments) comes first
                return xIsLast ? 1 : -1;
            }

            xRest = xRest[(xSeparator + 1)..];
            yRest = yRest[(ySeparator + 1)..];
        }

        return zeroTieBreak != 0 ? zeroTieBreak : string.CompareOrdinal(x, y);
    }
}
