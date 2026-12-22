using StripWolf.Formats.Panels;

namespace StripWolf.Server.Application.ComicFiles;

/// <summary>
/// Port to the comic files on disk: reading archives, PDFs and EPUBs, walking a library, hashing, detecting formats and writing
/// CBZs. Implemented by the Files adapter; the application never touches an archive library directly.
/// </summary>
public interface IComicFiles
{
    /// <summary>Opens a book archive (CBZ, CBR, CB7, CBT, EPUB, standalone ACBF); <paramref name="format"/> skips the detection</summary>
    IComicArchive Open(string path, ArchiveLimits? limits = null, BookFormat? format = null);

    /// <summary>Reads the pages, their media types and sizes and the metadata of a book</summary>
    BookAnalysis Analyze(string path, BookAnalysisOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Only the metadata (ComicInfo.xml or ACBF) of an opened archive</summary>
    ComicInfo? ReadMetadata(IComicArchive archive, BookAnalysisOptions? options = null);

    /// <summary>
    /// The panel frames of an open book's ACBF document for its stored pages (by file name), one entry per page; null when it has no
    /// ACBF document with frames (docs/panels.md).
    /// </summary>
    IReadOnlyList<IReadOnlyList<AcbfFrame>>? ReadPageFrames(IComicArchive archive, IReadOnlyList<BookPage> pages, BookAnalysisOptions? options = null);

    /// <summary>The format of a file by its first bytes, null when it is no book</summary>
    DetectedBookFormat? DetectFormat(string path);

    /// <summary>The image media type of a page by its first bytes (at most <see cref="SniffHeaderSize"/>)</summary>
    string? SniffMediaType(ReadOnlySpan<byte> header);

    /// <summary>How many leading bytes <see cref="SniffMediaType"/> needs at most</summary>
    int SniffHeaderSize { get; }

    /// <summary>
    /// The XXH128 hash of a file as 32 lowercase hex characters, read in reads of <paramref name="readSize"/> bytes (0: the
    /// default, 1 MiB)
    /// </summary>
    string ComputeHash(string path, CancellationToken cancellationToken = default, int readSize = 0);

    /// <summary>The XXH128 hash of a file as 32 lowercase hex characters (asynchronous reads of 1 MiB)</summary>
    Task<string> ComputeHashAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a file once from start to end in large reads (the same reads as <see cref="ComputeHash"/>, without the hash), so the
    /// analysis and the cover that follow find it in the operating system's cache: on a NAS disk one sequential read is much cheaper
    /// than a small read per page. Returns the bytes read.
    /// </summary>
    long ReadThrough(string path, CancellationToken cancellationToken = default, int readSize = 0);

    /// <summary>
    /// Tells the operating system that the server is done with a file, so it drops the file's pages from its cache (Linux; elsewhere
    /// nothing happens). Background work calls it when it has finished a book: otherwise a scan leaves the whole library in the
    /// cache, which Docker and Synology count as the container's memory. False when nothing was done.
    /// </summary>
    bool ForgetCachedFile(string path);

    /// <summary>
    /// Asks the operating system to read a whole file into its cache now, without waiting for it (Linux; elsewhere nothing
    /// happens): the next book of a barcode or OCR search, so its pages come from memory when the search gets to it instead of
    /// one disk seek each (<c>StripWolf:IdentificationReadAhead</c>). False when nothing was done.
    /// </summary>
    bool ReadAheadFile(string path);

    /// <summary>
    /// How many bytes of a file the operating system holds in its cache right now (Linux; reads nothing from the disk); null where
    /// it cannot be told (other systems, the file is gone or unreadable)
    /// </summary>
    long? CachedBytes(string path);

    /// <summary>
    /// <see cref="ForgetCachedFile"/> for every file in a folder and its subfolders (links are not followed); returns how many files
    /// were dropped. For the server's own data (thumbnails, caches) when it is idle.
    /// </summary>
    int ForgetCachedFiles(string folder);

    /// <summary>Walks a library root: the series folders and their books</summary>
    LibraryScan Scan(string root, LibraryWalkerOptions options, CancellationToken cancellationToken = default);

    /// <summary>Walks one folder of a library</summary>
    LibraryScan ScanFolder(string root, string folder, bool recursive, LibraryWalkerOptions options, CancellationToken cancellationToken = default);

    /// <summary>The artwork candidates (covers, posters) of a folder, null when the folder is gone</summary>
    IReadOnlyList<ScannedArtwork>? ListArtwork(string directory, string root);

    /// <summary>Copies the pages of a solid archive into a CBZ in one sequential pass</summary>
    RepackResult Repack(IComicArchive archive, IReadOnlyList<RepackPage> pages, Stream output, RepackOptions options, Action<int>? progress,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Copies the CBZ at <paramref name="path"/> into <paramref name="output"/> with the panels of <paramref name="pages"/> in its ACBF
    /// document (docs/panels.md): the document the analysis reads (the shallowest <c>.acbf</c>) gets the new frames and keeps everything
    /// else; a CBZ without one gets a new <c>book.acbf</c> that lists every page. Every other entry is copied unchanged.
    /// </summary>
    /// <exception cref="ArchiveException">The file is no readable ZIP, is encrypted, exceeds a limit, or its ACBF document cannot be read.</exception>
    PanelFileResult WritePanels(string path, IReadOnlyList<PanelFilePage> pages, Stream output, CancellationToken cancellationToken = default);

    /// <summary>Notes in a CBZ this server just made (its ZIP comment) the name of the file it was made from</summary>
    void MarkOriginal(string cbz, string originalName);

    /// <summary>The name <see cref="MarkOriginal"/> noted in a CBZ, null when there is none</summary>
    string? ReadOriginalMark(string cbz);

    /// <summary>A ComicInfo.xml document</summary>
    byte[] WriteComicInfo(ComicInfo info);

    /// <summary>
    /// Reads the layout of the CBZ at <paramref name="path"/> so it can be sent with another ComicInfo.xml without copying it
    /// (docs/comicinfo.md, "ComicInfo.xml in downloads"). Null when it cannot be done without rewriting the file: not a ZIP the patch
    /// understands (ZIP64, split, damaged or overlapping entries), too many entries, or a ComicInfo.xml that is too large.
    /// </summary>
    ICbzComicInfoPatch? PrepareComicInfoPatch(string path);

    /// <summary>The ComicInfo fields an EPUB package's metadata fills</summary>
    ComicInfo ToComicInfo(EpubMetadata metadata);
}
