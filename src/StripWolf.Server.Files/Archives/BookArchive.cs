using StripWolf.Archives;
using StripWolf.Formats.Containers;

namespace StripWolf.Server.Files.Archives;

/// <summary>
/// Opens comic archives: ZIP, RAR, 7-Zip and TAR through the shared package Dapplo.StripWolf.Archives (<see cref="ComicArchive"/>,
/// which the StripWolf app uses too), standalone ACBF documents here.
/// </summary>
public static class BookArchive
{
    /// <summary>
    /// Opens a comic archive. The format is detected from the content unless given (pass the format the analyzer stored to
    /// skip the detection read).
    /// </summary>
    /// <exception cref="NotSupportedException">The file is not a comic archive (e.g. PDF or unknown).</exception>
    /// <exception cref="ArchiveLimitExceededException">The archive has too many entries.</exception>
    /// <exception cref="ArchiveEncryptedException">The archive is encrypted.</exception>
    /// <exception cref="ArchiveMultiVolumeException">The archive is a volume of a multi-volume set.</exception>
    /// <exception cref="ArchiveException">The archive is damaged (base of the exceptions above).</exception>
    /// <exception cref="InvalidDataException">The ZIP archive is damaged (thrown by <see cref="System.IO.Compression.ZipArchive"/>).</exception>
    public static IComicArchive Open(string path, ArchiveLimits? limits = null, BookFormat? format = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        limits ??= ArchiveLimits.Default;
        var actual = format ?? BookFormatDetector.Detect(path)?.Format
            ?? throw new NotSupportedException("The file is not a supported archive.");

        return actual switch
        {
            // An EPUB is a ZIP container: opening it lists its files (the analyzer does not treat them as pages)
            BookFormat.Cbz => ComicArchive.Open(path, limits, ComicContainer.Zip),
            BookFormat.Epub => ComicArchive.Open(path, limits, ComicContainer.Epub),
            BookFormat.Cbr => ComicArchive.Open(path, limits, ComicContainer.Rar),
            BookFormat.Cb7 => ComicArchive.Open(path, limits, ComicContainer.SevenZip),
            BookFormat.Cbt => ComicArchive.Open(path, limits, ComicContainer.Tar),
            // A standalone ACBF document: its embedded images are the entries
            BookFormat.Acbf => new AcbfBookArchive(path, limits),
            _ => throw new NotSupportedException($"{actual} files are not comic archives."),
        };
    }

}
