using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;

namespace StripWolf.Server.Imaging;

/// <summary>
/// The sRGB colours of a printer's ink amounts, by the inks' colour profile. ImageSharp converts the points of a grid over the four
/// inks once; the colours between them are interpolated (three inks in tetrahedra, the black one linearly), as colour engines do.
/// Converting every pixel through the profile takes ten times as long. The grid (1.3 MB) is native memory, not on the managed heap: dispose it. The darkest print becomes black (black point compensation), as in
/// PDFium, whose colour engine does so for printers' profiles; ImageSharp keeps it as grey as it is on paper.
/// </summary>
internal sealed class InkColours : IDisposable
{
    private const int Points = 17;
    private const int GridSize = Points * Points * Points * Points;

    // the black ink runs fastest: the colours for a little less and a little more of it are read at once
    private const int CyanStep = Points * Points * Points;
    private const int MagentaStep = Points * Points;
    private const int YellowStep = Points;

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

    /// <summary>For each amount of an ink, where its grid point below starts</summary>
    private static readonly int[] CyanPoints = Offsets(CyanStep), MagentaPoints = Offsets(MagentaStep), YellowPoints = Offsets(YellowStep), BlackPoints = Offsets(1);

    /// <summary>For each amount of an ink, how far it is from that point to the next (of 255)</summary>
    private static readonly int[] Beyond = [.. Enumerable.Range(0, 256).Select(amount => (amount * (Points - 1)) - (Below(amount) * 255))];

    /// <summary>Blue, green, red (0 to 255) and an unused value at the grid points, each divided by 255: the weights add up to 255</summary>
    private readonly NativeBuffer _grid;

    private InkColours(NativeBuffer grid) => _grid = grid;

    public void Dispose() => ((IDisposable)_grid).Dispose();

    /// <summary>The grid point at or below an amount; never the last one, so that there is always a next</summary>
    private static int Below(int amount) => Math.Min(amount * (Points - 1) / 255, Points - 2);

    private static int[] Offsets(int step) => [.. Enumerable.Range(0, 256).Select(amount => Below(amount) * step)];

    /// <summary>Null when <paramref name="profile"/> is not a usable colour profile of four inks</summary>
    public static InkColours? Create(ReadOnlySpan<byte> profile)
    {
        if (profile.Length < 128)
        {
            return null;
        }
        NativeBuffer? grid = null;
        try
        {
            // ImageSharp reads a profile only from an array of its own
            var bytes = profile.ToArray();
            // the rendering intent in the header: perceptual, which PDFium uses too
            bytes.AsSpan(64, 4).Clear();
            var source = new IccProfile(bytes);
            if (!source.CheckIsValid() || source.Header.DataColorSpace != IccColorSpaceType.Cmyk)
            {
                return null;
            }
            var converter = new ColorProfileConverter(new ColorConversionOptions { SourceIccProfile = source, TargetIccProfile = new IccProfile(Srgb) });
            var darkest = converter.Convert<Cmyk, Rgb>(new Cmyk(1, 1, 1, 1));
            var black = (0.2126f * Linear(darkest.R)) + (0.7152f * Linear(darkest.G)) + (0.0722f * Linear(darkest.B));
            if (black > MaxBlack)
            {
                return null;
            }
            grid = new NativeBuffer(GridSize * Vector128<byte>.Count);
            var points = MemoryMarshal.Cast<byte, Vector128<float>>(grid.GetSpan());
            // one amount of cyan at a time: small arrays
            var inks = new Cmyk[CyanStep];
            var colours = new Rgb[CyanStep];
            for (var start = 0; start < GridSize; start += CyanStep)
            {
                for (var i = 0; i < inks.Length; i++)
                {
                    inks[i] = new Cmyk(Amount(start / CyanStep), Amount(i / MagentaStep), Amount(i / YellowStep), Amount(i));
                }
                converter.Convert<Cmyk, Rgb>(inks, colours);
                for (var i = 0; i < colours.Length; i++)
                {
                    points[start + i] = Vector128.Create(Level(colours[i].B, black), Level(colours[i].G, black), Level(colours[i].R, black), 0f);
                }
            }
            var made = new InkColours(grid);
            grid = null;
            return made;
        }
        catch (Exception exception) when (exception is InvalidIccProfileException or ArgumentException or NotSupportedException or NotImplementedException
            or InvalidOperationException or IndexOutOfRangeException or OverflowException)
        {
            // a damaged or unusual profile: the caller draws the picture another way
            return null;
        }
        finally
        {
            ((IDisposable?)grid)?.Dispose();
        }

        static float Amount(int index) => index % Points / (float)(Points - 1);
        static float Linear(float value) => !(value > 0f) ? 0f : value <= 0.04045f ? value / 12.92f : MathF.Pow((MathF.Min(value, 1f) + 0.055f) / 1.055f, 2.4f);

        // black point compensation: paper stays white, all inks together become black, light in between is scaled
        static float Level(float value, float black)
        {
            var light = Math.Max(0f, (Linear(value) - black) / (1f - black));
            return light <= 0.0031308f ? light * 12.92f : (1.055f * MathF.Pow(light, 1f / 2.4f)) - 0.055f;
        }
    }

    /// <summary>
    /// The colours of one row: <paramref name="colour"/> holds cyan, magenta and yellow (3 bytes a pixel), <paramref name="black"/> the
    /// black ink, each 255 minus the ink when it is inverted; <paramref name="bgr"/> gets blue, green and red
    /// </summary>
    public void ToBgr(ReadOnlySpan<byte> colour, bool colourInverted, ReadOnlySpan<byte> black, bool blackInverted, Span<byte> bgr)
    {
        // the reads and writes below are not checked one by one
        ArgumentOutOfRangeException.ThrowIfNotEqual(colour.Length, black.Length * 3, nameof(colour));
        ArgumentOutOfRangeException.ThrowIfNotEqual(bgr.Length, colour.Length, nameof(bgr));
        var flip = (colourInverted ? 0x00FFFFFFu : 0u) | (blackInverted ? 0xFF000000u : 0u);
        ref var grid = ref Unsafe.As<byte, float>(ref MemoryMarshal.GetReference(_grid.GetSpan()));
        ref var cyanPoints = ref MemoryMarshal.GetArrayDataReference(CyanPoints);
        ref var magentaPoints = ref MemoryMarshal.GetArrayDataReference(MagentaPoints);
        ref var yellowPoints = ref MemoryMarshal.GetArrayDataReference(YellowPoints);
        ref var blackPoints = ref MemoryMarshal.GetArrayDataReference(BlackPoints);
        ref var beyond = ref MemoryMarshal.GetArrayDataReference(Beyond);
        ref var from = ref MemoryMarshal.GetReference(colour);
        ref var to = ref MemoryMarshal.GetReference(bgr);
        var last = -1L;
        var result = 0u;
        for (nint x = 0, at = 0; x < black.Length; x++, at += 3)
        {
            var pixel = ((uint)black[(int)x] << 24 | (uint)Unsafe.Add(ref from, at + 2) << 16 | (uint)Unsafe.Add(ref from, at + 1) << 8 | Unsafe.Add(ref from, at)) ^ flip;
            if (pixel != last)
            {
                // neighbours are often equal: margins, balloons, flat areas
                last = pixel;
                var (c, m, y, k) = ((nint)(pixel & 0xFF), (nint)((pixel >> 8) & 0xFF), (nint)((pixel >> 16) & 0xFF), (nint)(pixel >> 24));
                var corner = Unsafe.Add(ref cyanPoints, c) + Unsafe.Add(ref magentaPoints, m) + Unsafe.Add(ref yellowPoints, y) + Unsafe.Add(ref blackPoints, k);

                // Between the four corners of the tetrahedron of the cube the three colour inks lie in, along the ink that is furthest
                // beyond its point first. Sorted without branches, which noisy pictures would mispredict: each key is the distance and,
                // below it, the step to the ink's next point
                const int stepBits = 13;
                var cyan = (Unsafe.Add(ref beyond, c) << stepBits) | CyanStep;
                var magenta = (Unsafe.Add(ref beyond, m) << stepBits) | MagentaStep;
                var yellow = (Unsafe.Add(ref beyond, y) << stepBits) | YellowStep;
                var (high, low) = (Math.Max(cyan, magenta), Math.Min(cyan, magenta));
                var (most, rest) = (Math.Max(high, yellow), Math.Min(high, yellow));
                var (middle, least) = (Math.Max(rest, low), Math.Min(rest, low));
                var first = corner + (most & ((1 << stepBits) - 1));
                var second = first + (middle & ((1 << stepBits) - 1));
                (most, middle, least) = (most >> stepBits, middle >> stepBits, least >> stepBits);

                // each read is two neighbours: this grid point of the black ink, and the next
                var sum = (Pair(ref grid, corner) * (255 - most)) + (Pair(ref grid, first) * (most - middle))
                    + (Pair(ref grid, second) * (middle - least)) + (Pair(ref grid, corner + CyanStep + MagentaStep + YellowStep) * least);
                var value = sum.GetLower() + ((sum.GetUpper() - sum.GetLower()) * (Unsafe.Add(ref beyond, k) * (1f / 255f)));
                var levels = Vector128.ConvertToInt32(value + Vector128.Create(0.5f));
                result = Vector128.Narrow(Vector128.Narrow(levels, levels).AsUInt16(), Vector128<ushort>.Zero).AsUInt32().ToScalar();
            }
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, at), (ushort)result);
            Unsafe.Add(ref to, at + 2) = (byte)(result >> 16);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Pair(ref float grid, int point) => Vector256.LoadUnsafe(ref grid, (nuint)point * 4);
}
