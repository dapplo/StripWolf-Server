using Microsoft.Extensions.Configuration;
using StripWolf.Server.Configuration;

namespace StripWolf.Server.Tests.Server;

/// <summary>The default listening address applies only when nothing else names one (Program.cs)</summary>
public class ListenAddressTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    [Fact]
    public void Nothing_configured_means_the_default()
    {
        Assert.True(ListenAddress.IsUnset(Config()));
        Assert.True(ListenAddress.IsUnset(Config(("urls", " "), ("Kestrel:Limits:MaxRequestBodySize", "10"))));
        Assert.Equal("http://*:25600", ListenAddress.Default);
    }

    [Theory]
    [InlineData("urls", "http://localhost:25600")]
    [InlineData("http_ports", "25600")]
    [InlineData("https_ports", "443")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://localhost:8080")]
    public void Any_configured_address_wins(string key, string value) =>
        Assert.False(ListenAddress.IsUnset(Config((key, value))));
}
