using QRCoder;
using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

/// <summary>
/// The client's QR encoder (pairing links) against an independent implementation (the QRCoder package, tests only) and against
/// published Reed-Solomon vectors.
/// </summary>
public class QrCodeTests
{
    public static TheoryData<string> Texts =>
    [
        "a",
        "stripwolf",
        "https://comics.example.org",
        "stripwolf://pair?url=http%3A%2F%2F192.168.1.20%3A25600&code=q2Zr8x0-aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789",
        "stripwolf://pair?url=https%3A%2F%2Fnas.tail1234.ts.net%2Fcomics&code=q2Zr8x0-aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789_-abcdefghijklmnopqrst",
        // about the longest pairing link (a 512-character URL is refused before)
        "stripwolf://pair?url=" + new string('h', 160) + "&code=" + new string('c', 43),
        new string('x', 300),
        new string('y', 1000),
    ];

    /// <summary>The 15 format bits as stored next to the top left finder pattern, unmasked (ECC level in bits 13-14, mask in 10-12)</summary>
    private static int FormatBits(Func<int, int, bool> dark)
    {
        var bits = 0;
        void Set(int index, bool value) => bits |= value ? 1 << index : 0;
        for (var i = 0; i <= 5; i++)
        {
            Set(i, dark(8, i));
        }
        Set(6, dark(8, 7));
        Set(7, dark(8, 8));
        Set(8, dark(7, 8));
        for (var i = 9; i < 15; i++)
        {
            Set(i, dark(14 - i, 8));
        }
        return bits ^ 0x5412;
    }

    private static (int Version, int Size, Func<int, int, bool> Dark) Reference(string text)
    {
        using var generator = new QRCodeGenerator();
        // the byte overload: always byte mode (the text overload may pick another mode for parts of the text)
        var data = generator.CreateQrCode(System.Text.Encoding.UTF8.GetBytes(text), QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix;
        var size = 17 + 4 * data.Version;
        var quiet = (matrix.Count - size) / 2;
        return (data.Version, size, (x, y) => matrix[y + quiet][x + quiet]);
    }

    private static bool MaskFlips(int mask, int x, int y) => mask switch
    {
        0 => (x + y) % 2 == 0,
        1 => y % 2 == 0,
        2 => x % 3 == 0,
        3 => (x + y) % 3 == 0,
        4 => (x / 3 + y / 2) % 2 == 0,
        5 => x * y % 2 + x * y % 3 == 0,
        6 => (x * y % 2 + x * y % 3) % 2 == 0,
        _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
    };

    [Theory]
    [MemberData(nameof(Texts))]
    public void With_the_same_mask_every_module_matches_the_reference(string text)
    {
        var reference = Reference(text);
        var format = FormatBits(reference.Dark);
        Assert.Equal(0, format >> 13); // level M
        var mask = (format >> 10) & 7;

        var qr = QrCode.Encode(text, mask);
        Assert.Equal(reference.Version, qr.Version);
        Assert.Equal(reference.Size, qr.Size);
        for (var y = 0; y < qr.Size; y++)
        {
            for (var x = 0; x < qr.Size; x++)
            {
                Assert.True(reference.Dark(x, y) == qr[x, y], $"module ({x}, {y}) of version {qr.Version} differs");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void The_chosen_mask_is_declared_in_the_format_bits_and_carries_the_same_data(string text)
    {
        var reference = Reference(text);
        var referenceMask = (FormatBits(reference.Dark) >> 10) & 7;
        var qr = QrCode.Encode(text);

        var format = FormatBits((x, y) => qr[x, y]);
        Assert.Equal(0, format >> 13);
        Assert.Equal(qr.Mask, (format >> 10) & 7);
        // the second copy of the format bits agrees
        var second = 0;
        for (var i = 0; i < 8; i++)
        {
            second |= qr[qr.Size - 1 - i, 8] ? 1 << i : 0;
        }
        for (var i = 8; i < 15; i++)
        {
            second |= qr[8, qr.Size - 15 + i] ? 1 << i : 0;
        }
        Assert.Equal(format, second ^ 0x5412);
        Assert.True(qr[8, qr.Size - 8], "the dark module");

        // unmasked, the data modules are those of the reference
        for (var y = 0; y < qr.Size; y++)
        {
            for (var x = 0; x < qr.Size; x++)
            {
                if (!qr.IsFunction(x, y))
                {
                    Assert.Equal(reference.Dark(x, y) ^ MaskFlips(referenceMask, x, y), qr[x, y] ^ MaskFlips(qr.Mask, x, y));
                }
            }
        }
    }

    [Fact]
    public void Reed_solomon_matches_the_published_example()
    {
        // "HELLO WORLD" as 1-M (alphanumeric), the data and error correction codewords of the worked example in ISO/IEC 18004 tutorials
        byte[] data = [32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236, 17, 236, 17];
        byte[] expected = [196, 35, 39, 119, 235, 215, 231, 226, 93, 23];
        Assert.Equal(expected, QrCode.ReedSolomonRemainder(data, QrCode.ReedSolomonDivisor(10)));
        // GF(256): α^8 = α^4 + α^3 + α^2 + 1 = 29
        Assert.Equal(29, QrCode.GfMultiply(128, 2));
    }

    [Fact]
    public void Capacity_and_rendering()
    {
        // 1-M holds 14 bytes, 10-M 213 bytes (ISO/IEC 18004 table 7)
        Assert.Equal(1, QrCode.Encode(new byte[14]).Version);
        Assert.Equal(2, QrCode.Encode(new byte[15]).Version);
        Assert.Equal(10, QrCode.Encode(new byte[213]).Version);
        Assert.Equal(11, QrCode.Encode(new byte[214]).Version);
        Assert.Equal(40, QrCode.Encode(new byte[2331]).Version);
        Assert.Throws<ArgumentException>(() => QrCode.Encode(new byte[2332]));

        var qr = QrCode.Encode("stripwolf");
        var path = qr.ToSvgPath();
        // the top left finder starts at the quiet zone (4 modules) with a run of 7 dark modules
        Assert.StartsWith("M4,4h7v1h-7z", path, StringComparison.Ordinal);
        Assert.DoesNotContain(" ", path, StringComparison.Ordinal);
    }
}
