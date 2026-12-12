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
    private const string Web = "StripWolf.Server.Web";

    // Everything this repository builds, apart from the host (the composition root) and the dev-only Aspire projects
    private static readonly string[] Ours =
    [
        Domain, Application, Contracts, Web, "StripWolf.Server.Persistence", "StripWolf.Server.Files", "StripWolf.Server.Imaging",
        "StripWolf.Server.Ocr", "StripWolf.Server.Catalogues", "StripWolf.Server.KomgaApi", "StripWolf.Server.StripWolfApi",
        "StripWolf.Server.Client", "StripWolf.Server.ServiceDefaults", "StripWolf.Server",
    ];

    [Fact]
    public void Domain_depends_only_on_the_bcl() =>
        Assert.Empty(NonBcl(Domain));

    [Fact]
    public void Application_depends_only_on_the_domain_and_the_bcl() =>
        Assert.Equal([Domain], NonBcl(Application).Where(name => name != "System.IO.Hashing"));

    [Fact]
    public void Contracts_depend_on_nothing() =>
        Assert.Empty(NonBcl(Contracts));

    [Theory]
    [InlineData("StripWolf.Server.Persistence")]
    [InlineData("StripWolf.Server.Files")]
    [InlineData("StripWolf.Server.Imaging")]
    [InlineData("StripWolf.Server.Ocr")]
    [InlineData("StripWolf.Server.Catalogues")]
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
        Assert.Equal([Application, Contracts, Domain, Web], OursIn("StripWolf.Server.StripWolfApi"));

    [Fact]
    public void Browser_client_knows_only_the_contracts() =>
        Assert.Equal([Contracts], OursIn("StripWolf.Server.Client"));

    [Theory]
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
