using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Tests.Client;

/// <summary>The browser's capability checks must match the server's policies (see <c>Composition.Policies</c>)</summary>
public class CapabilitiesTests
{
    [Fact]
    public void Admin_alone_may_administer_upload_and_replace_but_neither_download_nor_read_pages()
    {
        string[] roles = [UserRoles.Admin];
        Assert.True(Capabilities.IsAdmin(roles));
        Assert.True(Capabilities.HasUploadRole(roles));
        Assert.True(Capabilities.CanReplaceBooks(roles));
        Assert.False(Capabilities.CanDownload(roles));
        Assert.False(Capabilities.CanStreamPages(roles));
    }

    [Fact]
    public void Each_role_grants_only_its_own_capability()
    {
        Assert.True(Capabilities.CanDownload([UserRoles.FileDownload]));
        Assert.False(Capabilities.CanStreamPages([UserRoles.FileDownload]));
        Assert.True(Capabilities.CanStreamPages([UserRoles.PageStreaming]));
        Assert.False(Capabilities.CanDownload([UserRoles.PageStreaming]));
        Assert.False(Capabilities.IsAdmin([UserRoles.FileDownload, UserRoles.PageStreaming, UserRoles.Upload, UserRoles.BookReplace]));
    }

    [Fact]
    public void Replacing_needs_upload_and_book_replace()
    {
        Assert.True(Capabilities.HasUploadRole([UserRoles.Upload]));
        Assert.False(Capabilities.CanReplaceBooks([UserRoles.Upload]));
        Assert.False(Capabilities.CanReplaceBooks([UserRoles.BookReplace]));
        Assert.False(Capabilities.HasUploadRole([UserRoles.BookReplace]));
        Assert.True(Capabilities.CanReplaceBooks([UserRoles.Upload, UserRoles.BookReplace]));
    }

    [Fact]
    public void No_user_may_do_nothing()
    {
        Assert.False(Capabilities.IsAdmin(null));
        Assert.False(Capabilities.CanDownload(null));
        Assert.False(Capabilities.CanStreamPages([]));
        Assert.False(Capabilities.HasUploadRole(null));
        Assert.False(Capabilities.CanReplaceBooks([]));
    }
}
