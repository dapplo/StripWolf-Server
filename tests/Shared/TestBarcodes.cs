using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace StripWolf.Server.Tests.Shared;

/// <summary>
/// Synthetic EAN-13 barcodes and back cover pages for tests, the barcode benchmark and the e2e library (compiled into each): the
/// standard bar patterns (L, G and R codes, the first digit as the parity pattern of the left half, guard bars, quiet zones),
/// drawn at a module width in pixels, optionally turned a little, onto a page with some picture-like content, written as JPEG.
/// </summary>
public static class TestBarcodes
{
    private static readonly string[] LCodes = ["0001101", "0011001", "0010011", "0111101", "0100011", "0110001", "0101111", "0111011", "0110111", "0001011"];
    private static readonly string[] Parity = ["LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG", "LGGLLG", "LGGGLG", "LGLGLG", "LGLGGL", "LGGLGL"];

    /// <summary>The check digit of twelve digits</summary>
    public static char CheckDigit(string twelve)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            sum += (twelve[i] - '0') * (i % 2 == 0 ? 1 : 3);
        }
        return (char)('0' + (10 - sum % 10) % 10);
    }

    /// <summary>Twelve digits plus their check digit</summary>
    public static string WithCheckDigit(string twelve) => twelve + CheckDigit(twelve);

    /// <summary>The 95 modules of an EAN-13 (true: bar); the code is used as given, also with a wrong check digit</summary>
    public static bool[] Modules(string code)
    {
        if (code.Length != 13 || !code.All(char.IsAsciiDigit))
        {
            throw new ArgumentException("13 digits expected", nameof(code));
        }
        var bits = new System.Text.StringBuilder("101");
        var parity = Parity[code[0] - '0'];
        for (var i = 1; i <= 6; i++)
        {
            var l = LCodes[code[i] - '0'];
            // G code: the R code reversed; R code: the L code inverted
            bits.Append(parity[i - 1] == 'L' ? l : new string(Invert(l).Reverse().ToArray()));
        }
        bits.Append("01010");
        for (var i = 7; i <= 12; i++)
        {
            bits.Append(Invert(LCodes[code[i] - '0']));
        }
        bits.Append("101");
        return bits.ToString().Select(c => c == '1').ToArray();
    }

    private static string Invert(string bits) => new(bits.Select(c => c == '1' ? '0' : '1').ToArray());

    /// <summary>
    /// The barcode as an image: white quiet zones (11 modules left, 7 right, a margin above and below), bars <paramref name="height"/>
    /// pixels high (the guard bars a little longer, as printed)
    /// </summary>
    public static Image<Rgb24> Draw(string code, int moduleWidth, int height)
    {
        var modules = Modules(code);
        var width = (11 + 95 + 7) * moduleWidth;
        var image = new Image<Rgb24>(width, height + 2 * moduleWidth * 4, new Rgb24(255, 255, 255));
        var top = moduleWidth * 4;
        image.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var m = 0; m < 95; m++)
                {
                    var guard = m < 3 || m is >= 45 and < 50 || m >= 92;
                    var bottom = top + height - (guard ? 0 : moduleWidth * 5);
                    if (!modules[m] || y < top || y >= bottom)
                    {
                        continue;
                    }
                    var x0 = (11 + m) * moduleWidth;
                    row.Slice(x0, moduleWidth).Fill(new Rgb24(20, 20, 20));
                }
            }
        });
        return image;
    }

    /// <summary>Where a barcode sits on a page</summary>
    public enum Position { BottomRight, BottomLeft, BottomCenter, Middle, TopLeft }

    /// <summary>
    /// A back cover page of <paramref name="width"/> × <paramref name="height"/> as JPEG (<paramref name="quality"/>): a colourful
    /// picture-like background (gradients, stripes and blocks from <paramref name="seed"/>, plus noise), and the barcode (when
    /// <paramref name="code"/> is set) on a white label at <paramref name="position"/>, turned by <paramref name="degrees"/>
    /// </summary>
    public static byte[] BackCover(string? code, int width = 1600, int height = 2400, int moduleWidth = 4, Position position = Position.BottomRight,
        float degrees = 0, int quality = 85, int seed = 1, int noise = 12)
    {
        var random = new Random(seed);
        using var page = new Image<Rgb24>(width, height);
        var (r0, g0, b0) = (random.Next(60, 200), random.Next(60, 200), random.Next(60, 200));
        page.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    // gradients and diagonal stripes as picture content: edges like those of drawn panels
                    var stripe = ((x + y) / 37 % 5 == 0) ? 60 : 0;
                    var block = ((x / 211 + y / 173) % 3 == 0) ? 40 : 0;
                    var n = noise > 0 ? random.Next(-noise, noise + 1) : 0;
                    row[x] = new Rgb24(
                        Clamp(r0 + x * 60 / width - stripe + n),
                        Clamp(g0 + y * 50 / height - block + n),
                        Clamp(b0 - stripe / 2 + block + n));
                }
            }
        });
        if (code is not null)
        {
            using var barcode = Draw(code, moduleWidth, moduleWidth * 60);
            if (degrees != 0)
            {
                barcode.Mutate(context => context.Rotate(degrees).BackgroundColor(Color.White));
            }
            // the label's offset in pixels varies with the seed, so module edges fall between pixels differently after reduction
            var margin = width / 16 + random.Next(0, 8);
            var location = position switch
            {
                Position.BottomRight => new Point(width - barcode.Width - margin, height - barcode.Height - margin),
                Position.BottomLeft => new Point(margin, height - barcode.Height - margin),
                Position.BottomCenter => new Point((width - barcode.Width) / 2, height - barcode.Height - margin),
                Position.Middle => new Point((width - barcode.Width) / 2, (height - barcode.Height) / 2),
                _ => new Point(margin, margin),
            };
            page.Mutate(context => context.DrawImage(barcode, location, 1f));
        }
        using var output = new MemoryStream();
        page.Save(output, new JpegEncoder { Quality = quality });
        return output.ToArray();
    }

    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);
}
