using System.IO.Compression;
using StripWolf.Archives;
using StripWolf.Formats.Panels;
using StripWolf.Server.Files.Archives;

namespace StripWolf.Server.Tests.Core;

/// <summary>The note in a stored CBZ of the file it was made from, and the names a stored CBZ can have</summary>
public sealed class CbzOriginalMarkTests
{
    [Fact]
    public void The_mark_is_read_back_replaced_and_kept_when_panels_are_written()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var cbz = Path.Combine(folder, "a.cbz");
            CoreTestFiles.WriteZip(cbz, [("01.jpg", CoreTestFiles.Jpeg(100, 200))]);
            Assert.Null(CbzOriginalMark.Read(cbz));
            CbzOriginalMark.Write(cbz, "A much longer name than the next one.pdf");
            CbzOriginalMark.Write(cbz, "Ibériër 1.pdf");
            Assert.Equal("Ibériër 1.pdf", CbzOriginalMark.Read(cbz));
            using (var zip = ZipFile.OpenRead(cbz))
            {
                Assert.Equal("StripWolf-Original: Ibériër 1.pdf", zip.Comment);
                Assert.Single(zip.Entries);
            }

            var copy = Path.Combine(folder, "b.cbz");
            using (var output = File.Create(copy))
            {
                CbzPanelWriter.Write(cbz, [new PanelFilePage("01.jpg", [new Panel(0.1, 0.1, 0.5, 0.5)])], output, cancellationToken: TestContext.Current.CancellationToken);
            }
            Assert.Equal("Ibériër 1.pdf", CbzOriginalMark.Read(copy));

            File.WriteAllText(cbz, "no zip");
            Assert.Null(CbzOriginalMark.Read(cbz));
            Assert.Throws<InvalidDataException>(() => CbzOriginalMark.Write(cbz, "x.pdf"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("Saga 1.pdf", "Saga 1.cbz", "Saga 1.pdf.cbz", "Saga 1.pdf (2).cbz")]
    [InlineData("Saga Vol. 1.CBR", "Saga Vol. 1.cbz", "Saga Vol. 1.CBR.cbz", "Saga Vol. 1.CBR (2).cbz")]
    public void The_plain_name_comes_first(string original, params string[] expected) =>
        Assert.Equal(expected, ConversionService.StoredNames(original).Take(3));
}
