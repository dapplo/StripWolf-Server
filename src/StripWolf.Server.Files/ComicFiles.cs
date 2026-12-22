using StripWolf.Archives;
using StripWolf.Formats.Panels;

namespace StripWolf.Server.Files;

/// <summary>The <see cref="IComicFiles"/> port over this adapter's archive, analysis, walking and hashing code</summary>
public sealed class ComicFiles : IComicFiles
{
    public IComicArchive Open(string path, ArchiveLimits? limits = null, BookFormat? format = null) => BookArchive.Open(path, limits, format);

    public BookAnalysis Analyze(string path, BookAnalysisOptions? options = null, CancellationToken cancellationToken = default) =>
        BookAnalyzer.Analyze(path, options, cancellationToken);

    public ComicInfo? ReadMetadata(IComicArchive archive, BookAnalysisOptions? options = null) => BookAnalyzer.ReadMetadata(archive, options);

    public IReadOnlyList<IReadOnlyList<AcbfFrame>>? ReadPageFrames(IComicArchive archive, IReadOnlyList<BookPage> pages, BookAnalysisOptions? options = null) =>
        BookAnalyzer.ReadPageFrames(archive, pages, options);

    public DetectedBookFormat? DetectFormat(string path) => BookFormatDetector.Detect(path);

    public string? SniffMediaType(ReadOnlySpan<byte> header) => PageSniffer.Sniff(header);

    public int SniffHeaderSize => PageMediaTypes.SniffHeaderSize;

    public string ComputeHash(string path, CancellationToken cancellationToken = default, int readSize = 0) => FileHasher.ComputeXxh128(path, cancellationToken, readSize);

    public Task<string> ComputeHashAsync(string path, CancellationToken cancellationToken = default) => FileHasher.ComputeXxh128Async(path, cancellationToken);

    public long ReadThrough(string path, CancellationToken cancellationToken = default, int readSize = 0) => FileHasher.ReadThrough(path, cancellationToken, readSize);

    public bool ForgetCachedFile(string path) => Caching.FileCache.Forget(path);

    public bool ReadAheadFile(string path) => Caching.FileCache.ReadAhead(path);

    public long? CachedBytes(string path) => Caching.FileCache.CachedBytes(path);

    public int ForgetCachedFiles(string folder) => Caching.FileCache.ForgetFolder(folder);

    public LibraryScan Scan(string root, LibraryWalkerOptions options, CancellationToken cancellationToken = default) =>
        LibraryWalker.Scan(root, options, cancellationToken);

    public LibraryScan ScanFolder(string root, string folder, bool recursive, LibraryWalkerOptions options, CancellationToken cancellationToken = default) =>
        LibraryWalker.ScanFolder(root, folder, recursive, options, cancellationToken);

    public IReadOnlyList<ScannedArtwork>? ListArtwork(string directory, string root) => LibraryWalker.ListArtwork(directory, root);

    public RepackResult Repack(IComicArchive archive, IReadOnlyList<RepackPage> pages, Stream output, RepackOptions options, Action<int>? progress,
        CancellationToken cancellationToken = default) => CbzRepacker.Repack(archive, pages, output, options, progress, cancellationToken);

    public PanelFileResult WritePanels(string path, IReadOnlyList<PanelFilePage> pages, Stream output, CancellationToken cancellationToken = default) =>
        CbzPanelWriter.Write(path, pages, output, cancellationToken: cancellationToken);

    public void MarkOriginal(string cbz, string originalName) => CbzOriginalMark.Write(cbz, originalName);

    public string? ReadOriginalMark(string cbz) => CbzOriginalMark.Read(cbz);

    public byte[] WriteComicInfo(ComicInfo info) => ComicInfoWriter.Write(info);

    public ICbzComicInfoPatch? PrepareComicInfoPatch(string path) => CbzComicInfoPatch.Prepare(path);

    public ComicInfo ToComicInfo(EpubMetadata metadata) => EpubReader.ToComicInfo(metadata);
}
