using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Files.Images;
using StripWolf.Server.Imaging;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Infrastructure;

namespace StripWolf.Server.Reading;

/// <summary>
/// Thumbnail files under <c>DataPath/thumbnails/</c>. Names are made from the owner kind, the owner id and a new TSID (never from
/// user input); files are written to a temporary name and moved into place, so a reader never sees half a file.
/// </summary>
public sealed class ThumbnailFiles(ServerPaths paths, ILogger<ThumbnailFiles> logger)
{
    /// <summary>Writes an image produced by <paramref name="write"/> (JPEG unless <paramref name="extension"/> says otherwise) and returns the row to store</summary>
    public async Task<NewThumbnail> WriteAsync(string prefix, string ownerId, string type, Func<Stream, Task<ImageDetails>> write, CancellationToken cancellationToken,
        string extension = "jpg")
    {
        if (!IsSafeToken(prefix) || !IsSafeToken(ownerId) || !IsSafeToken(extension))
        {
            throw new ArgumentException("Invalid thumbnail owner");
        }
        var fileName = $"{prefix}-{ownerId}-{Tsid.New()}.{extension}";
        var (details, size) = await WriteRawAsync(fileName, write, cancellationToken);
        return new NewThumbnail(type, fileName, details.MediaType, size, details.Width, details.Height);
    }

    /// <summary>Writes a file atomically (temporary file, then move) under a server-made name</summary>
    public async Task<(ImageDetails Details, long Size)> WriteRawAsync(string fileName, Func<Stream, Task<ImageDetails>> write, CancellationToken cancellationToken)
    {
        var target = paths.ThumbnailFile(fileName) ?? throw new ArgumentException("Invalid thumbnail file name");
        var temporary = Path.Combine(paths.ThumbnailsPath, ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            ImageDetails details;
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.Asynchronous))
            {
                details = await write(stream);
                await stream.FlushAsync(cancellationToken);
            }
            var size = new FileInfo(temporary).Length;
            File.Move(temporary, target, overwrite: true);
            return (details, size);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    /// <summary>Deletes files whose rows were removed</summary>
    public void Delete(IEnumerable<string>? fileNames)
    {
        if (fileNames is null)
        {
            return;
        }
        foreach (var name in fileNames)
        {
            if (paths.ThumbnailFile(name) is { } path)
            {
                TryDelete(path);
            }
        }
    }

    /// <summary>The full path of a stored thumbnail, null when the file is missing</summary>
    public string? Find(string fileName) => paths.ThumbnailFile(fileName) is { } path && File.Exists(path) ? path : null;

    /// <summary>Removes temporary files left by a crash</summary>
    public void CleanTemporaryFiles()
    {
        foreach (var file in Directory.EnumerateFiles(paths.ThumbnailsPath, ".tmp-*"))
        {
            TryDelete(file);
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException exception)
        {
            logger.LogWarning(exception, "Could not delete {File}", Path.GetFileName(path));
        }
        catch (UnauthorizedAccessException exception)
        {
            logger.LogWarning(exception, "Could not delete {File}", Path.GetFileName(path));
        }
    }

    private static bool IsSafeToken(string value) => value.Length is > 0 and <= 64 && value.All(char.IsAsciiLetterOrDigit);
}
