using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Tests.Client;

/// <summary>The library editor's conversion targets match the server's validation (<c>LibraryEndpoints.ValidateConversionAsync</c>)</summary>
public class ConvertTargetsTests
{
    private static LibraryDto Library(string id, string name, bool writable) => new() { Id = id, Name = name, Root = "/" + id, Writable = writable };

    private static readonly LibraryDto[] Libraries =
        [Library("self", "Self", true), Library("b", "Uploads", true), Library("c", "comics", false), Library("a", "Archive", true)];

    [Fact]
    public void Choices_are_the_other_writable_libraries_by_name()
    {
        Assert.Equal(["a", "b"], ConvertTargets.Choices(Libraries, "self").Select(l => l.Id));
        Assert.Equal(["a", "self", "b"], ConvertTargets.Choices(Libraries, null).Select(l => l.Id)); // a new library
    }

    [Fact]
    public void This_library_is_the_fallback_only_while_writable()
    {
        var choices = ConvertTargets.Choices(Libraries, "self");
        Assert.Equal("", ConvertTargets.Fallback(choices, writable: true));
        Assert.Equal("a", ConvertTargets.Fallback(choices, writable: false));
        Assert.Equal("", ConvertTargets.Fallback([], writable: false)); // nothing writable: the editor says so and refuses to save
    }
}
