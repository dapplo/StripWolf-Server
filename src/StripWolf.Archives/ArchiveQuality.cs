using System.Buffers;
using StripWolf.Formats.Archives;
using StripWolf.Formats.Images;
using StripWolf.Formats.Quality;

namespace StripWolf.Archives;

/// <summary>
/// Measures the quality of a comic archive for <see cref="CopyQuality.Compare"/>: the page images (by name, as
/// <see cref="PageEntries.IsPageByName"/> says) with their sizes from the image headers and their stored sizes. Only the start of each
/// page is read (more only for a JPEG with large segments before its frame header, skipped without keeping them); nothing is decoded.
/// One pass over the archive, so a solid RAR or 7-Zip is decompressed once.
/// </summary>
public static class ArchiveQuality
{
    /// <summary>The first read of a page; almost every image header is in it</summary>
    private const int HeaderBytes = 64 * 1024;

    /// <summary>A JPEG may skip this much before its frame header; past it the page counts as unsized</summary>
    private const long MaxJpegSkip = 4 * 1024 * 1024;

    /// <summary>Measures the archive at <paramref name="path"/></summary>
    /// <exception cref="NotSupportedException">The file is not an archive (a PDF ...).</exception>
    /// <exception cref="ArchiveException">The archive is damaged.</exception>
    public static BookQuality Measure(string path, ArchiveLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using var archive = ComicArchive.Open(path, limits);
        return Measure(archive, new FileInfo(path).Length, cancellationToken);
    }

    /// <summary>Measures an open archive; <paramref name="fileSize"/> is the whole file in bytes</summary>
    public static BookQuality Measure(IComicArchive archive, long fileSize, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        var pages = new List<PageQuality>();
        var buffer = ArrayPool<byte>.Shared.Rent(HeaderBytes);
        try
        {
            archive.ReadEntries(entry => PageEntries.IsPageByName(entry.Name), (entry, stream) =>
            {
                var header = ReadHeader(stream, buffer);
                pages.Add(header.Status == ImageHeaderStatus.Found
                    ? new PageQuality(header.Width, header.Height, entry.Size, header.MediaType)
                    : new PageQuality(null, null, entry.Size, header.MediaType ?? PageMediaTypes.FromFileName(entry.Name)));
            }, cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return CopyQuality.Measure(pages, fileSize);
    }

    private static ImageHeader ReadHeader(Stream stream, byte[] buffer)
    {
        int length;
        try
        {
            length = stream.ReadAtLeast(buffer.AsSpan(0, HeaderBytes), HeaderBytes, throwOnEndOfStream: false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            // a damaged entry: the page counts, unsized
            return ImageHeader.Invalid(null);
        }
        var header = ImageHeaders.Read(buffer.AsSpan(0, length));
        long skipped = 0;
        // a JPEG whose frame header lies beyond the first read (EXIF, ICC profiles, thumbnails): skip on, keeping nothing
        while (header is { Status: ImageHeaderStatus.NeedMoreData, MediaType: "image/jpeg" } && length > 0 && skipped <= MaxJpegSkip)
        {
            var resume = header.Resume;
            try
            {
                if (resume >= length)
                {
                    if (!Skip(stream, buffer, resume - length))
                    {
                        break;
                    }
                    skipped += resume;
                    length = 0;
                }
                else if (resume > 0)
                {
                    buffer.AsSpan((int)resume, length - (int)resume).CopyTo(buffer);
                    length -= (int)resume;
                    skipped += resume;
                }
                else if (length == HeaderBytes)
                {
                    break;
                }
                var read = stream.ReadAtLeast(buffer.AsSpan(length, HeaderBytes - length), 1, throwOnEndOfStream: false);
                if (read == 0)
                {
                    break;
                }
                length += read;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                break;
            }
            header = ImageHeaders.ContinueJpeg(buffer.AsSpan(0, length));
        }
        return header;
    }

    /// <summary>Reads and discards <paramref name="count"/> bytes; false when the stream ends first</summary>
    private static bool Skip(Stream stream, byte[] buffer, long count)
    {
        while (count > 0)
        {
            var read = stream.Read(buffer, 0, (int)Math.Min(HeaderBytes, count));
            if (read == 0)
            {
                return false;
            }
            count -= read;
        }
        return true;
    }
}
