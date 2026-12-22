using System.Reflection;

namespace StripWolf.Server.Tests;

/// <summary>
/// Guards the hexagon (docs/architecture.md): the domain depends on nothing, the application only on the domain,
/// adapters depend inwards and never on each other; the two HTTP adapters share only the Web adapter.
/// </summary>
public class ArchitectureTests
{
    private const string Domain = "StripWolf.Server.Domain";
    private const string Application = "StripWolf.Server.Application";
    private const string Contracts = "StripWolf.Server.Contracts";
    private const string AdminContracts = "StripWolf.Server.Contracts.Admin";
    private const string Web = "StripWolf.Server.Web";

    // The comic file formats shared with the StripWolf app (NuGet package Dapplo.StripWolf.Formats): a dependency-free kernel that
    // every server layer may use; left out of OursIn so the rules below are about the hexagon itself
    private const string Formats = "StripWolf.Formats";

    // The archive readers shared with the StripWolf app (NuGet package Dapplo.StripWolf.Archives): the formats plus SharpCompress, used
    // only by the Files adapter; the core sees archives through the formats' StripWolf.Formats.Archives types
    private const string Archives = "StripWolf.Archives";

    // The barcode reader shared with the StripWolf app (NuGet package Dapplo.StripWolf.Barcodes): only the formats, used only by
    // the Imaging adapter; the core sees barcodes through the formats' LuminanceImage and BarcodeResult
    private const string Barcodes = "StripWolf.Barcodes";

    // The online catalogues shared with the StripWolf app (NuGet package Dapplo.StripWolf.Catalogues): only the formats, used only by
    // the Catalogues adapter; the core sees them through the formats' IBookCatalogues
    private const string Catalogues = "StripWolf.Catalogues";

    // The text recognition shared with the StripWolf desktop app (NuGet package Dapplo.StripWolf.Ocr): the formats and the managed
    // part of ONNX Runtime, used only by the Ocr adapter and the host's self-check; the core sees it as ITextReader (Formats)
    private const string Ocr = "StripWolf.Ocr";

    // The helper's half of docs/helpers.md and the searches of a book, shared with the StripWolf desktop app (NuGet package
    // Dapplo.StripWolf.Helpers): only the formats. The core uses its searches and its messages; what it needs of a program are ports
    private const string Helpers = "StripWolf.Helpers";

    // Everything this repository builds, apart from the host (the composition root) and the dev-only Aspire projects
    private static readonly string[] Ours =
    [
        Domain, Application, Contracts, AdminContracts, Web, "StripWolf.Server.Persistence", "StripWolf.Server.Files", "StripWolf.Server.Imaging",
        "StripWolf.Server.Ocr", "StripWolf.Server.Catalogues", "StripWolf.Server.Remotes", "StripWolf.Server.Releases", "StripWolf.Server.KomgaApi", "StripWolf.Server.StripWolfApi",
        "StripWolf.Server.Client", "StripWolf.Server.ServiceDefaults", "StripWolf.Server",
    ];

    [Fact]
    public void Domain_depends_only_on_the_bcl_and_the_formats() =>
        Assert.Equal([Formats], NonBcl(Domain));

    [Fact]
    public void Formats_depend_on_nothing() =>
        Assert.Empty(NonBcl(Formats));

    [Fact]
    public void Archives_depend_only_on_the_formats_and_sharpcompress() =>
        Assert.Equal(["SharpCompress", Formats], NonBcl(Archives));

    [Fact]
    public void Barcodes_depend_only_on_the_formats() =>
        Assert.Equal([Formats], NonBcl(Barcodes));

    // nothing but .NET itself: a logging or HTTP library would come along into the app
    [Fact]
    public void Catalogues_depend_only_on_the_formats() =>
        Assert.Equal([Formats], Load(Catalogues).GetReferencedAssemblies().Select(a => a.Name!).Where(n => !n.StartsWith("System.") && n != "netstandard"));

    [Fact]
    public void Helpers_depend_only_on_the_formats() =>
        Assert.Equal([Formats], Load(Helpers).GetReferencedAssemblies().Select(a => a.Name!).Where(n => !n.StartsWith("System.") && n != "netstandard"));

    [Fact]
    public void Ocr_depends_only_on_the_formats_beside_onnx_runtime() =>
        Assert.Equal([Formats], NonBcl(Ocr));

    // the app downloads ONNX Runtime's native library only when its user switches the text recognition on: the package must not bring it
    [Fact]
    public void The_ocr_package_does_not_bring_the_native_library()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "StripWolf.Server.slnx")))
        {
            folder = folder.Parent;
        }
        var project = File.ReadAllText(Path.Combine(folder!.FullName, "src", "StripWolf.Ocr", "StripWolf.Ocr.csproj"));
        Assert.Contains("\"Microsoft.ML.OnnxRuntime.Managed\"", project);
        Assert.DoesNotContain("\"Microsoft.ML.OnnxRuntime\"", project);
    }

    [Theory]
    [InlineData(Domain)]
    [InlineData(Application)]
    [InlineData(Web)]
    [InlineData("StripWolf.Server.Imaging")]
    [InlineData("StripWolf.Server.Client")]
    public void Only_the_ocr_adapter_uses_the_text_recognition(string assembly) =>
        Assert.DoesNotContain(Ocr, Load(assembly).GetReferencedAssemblies().Select(a => a.Name));

    [Theory]
    [InlineData(Domain)]
    [InlineData(Application)]
    [InlineData(Web)]
    [InlineData("StripWolf.Server.StripWolfApi")]
    [InlineData("StripWolf.Server.Client")]
    public void Only_the_catalogues_adapter_uses_the_catalogue_client(string assembly) =>
        Assert.DoesNotContain(Catalogues, Load(assembly).GetReferencedAssemblies().Select(a => a.Name));

    [Theory]
    [InlineData(Domain)]
    [InlineData(Application)]
    [InlineData(Web)]
    [InlineData("StripWolf.Server.Files")]
    [InlineData("StripWolf.Server.Ocr")]
    public void Only_the_imaging_adapter_uses_the_barcode_reader(string assembly) =>
        Assert.DoesNotContain(Barcodes, Load(assembly).GetReferencedAssemblies().Select(a => a.Name));

    [Theory]
    [InlineData(Domain)]
    [InlineData(Application)]
    [InlineData(Web)]
    public void Only_the_files_adapter_uses_the_archive_readers(string assembly) =>
        Assert.DoesNotContain(Archives, Load(assembly).GetReferencedAssemblies().Select(a => a.Name));

    [Theory]
    [InlineData(Contracts)]
    [InlineData(AdminContracts)]
    public void The_wire_contracts_do_not_use_the_formats(string assembly) =>
        Assert.DoesNotContain(Formats, Load(assembly).GetReferencedAssemblies().Select(a => a.Name));

    // the browser client shares display rules with the StripWolf app through the formats (BookCovers), never the archive or
    // barcode readers
    [Theory]
    [InlineData(Archives)]
    [InlineData(Barcodes)]
    public void The_browser_client_uses_no_reader_package(string package) =>
        Assert.DoesNotContain(package, Load("StripWolf.Server.Client").GetReferencedAssemblies().Select(a => a.Name));

    [Fact]
    public void Application_depends_only_on_the_domain_the_shared_searches_and_the_bcl() =>
        Assert.Equal([Domain], NonBcl(Application).Where(name => name != "System.IO.Hashing" && name != Formats && name != Helpers));

    [Fact]
    public void Contracts_depend_on_nothing() =>
        Assert.Empty(NonBcl(Contracts));

    // the admin contracts are not in the NuGet package; their answers embed the client contracts' books and series
    [Fact]
    public void Admin_contracts_depend_only_on_the_contracts() =>
        Assert.Equal([Contracts], NonBcl(AdminContracts));

    [Theory]
    [InlineData("StripWolf.Server.Persistence")]
    [InlineData("StripWolf.Server.Files")]
    [InlineData("StripWolf.Server.Imaging")]
    [InlineData("StripWolf.Server.Ocr")]
    [InlineData("StripWolf.Server.Catalogues")]
    [InlineData("StripWolf.Server.Remotes")]
    [InlineData("StripWolf.Server.Releases")]
    [InlineData(Web)]
    public void Driven_adapters_know_only_the_core(string adapter)
    {
        Assert.Contains(Application, OursIn(adapter));
        Assert.Empty(OursIn(adapter).Except([Application, Domain]));
    }

    [Fact]
    public void Komga_api_knows_only_the_core_and_the_web_adapter() =>
        Assert.Equal([Application, Domain, Web], OursIn("StripWolf.Server.KomgaApi"));

    [Fact]
    public void StripWolf_api_knows_only_the_core_its_contracts_and_the_web_adapter() =>
        Assert.Equal([Application, Contracts, AdminContracts, Domain, Web], OursIn("StripWolf.Server.StripWolfApi"));

    [Fact]
    public void Browser_client_knows_only_the_contracts() =>
        Assert.Equal([Contracts, AdminContracts], OursIn("StripWolf.Server.Client"));

    [Theory]
    [InlineData(Formats)]
    [InlineData(Domain)]
    [InlineData(Application)]
    public void Core_uses_no_web_or_database_framework(string assembly) =>
        Assert.DoesNotContain(Load(assembly).GetReferencedAssemblies(), reference =>
            reference.Name!.StartsWith("Microsoft.AspNetCore") || reference.Name.StartsWith("Microsoft.Data.Sqlite")
            || reference.Name.StartsWith("SixLabors") || reference.Name.StartsWith("SharpCompress"));

    private static Assembly Load(string name) => Assembly.Load(new AssemblyName(name));

    private static List<string> OursIn(string assembly) =>
        Load(assembly).GetReferencedAssemblies().Select(a => a.Name!).Where(Ours.Contains).Order().ToList();

    // Everything that is not part of .NET itself
    private static List<string> NonBcl(string assembly) =>
        Load(assembly).GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(n => n != "netstandard" && !n.StartsWith("System") && !n.StartsWith("Microsoft.") || n.StartsWith("Microsoft.AspNetCore") || n.StartsWith("Microsoft.Data"))
            .Order()
            .ToList();
}
