using System.Globalization;

namespace StripWolf.Server.Contracts.Komga;

/// <summary>
/// Human-readable sizes exactly like Komga (<c>BinaryByteUnit.format</c> of the byteunits library):
/// units B, KiB, MiB, GiB, TiB, PiB and the pattern <c>#,##0.#</c>, e.g. <c>14.8 KiB</c>, <c>2 KiB</c>, <c>1,023 B</c>.
/// </summary>
public static class ByteSize
{
    private static readonly string[] Units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];

    public static string Format(long bytes)
    {
        if (bytes < 0)
        {
            return "";
        }
        double count = bytes;
        var unit = 0;
        while (count >= 1024d && unit < Units.Length - 1)
        {
            count /= 1024d;
            unit++;
        }
        // DecimalFormat rounds HALF_EVEN
        var rounded = Math.Round(count, 1, MidpointRounding.ToEven);
        return rounded.ToString("#,##0.#", CultureInfo.InvariantCulture) + " " + Units[unit];
    }
}
