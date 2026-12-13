namespace StripWolf.Formats.Epub;

/// <summary>An EPUB creator (author) with its MARC relator role, when given (<c>aut</c>, <c>ill</c>, ...)</summary>
public sealed record EpubCreator(string Name, string? Role);


/// <summary>The OPF package metadata (all values bounded and trimmed)</summary>
public sealed record EpubMetadata
{
    public string? Title { get; init; }
    public IReadOnlyList<EpubCreator> Creators { get; init; } = [];
    public string? Publisher { get; init; }
    public string? Language { get; init; }
    public string? Date { get; init; }
    public string? Description { get; init; }
    public string? Isbn { get; init; }
    public IReadOnlyList<string> Subjects { get; init; } = [];

    /// <summary>The series: Calibre's <c>calibre:series</c> or EPUB 3's <c>belongs-to-collection</c> (collection type series or none)</summary>
    public string? Series { get; init; }

    /// <summary><c>calibre:series_index</c> or the collection's <c>group-position</c></summary>
    public string? SeriesIndex { get; init; }

    /// <summary>The spine's <c>page-progression-direction</c> is <c>rtl</c></summary>
    public bool RightToLeft { get; init; }
}


/// <summary>What <see cref="EpubReader"/> found</summary>
public sealed record EpubPackage
{
    /// <summary>
    /// A picture book (comic): (almost) every spine document is one image with little or no text (half of them for a fixed-layout
    /// EPUB, 80 % otherwise); false for a text book (reflowable text), which only an EPUB renderer shows well
    /// </summary>
    public bool IsComic { get; init; }

    /// <summary><c>rendition:layout</c> is <c>pre-paginated</c></summary>
    public bool FixedLayout { get; init; }

    /// <summary>The ZIP entry names of the page images in spine order (comics only; untrusted text, never a file-system path)</summary>
    public IReadOnlyList<string> PageEntries { get; init; } = [];

    /// <summary>The cover image entry (manifest <c>cover-image</c> or the EPUB 2 <c>cover</c> meta), when it exists</summary>
    public string? CoverEntry { get; init; }

    /// <summary>The package metadata</summary>
    public EpubMetadata Metadata { get; init; } = new();

    /// <summary>Spine documents (linear or not) that were looked at</summary>
    public int SpineDocuments { get; init; }
}
