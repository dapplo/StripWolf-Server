using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The endpoints the server maps and the API documents agree: every Komga endpoint is mirrored under <c>/api/stripwolf/v1</c>, the
/// server administration ones under <c>/api/stripwolf/v1/admin</c> (docs/stripwolf-api.md, "Komga endpoints under /api/stripwolf/v1"),
/// and every StripWolf-only endpoint is described in docs/stripwolf-api.md.
/// </summary>
public partial class ApiDocumentationTests
{
    private const string Prefix = "/api/stripwolf/v1/";
    private const string AdminPrefix = "admin/";

    /// <summary>Komga endpoints the StripWolf API deliberately does not mirror (or renames), as docs/stripwolf-api.md says</summary>
    private static readonly HashSet<string> NotMirrored = new(StringComparer.Ordinal)
    {
        "GET authors", "GET authors/names", "GET authors/roles", // the deprecated v1 lists; authors here is Komga's v2 list
    };

    private static List<(string Method, string Path)> Routes()
    {
        using var server = new TestServer();
        _ = server.CreateClient();
        return server.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } raw && (raw.StartsWith("/api/", StringComparison.Ordinal) || raw.StartsWith("/sse/", StringComparison.Ordinal)) && !raw.Contains("{**", StringComparison.Ordinal))
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!)))
            .Distinct()
            .ToList();
    }

    private static string Docs(string name)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "StripWolf.Server.slnx")))
        {
            folder = folder.Parent;
        }
        Assert.NotNull(folder);
        return File.ReadAllText(Path.Combine(folder.FullName, "docs", name));
    }

    [Fact]
    public void Every_komga_endpoint_is_mirrored_in_the_stripwolf_api()
    {
        var routes = Routes();
        // the admin API mirrors Komga's administration (libraries, users, tasks, ...) under admin/
        var stripWolf = routes.Where(r => r.Path.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(r => (r.Method, Path: r.Path[Prefix.Length..]))
            .Select(r => $"{r.Method} {(r.Path.StartsWith(AdminPrefix, StringComparison.Ordinal) ? r.Path[AdminPrefix.Length..] : r.Path)}")
            .ToHashSet();
        var missing = routes
            .Where(r => r.Path.StartsWith("/api/v1/", StringComparison.Ordinal) || r.Path.StartsWith("/api/v2/", StringComparison.Ordinal))
            .Select(r => $"{r.Method} {r.Path["/api/v1/".Length..]}")
            .Where(key => !stripWolf.Contains(key) && !NotMirrored.Contains(key))
            .ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Every_stripwolf_extra_is_documented()
    {
        var routes = Routes();
        var komga = routes.Where(r => r.Path.StartsWith("/api/v1/", StringComparison.Ordinal) || r.Path.StartsWith("/api/v2/", StringComparison.Ordinal))
            .Select(r => $"{r.Method} {r.Path["/api/v1/".Length..]}").ToHashSet();
        var docs = Docs("stripwolf-api.md");
        var undocumented = routes
            .Where(r => r.Path.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(r => (r.Method, Relative: r.Path[Prefix.Length..].TrimEnd('/')))
            .Where(r => !komga.Contains($"{r.Method} {r.Relative}")
                && !(r.Relative.StartsWith(AdminPrefix, StringComparison.Ordinal) && komga.Contains($"{r.Method} {r.Relative[AdminPrefix.Length..]}")))
            // parameters may be named differently in the docs ({id}, {bookId}, {n})
            .Where(r => !Regex.IsMatch(docs, Parameter().Replace(Regex.Escape(r.Relative), @"\{[^}]+\}")))
            .Select(r => $"{r.Method} {r.Relative}")
            .ToList();
        Assert.True(undocumented.Count == 0, string.Join(", ", undocumented));
    }

    [GeneratedRegex(@"\\\{[^}]+}")]
    private static partial Regex Parameter();
}
