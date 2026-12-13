using System.Text.Json;
using StripWolf.Server.Contracts.Json;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Tests;

/// <summary>
/// The promises of the NuGet package StripWolf.Server.Contracts (docs/packages.md) that the StripWolf app relies on: an app built
/// against an older package reads a newer server's answers (unknown fields ignored), and an older server's answers (fields
/// missing) read with defaults.
/// </summary>
public class ContractsPackageTests
{
    [Fact]
    public void Unknown_fields_of_a_newer_server_are_ignored()
    {
        const string json = """
            {"server":"StripWolf","version":"9.0.0","api":1,"features":["sync"],"somethingNew":{"a":[1,2]},
             "limits":{"syncDefaultLimit":500,"syncMaxLimit":2000,"thumbnailBatchMaxItems":100,"readProgressBatchMaxItems":200,
                       "thumbnailUploadMaxBytes":1048576,"anotherNewLimit":5}}
            """;

        var capabilities = JsonSerializer.Deserialize(json, StripWolfJsonContext.Default.CapabilitiesDto);

        Assert.NotNull(capabilities);
        Assert.Equal("StripWolf", capabilities.Server);
        Assert.Equal(["sync"], capabilities.Features);
        Assert.Equal(2000, capabilities.Limits.SyncMaxLimit);
    }

    [Fact]
    public void Fields_an_older_server_does_not_send_get_their_defaults()
    {
        const string json = """
            {"server":"StripWolf","version":"0.1.0","api":1,"features":[],
             "limits":{"syncDefaultLimit":500,"syncMaxLimit":2000,"thumbnailBatchMaxItems":100,"readProgressBatchMaxItems":200,
                       "thumbnailUploadMaxBytes":1048576}}
            """;

        var capabilities = JsonSerializer.Deserialize(json, StripWolfJsonContext.Default.CapabilitiesDto);

        Assert.NotNull(capabilities);
        Assert.Null(capabilities.Uploads);
        Assert.Null(capabilities.PublicUrl);
    }
}
