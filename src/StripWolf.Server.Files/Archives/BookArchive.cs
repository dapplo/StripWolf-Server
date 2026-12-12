using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Formats;

namespace StripWolf.Server.Files.Archives;

/// <summary>Opens comic archives.</summary>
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
    public static IBookArchive Open(string path, ArchiveLimits? limits = null, BookFormat? format = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        limits ??= ArchiveLimits.Default;
        var actual = format ?? BookFormatDetector.Detect(path)?.Format
            ?? throw new NotSupportedException("The file is not a supported archive.");

        return actual switch
        {
            // An EPUB is a ZIP container: opening it lists its files (the analyzer does not treat them as pages)
            BookFormat.Cbz or BookFormat.Epub => new ZipBookArchive(path, actual, limits),
            BookFormat.Cbr or BookFormat.Cb7 or BookFormat.Cbt => new SharpCompressBookArchive(path, actual, limits),
            // A standalone ACBF document: its embedded images are the entries
            BookFormat.Acbf => new AcbfBookArchive(path, limits),
            _ => throw new NotSupportedException($"{actual} files are not comic archives."),
        };
    }
}
