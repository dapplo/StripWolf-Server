using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;

namespace StripWolf.Server.Imaging;

/// <summary>
/// The sRGB colours of a printer's ink amounts, by the inks' colour profile. ImageSharp converts the points of a grid over the four
/// inks once; the colours between them are interpolated (three inks in tetrahedra, the black one linearly), as colour engines do.
/// Converting every pixel through the profile takes ten times as long. The darkest print becomes black (black point compensation), as in
/// PDFium, whose colour engine does so for printers' profiles; ImageSharp keeps it as grey as it is on paper.
/// </summary>
internal sealed class InkColours
{
    private const int Points = 17;
    private const int CyanStep = Points * Points;
    private const int MagentaStep = Points;
    private const int YellowStep = 1;
    private const int BlackStep = Points * Points * Points;

    /// <summary>The sRGB profile to convert to (made by Little CMS, "No copyright, use freely"); ImageSharp has one but does not offer it</summary>
    private static readonly byte[] Srgb = Convert.FromBase64String(
        "AAACTGxjbXMEQAAAbW50clJHQiBYWVogB+oADAAWABcADAAjYWNzcEFQUEwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAPbWAAEAAAAA0y1sY21zAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAALZGVzYwAAAQgAAAA2Y3BydAAAAUAAAABMd3RwdAAAAYwAAAAUY2hhZAAAAaAAAAAsclhZWgAAAcwAAAAUYlhZ" +
        "WgAAAeAAAAAUZ1hZWgAAAfQAAAAUclRSQwAAAggAAAAgZ1RSQwAAAggAAAAgYlRSQwAAAggAAAAgY2hybQAAAigAAAAkbWx1YwAAAAAAAAABAAAADGVuVVMAAAAaAAAAHA" +
        "BzAFIARwBCACAAYgB1AGkAbAB0AC0AaQBuAABtbHVjAAAAAAAAAAEAAAAMZW5VUwAAADAAAAAcAE4AbwAgAGMAbwBwAHkAcgBpAGcAaAB0ACwAIAB1AHMAZQAgAGYAcgBl" +
        "AGUAbAB5WFlaIAAAAAAAAPbWAAEAAAAA0y1zZjMyAAAAAAABDEIAAAXe///zJQAAB5MAAP2Q///7of///aIAAAPcAADAblhZWiAAAAAAAABvoAAAOPUAAAOQWFlaIAAAAA" +
        "AAACSfAAAPhAAAtsNYWVogAAAAAAAAYpcAALeHAAAY2XBhcmEAAAAAAAMAAAACZmYAAPKnAAANWQAAE9AAAApbY2hybQAAAAAAAwAAAACj1wAAVHsAAEzNAACZmgAAJmYA" +
        "AA9c");

    /// <summary>The light (of 1) all inks together may still reflect; a profile with more is not a printer's (Lab lightness 50)</summary>
    private const float MaxBlack = 0.18f;

    /// <summary>For each ink amount, the grid point below it and how far it is from there to the next</summary>
    private static readonly (int Point, float Beyond)[] Steps = [.. Enumerable.Range(0, 256).Select(amount =>
    {
        var place = amount * (Points - 1) / 255f;
        var point = Math.Min((int)place, Points - 2);
        return (point, place - point);
    })];

    /// <summary>Blue, green and red (0 to 255) at the grid points</summary>
    private readonly Vector128<float>[] _grid;

    private InkColours(Vector128<float>[] grid) => _grid = grid;

    /// <summary>Null when <paramref name="profile"/> is not a usable colour profile of four inks</summary>
    public static InkColours? Create(ReadOnlySpan<byte> profile)
    {
        try
        {
            var bytes = profile.ToArray();
            if (bytes.Length < 128)
            {
                return null;
            }
            // the rendering intent in the header: perceptual, which PDFium uses too
            bytes.AsSpan(64, 4).Clear();
            var source = new IccProfile(bytes);
            if (!source.CheckIsValid() || source.Header.DataColorSpace != IccColorSpaceType.Cmyk)
            {
                return null;
            }
            var converter = new ColorProfileConverter(new ColorConversionOptions { SourceIccProfile = source, TargetIccProfile = new IccProfile(Srgb) });
            var inks = new Cmyk[BlackStep * Points];
            for (var i = 0; i < inks.Length; i++)
            {
                inks[i] = new Cmyk(Amount(i / CyanStep), Amount(i / MagentaStep), Amount(i), Amount(i / BlackStep));
            }
            var colours = new Rgb[inks.Length];
            converter.Convert<Cmyk, Rgb>(inks, colours);
            var darkest = colours[^1];
            var black = (0.2126f * Linear(darkest.R)) + (0.7152f * Linear(darkest.G)) + (0.0722f * Linear(darkest.B));
            if (black > MaxBlack)
            {
                return null;
            }
            var grid = new Vector128<float>[inks.Length];
            for (var i = 0; i < grid.Length; i++)
            {
                grid[i] = Vector128.Create(Level(colours[i].B, black), Level(colours[i].G, black), Level(colours[i].R, black), 0f);
            }
            return new InkColours(grid);
        }
        catch (Exception exception) when (exception is InvalidIccProfileException or ArgumentException or NotSupportedException or NotImplementedException
            or InvalidOperationException or IndexOutOfRangeException or OverflowException)
        {
            // a damaged or unusual profile: the caller draws the picture another way
            return null;
        }

        static float Amount(int index) => index % Points / (float)(Points - 1);
        static float Linear(float value) => !(value > 0f) ? 0f : value <= 0.04045f ? value / 12.92f : MathF.Pow((MathF.Min(value, 1f) + 0.055f) / 1.055f, 2.4f);

        // black point compensation: paper stays white, all inks together become black, light in between is scaled
        static float Level(float value, float black)
        {
            var light = Math.Max(0f, (Linear(value) - black) / (1f - black));
            return 255f * (light <= 0.0031308f ? light * 12.92f : (1.055f * MathF.Pow(light, 1f / 2.4f)) - 0.055f);
        }
    }

    /// <summary>
    /// The colours of one row: <paramref name="colour"/> holds cyan, magenta and yellow (3 bytes a pixel), <paramref name="black"/> the
    /// black ink, each 255 minus the ink when it is inverted; <paramref name="bgr"/> gets blue, green and red
    /// </summary>
    public void ToBgr(ReadOnlySpan<byte> colour, bool colourInverted, ReadOnlySpan<byte> black, bool blackInverted, Span<byte> bgr)
    {
        var flip = (colourInverted ? 0x00FFFFFFu : 0u) | (blackInverted ? 0xFF000000u : 0u);
        ref var grid = ref MemoryMarshal.GetArrayDataReference(_grid);
        var steps = Steps.AsSpan(0, 256);
        var last = -1L;
        int blue = 0, green = 0, red = 0;
        for (var x = 0; x < black.Length; x++)
        {
            var pixel = ((uint)black[x] << 24 | (uint)colour[(3 * x) + 2] << 16 | (uint)colour[(3 * x) + 1] << 8 | colour[3 * x]) ^ flip;
            if (pixel != last)
            {
                // neighbours are often equal: margins, balloons, flat areas
                last = pixel;
                var (c, cyan) = steps[(int)(pixel & 0xFF)];
                var (m, magenta) = steps[(int)((pixel >> 8) & 0xFF)];
                var (y, yellow) = steps[(int)((pixel >> 16) & 0xFF)];
                var (k, rest) = steps[(int)(pixel >> 24)];
                ref var corner = ref Unsafe.Add(ref grid, (c * CyanStep) + (m * MagentaStep) + (y * YellowStep) + (k * BlackStep));
                var value = Tetrahedron(ref corner, cyan, magenta, yellow);
                if (rest > 0)
                {
                    var next = Tetrahedron(ref Unsafe.Add(ref corner, BlackStep), cyan, magenta, yellow);
                    value += (next - value) * rest;
                }
                var levels = Vector128.ConvertToInt32(value + Vector128.Create(0.5f));
                blue = levels.GetElement(0);
                green = levels.GetElement(1);
                red = levels.GetElement(2);
            }
            bgr[3 * x] = (byte)blue;
            bgr[(3 * x) + 1] = (byte)green;
            bgr[(3 * x) + 2] = (byte)red;
        }
    }

    /// <summary>Between the four corners of the tetrahedron of the cube the three amounts lie in: along the ink with the most rest first</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Tetrahedron(ref Vector128<float> corner, float cyan, float magenta, float yellow)
    {
        int first, second;
        float most, middle, least;
        if (cyan >= magenta)
        {
            if (magenta >= yellow)
            {
                (first, second, most, middle, least) = (CyanStep, CyanStep + MagentaStep, cyan, magenta, yellow);
            }
            else if (cyan >= yellow)
            {
                (first, second, most, middle, least) = (CyanStep, CyanStep + YellowStep, cyan, yellow, magenta);
            }
            else
            {
                (first, second, most, middle, least) = (YellowStep, YellowStep + CyanStep, yellow, cyan, magenta);
            }
        }
        else if (cyan >= yellow)
        {
            (first, second, most, middle, least) = (MagentaStep, MagentaStep + CyanStep, magenta, cyan, yellow);
        }
        else if (magenta >= yellow)
        {
            (first, second, most, middle, least) = (MagentaStep, MagentaStep + YellowStep, magenta, yellow, cyan);
        }
        else
        {
            (first, second, most, middle, least) = (YellowStep, YellowStep + MagentaStep, yellow, magenta, cyan);
        }
        return (corner * (1f - most))
            + (Unsafe.Add(ref corner, first) * (most - middle))
            + (Unsafe.Add(ref corner, second) * (middle - least))
            + (Unsafe.Add(ref corner, CyanStep + MagentaStep + YellowStep) * least);
    }
}
