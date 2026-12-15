using System.Text.Json.Serialization;

namespace StripWolf.Server.Contracts.Admin;

/// <summary>Body of <c>POST filesystem</c> (Komga's <c>DirectoryRequestDto</c>); no body or an empty path: the top level</summary>
public sealed record DirectoryRequestDto
{
    /// <summary>The absolute folder to list; "" for the top level</summary>
    public string Path { get; init; } = "";

    /// <summary>List the files too (they are never needed to pick a folder)</summary>
    public bool ShowFiles { get; init; }
}

/// <summary>Answer of <c>POST filesystem</c> (Komga's <c>DirectoryListingDto</c>)</summary>
/// <param name="Parent">The folder above; "" when the top level is above; left out at the top level (as Komga)</param>
/// <param name="Directories">The sub-folders by name</param>
/// <param name="Files">The files by name with <c>showFiles</c>, else empty</param>
public sealed record DirectoryListingDto(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Parent,
    IReadOnlyList<PathDto> Directories,
    IReadOnlyList<PathDto> Files)
{
    /// <summary>StripWolf: more entries than the server lists at once (2,000); the rest is left out</summary>
    public bool Truncated { get; init; }
}

/// <summary>A folder or file of a <see cref="DirectoryListingDto"/> (Komga's <c>PathDto</c>)</summary>
/// <param name="Type"><c>directory</c> or <c>file</c></param>
/// <param name="Name">The name</param>
/// <param name="Path">The absolute path, to pass as the next <see cref="DirectoryRequestDto.Path"/> or as a library folder</param>
public sealed record PathDto(string Type, string Name, string Path)
{
    /// <summary>
    /// StripWolf: the server may read it (list the folder, open the file). False shows a permission problem, e.g. a Synology shared
    /// folder the server's user has no read access to
    /// </summary>
    public bool Readable { get; init; } = true;
}
