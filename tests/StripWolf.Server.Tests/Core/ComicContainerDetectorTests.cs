using StripWolf.Formats.Containers;

namespace StripWolf.Server.Tests.Core;

/// <summary>The shared detection in the Formats package (the server's mapping is tested in <see cref="FormatDetectionTests"/>).</summary>
public class ComicContainerDetectorTests
{
    [Fact]
    public void A_cbr_that_is_a_zip_is_a_zip()
    {
        using var temp = new TempFolder();
        var path = temp.File("De Avonturen Van Urbanus - 197.cbr");
        CoreTestFiles.WriteZip(path, [("p.jpg", CoreTestFiles.Jpeg(4, 4))]);

        Assert.Equal(new DetectedContainer(ComicContainer.Zip), ComicContainerDetector.Detect(path));
    }

    [Fact]
    public void Tells_the_rar_version()
    {
        Assert.Equal(new DetectedContainer(ComicContainer.Rar, 4), ComicContainerDetector.Detect("Rar!\x1A\x07\x00\xCF"u8));
        Assert.Equal(new DetectedContainer(ComicContainer.Rar, 5), ComicContainerDetector.Detect("Rar!\x1A\x07\x01\x00"u8));
        Assert.Equal(new DetectedContainer(ComicContainer.Rar), ComicContainerDetector.Detect("Rar!\x1A\x07\x02"u8));
    }

    [Fact]
    public void Puts_a_seekable_stream_back()
    {
        using var stream = new MemoryStream([0xFF, .. "%PDF-1.7\n"u8.ToArray(), .. new byte[2000]]);
        stream.Position = 1;

        Assert.Equal(ComicContainer.Pdf, ComicContainerDetector.Detect(stream)?.Container);
        Assert.Equal(1, stream.Position);
    }

    [Fact]
    public void Unknown_content_is_null()
    {
        Assert.Null(ComicContainerDetector.Detect("GIF89a"u8));
        Assert.Null(ComicContainerDetector.Detect(new MemoryStream()));
    }
}
