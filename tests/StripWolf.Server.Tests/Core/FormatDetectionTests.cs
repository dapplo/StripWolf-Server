using System.Text;
using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Formats;

namespace StripWolf.Server.Tests.Core;

public class FormatDetectionTests
{
    [Theory]
    [InlineData("comic.cbr", BookFormat.Cbr, BookFormats.Rar5MediaType)]
    [InlineData("comic_solid.cbr", BookFormat.Cbr, BookFormats.Rar5MediaType)]
    [InlineData("rar4.rar", BookFormat.Cbr, BookFormats.Rar4MediaType)]
    [InlineData("comic.cb7", BookFormat.Cb7, BookFormats.SevenZipMediaType)]
    public void Detects_fixtures_by_magic_bytes(string fixture, BookFormat format, string mediaType)
    {
        var detected = BookFormatDetector.Detect(CoreTestFiles.Fixture(fixture));

        Assert.Equal(new DetectedBookFormat(format, mediaType), detected);
    }

    [Fact]
    public void Detection_ignores_a_misleading_extension()
    {
        using var temp = new TempFolder();
        var path = temp.File("actually-a-zip.cbr");
        CoreTestFiles.WriteZip(path, [("p.jpg", CoreTestFiles.Jpeg(4, 4))]);
        var tar = temp.File("actually-a-tar.cbz");
        CoreTestFiles.WriteTar(tar, [("p.jpg", CoreTestFiles.Jpeg(4, 4))]);

        Assert.Equal(BookFormat.Cbz, BookFormatDetector.Detect(path)?.Format);
        Assert.Equal(new DetectedBookFormat(BookFormat.Cbt, "application/x-tar"), BookFormatDetector.Detect(tar));
    }

    [Fact]
    public void Detects_handcrafted_headers()
    {
        Assert.Equal(BookFormats.Rar4MediaType, BookFormatDetector.Detect("Rar!\x1A\x07\x00\xCF"u8)?.MediaType);
        Assert.Equal(BookFormats.Rar5MediaType, BookFormatDetector.Detect("Rar!\x1A\x07\x01\x00"u8)?.MediaType);
        Assert.Equal(BookFormat.Cb7, BookFormatDetector.Detect([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0x00, 0x04])?.Format);
        Assert.Equal(BookFormat.Pdf, BookFormatDetector.Detect("%PDF-1.7\n"u8)?.Format);
        Assert.Equal(BookFormat.Cbz, BookFormatDetector.Detect("PK\x05\x06"u8)?.Format);
        Assert.Null(BookFormatDetector.Detect("GIF89a"u8));
        Assert.Null(BookFormatDetector.Detect([]));
    }

    [Fact]
    public void Detects_epub_by_its_mimetype_entry()
    {
        using var temp = new TempFolder();
        var path = temp.File("book.bin");
        CoreTestFiles.WriteZip(path, [("mimetype", Encoding.ASCII.GetBytes("application/epub+zip")), ("META-INF/container.xml", [])],
            System.IO.Compression.CompressionLevel.NoCompression);

        Assert.Equal(new DetectedBookFormat(BookFormat.Epub, "application/epub+zip"), BookFormatDetector.Detect(path));
    }

    [Fact]
    public void Old_tar_without_magic_needs_a_valid_checksum()
    {
        var header = new byte[512];
        Encoding.ASCII.GetBytes("page1.jpg").CopyTo(header, 0);
        Encoding.ASCII.GetBytes("0000644\0").CopyTo(header, 100);
        Encoding.ASCII.GetBytes("00000000012\0").CopyTo(header, 124);
        header[156] = (byte)'0';
        var sum = 0;
        for (var i = 0; i < 512; i++)
        {
            sum += i is >= 148 and < 156 ? ' ' : header[i];
        }

        Encoding.ASCII.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ").CopyTo(header, 148);

        Assert.Equal(BookFormat.Cbt, BookFormatDetector.Detect(header)?.Format);
        header[0] = (byte)'q';
        Assert.Null(BookFormatDetector.Detect(header));
        Assert.Null(BookFormatDetector.Detect(new byte[512]));
    }

    [Fact]
    public void Book_extensions_and_media_types()
    {
        foreach (var name in new[] { "a.cbz", "a.ZIP", "a.cbr", "a.rar", "a.cb7", "a.7z", "a.cbt", "a.tar", "a.pdf", "a.epub" })
        {
            Assert.True(BookFormats.IsBookFile(name), name);
        }

        Assert.False(BookFormats.IsBookFile("a.jpg"));
        Assert.False(BookFormats.IsBookFile("cbz"));
        Assert.Equal(BookFormat.Cbr, BookFormats.FromMediaType("application/x-rar-compressed; version=5"));
        Assert.Equal("application/x-rar-compressed", BookFormats.GetMediaType(BookFormat.Cbr));
    }

    [Fact]
    public void Sniffs_page_media_types()
    {
        Assert.Equal("image/jpeg", PageMediaTypes.Sniff(CoreTestFiles.Jpeg(2, 2)));
        Assert.Equal("image/png", PageMediaTypes.Sniff(CoreTestFiles.Png(2, 2)));
        Assert.Equal("image/jxl", PageMediaTypes.Sniff([0xFF, 0x0A, 0x01]));
        Assert.Equal("image/avif", PageMediaTypes.Sniff([0, 0, 0, 0x1C, .. "ftypavif"u8, 0, 0, 0, 0, .. "avifmif1miaf"u8]));
        Assert.Null(PageMediaTypes.Sniff("hello world"u8));
        Assert.Equal("image/tiff", PageMediaTypes.FromFileName("x/Y.TIF"));
        Assert.True(PageMediaTypes.IsImageFileName("a.jxl"));
        Assert.False(PageMediaTypes.IsImageFileName("ComicInfo.xml"));
    }
}
