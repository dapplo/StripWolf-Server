using StripWolf.Server.Client.Logic;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Client;

/// <summary>The links to the pages where the keys of other services are made</summary>
public class KeyPagesTests
{
    [Fact]
    public void Every_api_key_or_token_setting_links_to_https_pages()
    {
        var keys = ServerSettingDefinitions.All
            .Where(definition => definition.Kind == ServerSettingKind.Secret && !definition.Key.EndsWith("Password", StringComparison.Ordinal))
            .Select(definition => definition.Key).ToList();
        Assert.NotEmpty(keys);
        Assert.All(keys, key =>
        {
            var links = KeyPages.ForSetting(key);
            Assert.NotEmpty(links);
            Assert.All(links, link => Assert.StartsWith("https://", link.Url, StringComparison.Ordinal));
        });
    }

    [Fact]
    public void The_grand_comics_database_password_links_to_making_an_account() =>
        Assert.Equal("https://www.comics.org/accounts/register/", Assert.Single(KeyPages.ForSetting("IsbnLookup:GcdPassword")).Url);

    [Theory]
    [InlineData(RemoteKinds.Komga, "https://komga.example", "https://komga.example/account/api-keys")]
    [InlineData(RemoteKinds.Komga, " http://nas:25600/komga/ ", "http://nas:25600/komga/account/api-keys")]
    [InlineData(RemoteKinds.StripWolf, "https://comics.example/?x=1#y", "https://comics.example/account")]
    [InlineData(RemoteKinds.StripWolf, "https://user:pass@comics.example", "https://comics.example/account")]
    public void A_remote_links_to_its_own_page(string kind, string address, string expected) =>
        Assert.Equal(expected, Assert.Single(KeyPages.ForRemote(kind, address)).Url);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://")]
    [InlineData("comics.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    public void An_address_that_is_not_a_server_has_no_link(string? address) => Assert.Empty(KeyPages.ForRemote(RemoteKinds.Komga, address));
}
