using System.Text.Json;
using StripWolf.Server.Domain.Formats;

namespace StripWolf.Server.Tests.Core;

/// <summary>What helpers and servers of different releases rely on (<see cref="HelperProtocol"/>)</summary>
public class HelperProtocolTests
{
    private static readonly HelperVersions Server = new(1, 5, 7, 3, 2);

    [Theory]
    [InlineData(1, 5, 7, 3, 2, HelperFit.Same)]
    [InlineData(1, 4, 7, 3, 2, HelperFit.HelperOlder)]
    [InlineData(1, 5, 7, 2, 2, HelperFit.HelperOlder)]
    [InlineData(2, 5, 7, 3, 2, HelperFit.ServerOlder)]
    [InlineData(1, 5, 7, 3, 3, HelperFit.ServerOlder)]
    // each older in something: the helper first
    [InlineData(1, 6, 6, 3, 2, HelperFit.HelperOlder)]
    public void The_older_of_the_two_is_named(int protocol, int barcode, int text, int textRead, int textPage, HelperFit fit) =>
        Assert.Equal(fit, new HelperVersions(protocol, barcode, text, textRead, textPage).Fits(Server));

    // a changed name would cut off every helper of another release: that takes a new HelperProtocol.Version
    [Fact]
    public void The_messages_keep_their_names()
    {
        var modified = new DateTime(2026, 12, 22, 18, 0, 0, DateTimeKind.Utc);
        var book = new HelperBook("b", "l", true, true, new HelperFile("/comics/a.cbr", 10, modified), null, "application/zip", false,
            [new HelperBookPage(1, "01.jpg", "image/jpeg", 800, 1200, 9, "FrontCover", Crc32: 7)], [new KeptPageValue(2, 3, ["text"])], 4, false);
        Assert.Equal("""
            {"versions":{"protocol":1,"barcode":5,"text":7,"textRead":3,"textPage":2},"program":"1.0","books":[{"id":"b","libraryId":"l","barcode":true,"text":true,"file":{"path":"/comics/a.cbr","size":10,"modified":"2026-12-22T18:00:00Z"},"mediaType":"application/zip","solid":false,"pages":[{"number":1,"fileName":"01.jpg","mediaType":"image/jpeg","width":800,"height":1200,"fileSize":9,"pageType":"FrontCover","doublePage":false,"skip":false,"crc32":7}],"kept":[{"page":2,"version":3,"lines":["text"]}],"unreadBarcodePage":4,"hasBarcode":false}],"libraries":[{"id":"l","finds":[{"page":2,"pageCount":48,"count":3}],"knownUpcs":["759606047000"],"maxTextPages":3,"detectionSide":1280}],"taken":["c"],"waitSeconds":5,"waiting":[{"id":"l","name":"Comics","barcodes":1,"texts":2}],"paused":false,"converting":false}
            """,
            JsonSerializer.Serialize(new HelperWorkAnswer(null, Server, "1.0", [book], [new HelperLibrary("l", [new HelperFind(2, 48, 3)], ["759606047000"], 3, 1280)], ["c"], 5,
                [new HelperWaiting("l", "Comics", 1, 2)]), HelperJsonContext.Default.HelperWorkAnswer));
        Assert.Equal("""
            {"versions":{"protocol":1,"barcode":5,"text":7,"textRead":3,"textPage":2},"program":"1.0","canReadText":true,"wanted":2,"holding":["b"],"libraries":["l"],"results":[{"bookId":"b","barcode":{"version":5,"result":"FOUND","code":"9783161484100","page":1},"unreadBarcodePage":4,"text":{"version":7,"result":"NONE","pages":1,"seconds":0.5,"readPages":[2]},"unreadable":false}]}
            """,
            JsonSerializer.Serialize(new HelperWorkRequest(Server, "1.0", true, 2, ["b"], ["l"],
                [new HelperResult("b", new BarcodeValue(5, "FOUND", "9783161484100", 1), 4, new OcrValue(7, "NONE", null, null, null, null, 1, 0.5, null, null, [2], null, null))]),
                HelperJsonContext.Default.HelperWorkRequest));
    }

    [Fact]
    public void A_book_read_from_its_start_is_the_same_for_helper_and_server()
    {
        foreach (var format in Enum.GetValues<BookFormat>())
        {
            foreach (var version in new int?[] { null, 4, 5 })
            {
                foreach (var solid in new[] { false, true })
                {
                    var type = BookFormats.GetMediaType(format, version);
                    var info = new BookFileInfo("b", "", "l", "", "", 1, default, "", "READY", type, 1, false, Solid: solid);
                    var book = new HelperBook("b", "l", true, true, new HelperFile("", 1, default), null, type, solid, [], null, null, false);
                    Assert.True(ConvertibleBooks.IsSequential(info) == book.IsSequential, $"{type} {solid}");
                }
            }
        }
    }
}
