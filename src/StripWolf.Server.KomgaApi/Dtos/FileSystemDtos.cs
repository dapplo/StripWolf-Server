using System.Text.Json.Serialization;

namespace StripWolf.Server.KomgaApi.Dtos;

/// <summary>Body of <c>POST /api/v1/filesystem</c> (Komga's <c>DirectoryRequestDto</c>); no body: the top level</summary>
public sealed record DirectoryRequestDto
{
    public string Path { get; init; } = "";

    public bool ShowFiles { get; init; }
}

/// <summary>Answer of <c>POST /api/v1/filesystem</c> (Komga's <c>DirectoryListingDto</c>; <c>parent</c> left out at the top level)</summary>
public sealed record DirectoryListingDto(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Parent,
    IReadOnlyList<PathDto> Directories,
    IReadOnlyList<PathDto> Files);

/// <summary>A folder or file of a <see cref="DirectoryListingDto"/> (Komga's <c>PathDto</c>; <c>type</c> is <c>directory</c> or <c>file</c>)</summary>
public sealed record PathDto(string Type, string Name, string Path);
