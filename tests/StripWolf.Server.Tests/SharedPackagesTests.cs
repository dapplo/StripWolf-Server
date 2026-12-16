using StripWolf.Archives;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Files.Analysis;
using StripWolf.Server.Files.Hashing;
using StripWolf.Server.Domain.Naming;
using ContractsPairingAddress = StripWolf.Server.Contracts.StripWolf.PairingAddress;

namespace StripWolf.Server.Tests;

/// <summary>
/// The rules the server shares with the StripWolf app through the packages (docs/packages.md): both sides must give the same answer, so
/// these test the package code against what the server itself does
/// </summary>
public class SharedPackagesTests
{
    [Theory]
    [InlineData("001.jpg", true)]
    [InlineData("Chapter 1/001.JPG", true)]
    [InlineData("001.jxl", true)]
    [InlineData("._001.jpg", false)]
    [InlineData("Chapter 1/._001.jpg", false)]
    [InlineData("__MACOSX/Chapter 1/001.jpg", false)]
    [InlineData(".thumbnails/001.jpg", false)]
    [InlineData("ComicInfo.xml", false)]
    [InlineData("001", false)]
    public void Pages_by_name(string name, bool page) => Assert.Equal(page, PageEntries.IsPageByName(name));

    [Theory]
    [InlineData("001", true)]
    [InlineData("scans/001", true)]
    [InlineData("001.jpg", true)]
    [InlineData("readme.txt", false)]
    [InlineData("._001", false)]
    public void Page_candidates_include_names_without_extension(string name, bool candidate) =>
        Assert.Equal(candidate, PageEntries.IsCandidate(name));

    [Fact]
    public void A_candidate_is_a_page_when_its_bytes_are_an_image()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];
        Assert.True(PageEntries.IsPage("001", png));
        Assert.True(PageEntries.IsPage("001.jpg", png));
        Assert.False(PageEntries.IsPage("001.jpg", "not an image"u8));
        Assert.False(PageEntries.IsPage("._001.jpg", png));
    }

    [Fact]
    public void Pages_are_in_natural_order_without_junk() =>
        Assert.Equal(["p2.jpg", "p10.jpg", "x/p1.jpg"],
            PageEntries.PagesByName(["p10.jpg", "ComicInfo.xml", "._p2.jpg", "p2.jpg", "x/p1.jpg", "__MACOSX/p1.jpg"]));

    [Fact]
    public void The_analyzer_uses_the_shared_junk_rule()
    {
        foreach (var name in new[] { "._a.jpg", "a/.b/c.jpg", "__MACOSX/a.jpg", "a.jpg", "a/b.jpg" })
        {
            Assert.Equal(PageEntries.IsJunk(name), BookAnalyzer.IsJunkEntry(name));
        }
    }

    [Theory]
    [InlineData("Asterix: de Galliër?", "Asterix_ de Galliër_")]
    [InlineData("a/b/CON.cbz", "_CON.cbz")]
    [InlineData("  ..name.. ", "name")]
    [InlineData("‮evil", "evil")]
    public void Safe_file_names(string name, string expected) => Assert.Equal(expected, SafeFileNames.Sanitize(name, "book"));

    [Fact]
    public void Safe_file_names_fall_back_and_stay_short()
    {
        Assert.Equal("book", SafeFileNames.Sanitize("...", "book"));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(SafeFileNames.Sanitize(new string('ä', 300), "book")) <= SafeFileNames.MaxUtf8Bytes);
        Assert.Equal(FileNameSanitizer.Sanitize("x:y", "f"), SafeFileNames.Sanitize("x:y", "f"));
    }

    [Fact]
    public async Task The_shared_file_hash_is_the_servers()
    {
        var bytes = "StripWolf"u8.ToArray();
        Assert.Equal(FileHasher.ComputeXxh128(bytes), FileHashes.ComputeXxh128(bytes));
        Assert.Equal(FileHasher.ComputeXxh128(bytes), await FileHashes.ComputeXxh128Async(new MemoryStream(bytes), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_pairing_link_the_server_makes_parses_in_the_package()
    {
        const string code = "q2Zr8x0-aBcDeFgHiJkLmNoPqRsTuVwXyZ012345678";
        Assert.True(PairingLink.TryParse(PairingAddress.Link("https://comics.example.org/sw", code), out var link));
        Assert.Equal(("https://comics.example.org/sw", code), (link.BaseUrl, link.Code));
        Assert.True(PairingCodeRules.TryNormalizeCode(PairingAddress.Display("GVK8Y68R").ToLowerInvariant(), out var shortCode));
        Assert.Equal("GVK8Y68R", shortCode);
        Assert.Equal(PairingAddress.ShortCodeAlphabet, ContractsPairingAddress.ShortCodeAlphabet);
        Assert.Equal(PairingAddress.MaxLength, ContractsPairingAddress.MaxLength);
    }

    [Theory]
    [InlineData("https://comics.example.org", true)]
    [InlineData("https://comics.example.org/a b", false)]
    [InlineData("https://comics.example.org\\x", false)]
    public void Both_pairing_address_copies_agree(string url, bool valid)
    {
        Assert.Equal(valid, PairingAddress.TryNormalize(url, out _, out _));
        Assert.Equal(valid, ContractsPairingAddress.TryNormalize(url, out _, out _));
    }

    [Fact]
    public void Capabilities_helpers_read_missing_lists_and_limits()
    {
        var capabilities = new CapabilitiesDto(StripWolfCapabilities.ServerName, "1", 1, null!, null!);
        Assert.True(capabilities.IsStripWolf());
        Assert.False(capabilities.HasFeature(StripWolfFeatures.Sync));
        Assert.Equal(StripWolfCapabilities.DefaultThumbnailBatchMaxItems, capabilities.ThumbnailBatchMaxItems());
        var limited = capabilities with { Limits = new CapabilitiesLimitsDto(500, 2000, 20, 5000, 1) };
        Assert.Equal(20, limited.ThumbnailBatchMaxItems());
        Assert.Equal(StripWolfCapabilities.DefaultReadProgressBatchMaxItems, limited.ReadProgressBatchMaxItems());
    }
}
