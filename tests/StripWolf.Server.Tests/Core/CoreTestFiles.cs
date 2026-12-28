using System.IO.Compression;
using System.Runtime.CompilerServices;
using SharpCompress.Common;
using SharpCompress.Writers.Tar;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace StripWolf.Server.Tests.Core;

/// <summary>A temporary folder, deleted on dispose.</summary>
public sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "swcore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string relative) => System.IO.Path.Combine(Path, relative);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>Builds test images and archives on the fly, and locates the checked-in fixtures.</summary>
public static class CoreTestFiles
{
    public static string Fixture(string name, [CallerFilePath] string callerFile = "") =>
        Path.Combine(Path.GetDirectoryName(callerFile)!, "Fixtures", name);

    public static byte[] Jpeg(int width, int height, Rgba32? color = null)
    {
        using var image = new Image<Rgba32>(width, height, color ?? new Rgba32(200, 60, 40));
        using var stream = new MemoryStream();
        image.Save(stream, new JpegEncoder { Quality = 75 });
        return stream.ToArray();
    }

    /// <summary>A JPEG like a scan stored with far too many bytes: soft colours with the grain of paper at quality 100, colour planes in full size</summary>
    public static byte[] OversizedJpeg(int width, int height, int seed = 1)
    {
        var random = new Random(seed);
        using var image = new Image<Rgb24>(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var grain = random.Next(-4, 5);
                image[x, y] = new Rgb24((byte)(60 + (x * 120 / width) + grain), (byte)(80 + (y * 120 / height) + grain), (byte)(140 + grain));
            }
        }
        using var stream = new MemoryStream();
        image.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 100, ColorType = SixLabors.ImageSharp.Formats.Jpeg.JpegColorType.YCbCrRatio444 });
        return stream.ToArray();
    }

    /// <summary>
    /// A page of a digital manga: an 8-bit grey PNG that is almost only black and white dots and lines, with a little noise. With
    /// <paramref name="shaded"/> one part of it is a soft shade instead, with <paramref name="accent"/> one has a colour.
    /// </summary>
    public static byte[] MangaPng(int width, int height, bool shaded = false, bool accent = false)
    {
        var random = new Random(7);
        byte Grey(int x, int y)
        {
            if (shaded && x < width / 2 && y < height / 2)
            {
                return (byte)(40 + (x * 300 / width) + (y * 60 / height));
            }
            var dot = ((x % 16) - 8) * ((x % 16) - 8) + ((y % 16) - 8) * ((y % 16) - 8) < 8 + (40 * y / height);
            return (byte)(dot ? random.Next(0, 6) : 255 - random.Next(0, 6));
        }
        using var stream = new MemoryStream();
        using var image = new Image<Rgb24>(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var grey = Grey(x, y);
                image[x, y] = accent && x < 200 && y < 200 ? new Rgb24(220, 20, 20) : new Rgb24(grey, grey, grey);
            }
        }
        image.Save(stream, new PngEncoder { ColorType = accent ? PngColorType.Rgb : PngColorType.Grayscale, BitDepth = PngBitDepth.Bit8 });
        return stream.ToArray();
    }

    public static byte[] Png(int width, int height, Rgba32? color = null)
    {
        using var image = new Image<Rgba32>(width, height, color ?? new Rgba32(40, 60, 200, 128));
        using var stream = new MemoryStream();
        image.Save(stream, new PngEncoder());
        return stream.ToArray();
    }

    /// <summary>A PNG header claiming the given size (no valid pixel data): enough for Identify, a bomb for a decoder.</summary>
    public static byte[] PngHeaderOnly(int width, int height)
    {
        var png = Png(1, 1);
        // IHDR width/height are big-endian at offsets 16 and 20; the CRC is wrong afterwards, which Identify tolerates or not:
        // recompute it to be safe
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        var crc = System.IO.Hashing.Crc32.HashToUInt32(png.AsSpan(12, 17));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), crc);
        return png;
    }

    public static void WriteZip(string path, IEnumerable<(string Name, byte[] Data)> entries, CompressionLevel level = CompressionLevel.Fastest)
    {
        using var file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            var entry = zip.CreateEntry(name, level);
            using var stream = entry.Open();
            stream.Write(data);
        }
    }

    /// <summary>
    /// A RAR 5 archive with stored entries. The bytes of <paramref name="damaged"/> have their last one changed after the checksum was
    /// taken: the start of the entry is fine, and reading it to its end fails.
    /// </summary>
    public static void WriteRar(string path, IEnumerable<(string Name, byte[] Data)> entries, string? damaged = null)
    {
        using var file = File.Create(path);
        file.Write([0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00]);
        Header([1, 0, 0]);
        foreach (var (name, data) in entries)
        {
            var nameBytes = System.Text.Encoding.UTF8.GetBytes(name);
            // file header with data, its checksum present, stored, made on Unix
            Header([2, 2, .. Number(data.Length), 4, .. Number(data.Length), 0, .. System.IO.Hashing.Crc32.Hash(data), 0, 1, .. Number(nameBytes.Length), .. nameBytes]);
            var stored = data.ToArray();
            if (name == damaged)
            {
                stored[^1] ^= 0xFF;
            }
            file.Write(stored);
        }
        Header([5, 0, 0]);

        void Header(byte[] fields)
        {
            byte[] header = [.. Number(fields.Length), .. fields];
            file.Write(System.IO.Hashing.Crc32.Hash(header));
            file.Write(header);
        }

        static byte[] Number(int value)
        {
            var bytes = new List<byte>();
            for (; value >= 0x80; value >>= 7)
            {
                bytes.Add((byte)(value | 0x80));
            }
            bytes.Add((byte)value);
            return [.. bytes];
        }
    }

    public static void WriteTar(string path, IEnumerable<(string Name, byte[] Data)> entries)
    {
        using var file = File.Create(path);
        using var writer = new TarWriter(file, new TarWriterOptions(CompressionType.None, true));
        foreach (var (name, data) in entries)
        {
            using var stream = new MemoryStream(data);
            writer.Write(name, stream, new DateTime(2024, 5, 17, 12, 0, 0, DateTimeKind.Utc));
        }
    }

    public const string ComicInfoXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <ComicInfo xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <Title>The Wolf Strip</Title><Series>StripWolf Test Series</Series><Number>7</Number>
          <Count>12</Count>
          <Volume>2</Volume>
          <Summary>A synthetic comic.</Summary>
          <Year>2024</Year>
          <Month>5</Month>
          <Day>17</Day>
          <Writer>Alice Writer, Bob Writer, alice writer</Writer>
          <Penciller>Bob Penciller</Penciller>
          <Publisher>Dapplo Test Press</Publisher>
          <UnknownElement><Nested>ignored</Nested></UnknownElement>
          <Genre>Action, Comedy ,, action</Genre>
          <PageCount>4</PageCount>
          <LanguageISO>en</LanguageISO>
          <Manga>YesAndRightToLeft</Manga>
          <AgeRating>MA 15+</AgeRating>
          <CommunityRating>4.5</CommunityRating>
          <GTIN>9781234567897</GTIN>
          <Pages>
            <Page Image="0" Type="FrontCover" ImageWidth="300" ImageHeight="450" />
            <Page Image="2" DoublePage="True" ImageWidth="600" ImageHeight="450" ImageSize="1234" Bookmark="Middle" />
          </Pages>
        </ComicInfo>
        """;

    /// <summary>A CBZ like StripWolf's fixture: scrambled physical order, junk and a ComicInfo.xml in a sub folder.</summary>
    public static void WriteSampleCbz(string path) => WriteZip(path,
    [
        ("page10.jpg", Jpeg(30, 45)),
        ("Thumbs.db", "not a thumbs.db"u8.ToArray()),
        ("meta/ComicInfo.xml", System.Text.Encoding.UTF8.GetBytes(ComicInfoXml)),
        ("page2.png", Png(30, 45)),
        ("page1.jpg", Jpeg(30, 45)),
        ("page3-4.jpg", Jpeg(60, 45)),
        ("notes.txt", "notes"u8.ToArray()),
        ("__MACOSX/._page1.jpg", [0x00, 0x05, 0x16, 0x07, 1, 2, 3]),
        (".hidden.jpg", Jpeg(10, 10)),
        ("folder/", []),
    ]);
}
