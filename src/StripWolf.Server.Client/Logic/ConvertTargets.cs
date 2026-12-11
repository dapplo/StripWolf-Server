using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// Where the library editor may store the CBZs of a library that converts PDFs, EPUBs and solid archives (<c>convertToCbz</c>), exactly
/// as the server validates it: another writable library, or the library itself ("next to the originals", the empty value)
/// only while it is writable.
/// </summary>
public static class ConvertTargets
{
    /// <summary>The other writable libraries, by name</summary>
    public static List<LibraryDto> Choices(IEnumerable<LibraryDto> libraries, string? libraryId) =>
        libraries.Where(l => l.Writable && l.Id != libraryId).OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The choice to switch to when the current one is not valid: this library when writable, else the first other one ("" when none)</summary>
    public static string Fallback(IReadOnlyList<LibraryDto> choices, bool writable) => writable || choices.Count == 0 ? "" : choices[0].Id;
}
