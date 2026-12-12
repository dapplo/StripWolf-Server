namespace StripWolf.Server.Files.Metadata;

/// <summary>A page of a book with an ACBF document: the index of its image in the given page list, and the ACBF page describing it.</summary>
/// <param name="Source">Index into the page list that was ordered.</param>
/// <param name="Page">The ACBF page, null for an image the document does not list.</param>
public readonly record struct AcbfOrderedPage(int Source, AcbfPage? Page);

/// <summary>
/// Matches the pages of an ACBF document to the images of a book (docs/acbf.md), like the StripWolf app's <c>AcbfService.MapPages</c>:
/// an href is a path relative to the document (or, failing that, to the archive root; percent-escapes decoded, <c>.</c> and <c>..</c>
/// resolved, compared ignoring case), else a file name that is unique in the book. Embedded (<c>#id</c>) and external (<c>zip:</c>,
/// <c>http:</c>) images do not match an archive entry. Hrefs are untrusted text and only ever compared with entry names.
/// </summary>
public static class AcbfPages
{
    /// <summary>
    /// The page order of an archive with an ACBF document: the images the document lists, in its order (cover first; an image listed
    /// twice comes once, at its first place), then the images it does not list, in their given (natural) order. Null when no page of
    /// the document matches an image.
    /// </summary>
    /// <param name="document">The ACBF document.</param>
    /// <param name="documentEntryName">The document's entry name; hrefs are relative to its folder.</param>
    /// <param name="pageNames">The book's image entry names, in natural order.</param>
    public static IReadOnlyList<AcbfOrderedPage>? Order(AcbfDocument document, string documentEntryName, IReadOnlyList<string> pageNames)
    {
        var resolve = Resolver(documentEntryName, pageNames);
        var used = new bool[pageNames.Count];
        var result = new List<AcbfOrderedPage>(pageNames.Count);
        foreach (var page in document.Pages)
        {
            if (resolve(page.ImageHref) is { } index && !used[index])
            {
                used[index] = true;
                result.Add(new AcbfOrderedPage(index, page));
            }
        }
        if (result.Count == 0)
        {
            return null;
        }
        for (var i = 0; i < pageNames.Count; i++)
        {
            if (!used[i])
            {
                result.Add(new AcbfOrderedPage(i, null));
            }
        }
        return result;
    }

    /// <summary>
    /// Finds the image an href of the document <paramref name="documentEntryName"/> points at: its index in
    /// <paramref name="pageNames"/>, or null.
    /// </summary>
    public static Func<string, int?> Resolver(string documentEntryName, IReadOnlyList<string> pageNames)
    {
        var byPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var byFileName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var duplicateFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < pageNames.Count; i++)
        {
            var path = NormalizePath(pageNames[i]);
            byPath.TryAdd(path, i);
            if (!byFileName.TryAdd(FileName(path), i))
            {
                duplicateFileNames.Add(FileName(path));
            }
        }
        var folder = NormalizePath(documentEntryName);
        folder = folder.Contains('/', StringComparison.Ordinal) ? folder[..folder.LastIndexOf('/')] : "";
        return value =>
        {
            var href = value.Trim();
            if (href.StartsWith('#') || href.Contains(':', StringComparison.Ordinal))
            {
                return null;
            }
            href = NormalizePath(Unescape(href));
            if (href.Length == 0)
            {
                return null;
            }
            if (byPath.TryGetValue(NormalizePath(folder.Length == 0 ? href : folder + "/" + href), out var index) || byPath.TryGetValue(href, out index))
            {
                return index;
            }
            return !duplicateFileNames.Contains(FileName(href)) && byFileName.TryGetValue(FileName(href), out index) ? index : null;
        };
    }

    /// <summary>The id of an embedded image (<c>#id</c>; a bare href is taken as an id too, some writers leave out the #), else null.</summary>
    public static string? EmbeddedId(string href)
    {
        if (href.StartsWith('#'))
        {
            return href.Length > 1 ? href[1..] : null;
        }
        return href.Contains(':', StringComparison.Ordinal) || href.Contains('/', StringComparison.Ordinal) ? null : href;
    }

    /// <summary>Forward slashes, no leading slash, <c>.</c> and <c>..</c> resolved (never above the root).</summary>
    internal static string NormalizePath(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
            {
                continue;
            }
            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
                continue;
            }
            parts.Add(part);
        }
        return string.Join('/', parts);
    }

    private static string FileName(string normalizedPath) => normalizedPath[(normalizedPath.LastIndexOf('/') + 1)..];

    private static string Unescape(string href)
    {
        try
        {
            return Uri.UnescapeDataString(href);
        }
        catch (UriFormatException)
        {
            return href;
        }
    }
}
