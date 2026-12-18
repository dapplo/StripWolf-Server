using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Tests.Client;

/// <summary>The covers on the Import page (<see cref="ImportCover"/>)</summary>
public class ImportCoverTests
{
    private static readonly DateTime Changed = new(2026, 12, 18, 16, 28, 57, DateTimeKind.Utc);

    private static ImportItemDto Item(string state, string format = "CBZ", string? bookId = null, bool converted = false, int pages = 49) =>
        new(127, "lib", "Yoko Tsuno/Yoko Tsuno - 32.cbz", 1000, Changed, "hash", format, pages, state, null, null, [], null, null, false,
            bookId, bookId is null ? null : "/library/Yoko Tsuno/Yoko Tsuno 32.cbz", true, bookId is null ? null : Changed, Changed, Changed)
        {
            Converted = converted,
        };

    [Fact]
    public void A_placed_file_shows_the_cover_of_its_book()
    {
        Assert.Equal($"api/stripwolf/v1/books/0SJQ5AD9CV5PF/thumbnail?v={Changed.Ticks}", ImportCover.Url(Item(ImportStates.Placed, bookId: "0SJQ5AD9CV5PF")));
        // a PDF converted to CBZ, or a solid archive: the book has a cover even though the import folder's file had none
        Assert.NotNull(ImportCover.Url(Item(ImportStates.Placed, "PDF", bookId: "0SJQ5AD9CV5PF", converted: true)));
        Assert.NotNull(ImportCover.Url(Item(ImportStates.Placed, "PDF", bookId: "0SJQ5AD9CV5PF")));
    }

    [Fact]
    public void A_placed_file_without_a_book_and_a_discarded_file_show_none()
    {
        Assert.Null(ImportCover.Url(Item(ImportStates.Placed)));
        Assert.Null(ImportCover.Url(Item(ImportStates.Discarded)));
    }

    [Fact]
    public void A_file_in_the_import_folder_shows_its_first_page_unless_the_server_cannot_make_one()
    {
        Assert.Equal($"api/stripwolf/v1/admin/imports/127/cover?v={Changed.Ticks}", ImportCover.Url(Item(ImportStates.Waiting)));
        Assert.NotNull(ImportCover.Url(Item(ImportStates.Waiting, "PDF", converted: true)));
        Assert.Null(ImportCover.Url(Item(ImportStates.Waiting, "PDF")));
        Assert.Null(ImportCover.Url(Item(ImportStates.Waiting, "ACBF")));
        Assert.Null(ImportCover.Url(Item(ImportStates.Waiting, pages: 0)));
    }
}
