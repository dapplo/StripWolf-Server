namespace StripWolf.Server.Application.ComicFiles;

/// <summary>A page to copy into the CBZ: the source entry (by name, as the analysis stored it) and its name in the CBZ.</summary>
/// <param name="EntryName">The source archive's entry name (untrusted; only used to look the entry up).</param>
/// <param name="TargetName">The entry name in the CBZ, made by the caller (e.g. <c>0001.jpg</c>).</param>
public sealed record RepackPage(string EntryName, string TargetName);


/// <summary>Bounds and options of <c>CbzRepacker.Repack</c>.</summary>
public sealed record RepackOptions
{
    /// <summary>Entry count, entry size and entry name bounds of the source archive.</summary>
    public ArchiveLimits Limits { get; init; } = ArchiveLimits.Default;

    /// <summary>All bytes copied (pages and metadata files) may not exceed this (a decompression-bomb guard for the whole archive).</summary>
    public required long MaxTotalBytes { get; init; }

    /// <summary>A folder for pages that come before their turn in the source's physical order (deleted afterwards).</summary>
    public required string SpillDirectory { get; init; }

    /// <summary>Metadata files (ComicInfo.xml, .txt, .nfo, ...) larger than this are left out.</summary>
    public long MaxMetadataFileBytes { get; init; } = 1024 * 1024;

    /// <summary>ACBF documents (.acbf) larger than this are left out (their text layers make them bigger than other metadata files).</summary>
    public long MaxAcbfBytes { get; init; } = ComicInfoLimits.AcbfDefaultMaxBytes;

    /// <summary>At most this many metadata files are kept (ComicInfo.xml first).</summary>
    public int MaxMetadataFiles { get; init; } = 16;

    /// <summary>Written as <c>ComicInfo.xml</c> when the source has none (null: no ComicInfo.xml).</summary>
    public byte[]? FallbackComicInfo { get; init; }

    /// <summary>
    /// Writes a page's image (a seekable stream, positioned at its start) into its last argument instead of copying it byte for byte,
    /// and returns the page's entry name in the CBZ, which may differ from <see cref="RepackPage.TargetName"/> when the image got another
    /// format. Null: every page is copied.
    /// </summary>
    public Func<RepackPage, Stream, Stream, string>? WritePage { get; init; }
}


/// <summary>What <c>CbzRepacker.Repack</c> wrote.</summary>
/// <param name="Pages">Pages written, in order.</param>
/// <param name="MetadataFiles">The CBZ names of the metadata files kept, ComicInfo.xml first.</param>
/// <param name="TotalBytes">Bytes copied from the source (pages and metadata files).</param>
/// <param name="SpilledPages">Pages that came before their turn and went through a temporary file.</param>
/// <param name="ComicInfoFromSource">True when ComicInfo.xml is the source's own (copied unchanged).</param>
public sealed record RepackResult(int Pages, IReadOnlyList<string> MetadataFiles, long TotalBytes, int SpilledPages, bool ComicInfoFromSource);
