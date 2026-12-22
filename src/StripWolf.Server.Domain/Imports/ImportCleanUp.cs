using StripWolf.Server.Domain.Formats;

namespace StripWolf.Server.Domain;

/// <summary>
/// Which files an import folder cleans up because they are no comics (<see cref="ImportFolder.CleanUp"/>, docs/imports.md "Files that
/// are no comics"): a list of file name endings. A type that is not on the list is never touched, and a book can never be on it.
/// </summary>
public static class ImportCleanUp
{
    /// <summary>The most endings one import folder can have</summary>
    public const int MaxEndings = 50;

    private const int MaxEndingLength = 12;

    /// <summary>What comes with a download but is no comic: release notes and checksums, links, and loose images (a cover.jpg)</summary>
    public static readonly IReadOnlyList<string> Default =
        [".nfo", ".nzb", ".sfv", ".par2", ".srr", ".diz", ".url", ".txt", ".jpg", ".jpeg", ".png", ".gif", ".webp"];

    /// <summary>Endings as an admin types them (<c>nfo</c>, <c>.NFO</c>, <c>*.nfo</c>) as <c>.nfo</c>, each once</summary>
    /// <exception cref="ArgumentException">An ending is not letters and digits, or one of a book (<c>.cbz</c>, <c>.pdf</c> ...)</exception>
    public static IReadOnlyList<string> Normalize(IEnumerable<string> endings)
    {
        var list = new List<string>();
        foreach (var typed in endings)
        {
            var name = (typed ?? "").Trim().TrimStart('*').TrimStart('.').ToLowerInvariant();
            if (name.Length is 0 or > MaxEndingLength || !name.All(char.IsAsciiLetterOrDigit))
            {
                throw new ArgumentException($"'{typed}' is no file name ending (like .nfo)");
            }
            var ending = "." + name;
            if (BookFormats.IsBookFile("book" + ending))
            {
                throw new ArgumentException($"{ending} files are books: they cannot be cleaned up");
            }
            if (!list.Contains(ending))
            {
                list.Add(ending);
            }
        }
        return list.Count <= MaxEndings ? list : throw new ArgumentException($"At most {MaxEndings} endings");
    }
}
