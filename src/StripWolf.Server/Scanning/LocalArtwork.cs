using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using System.Collections.Concurrent;
using StripWolf.Server.Configuration;
using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Formats;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Files.Images;
using StripWolf.Server.Imaging;
using StripWolf.Server.Domain.Naming;
using StripWolf.Server.Domain.Artwork;
using StripWolf.Server.Application.IO;
using StripWolf.Server.Files.Library;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Reading;

namespace StripWolf.Server.Scanning;

/// <summary>
/// Komga's "import local artwork" (library option <c>importLocalArtwork</c>): image files next to the books become SIDECAR thumbnails
/// of their series (<c>cover</c>, <c>default</c>, <c>folder</c>, <c>poster</c>, <c>series</c>) or book (the book's name, optionally
/// with <c>-digits</c>); the name rules are in <see cref="LocalArtworkFiles"/>.
/// <para>
/// Storage: like every other thumbnail, the row points to a cover in <c>DataPath/thumbnails/</c>, made from the library file at the
/// configured cover box (JPEG, never upscaled): list views get a small cover with its own ETag instead of a poster of several
/// megabytes, and the library file is read only when it is new or changed. The row keeps the file's path, size and time, so a scan
/// compares those and opens nothing when they are the same.
/// </para>
/// <para>
/// Untrusted input: the file must resolve inside the library root (links included), be at most <see cref="MaxFileBytes"/>, be a JPEG,
/// PNG, WebP or GIF by its magic bytes (whatever its extension), and pass the image service's pixel limit (<c>MaxImagePixels</c>).
/// A refused file is remembered with its size and time (bounded, in memory), so an unchanged bad file is not opened again.
/// </para>
/// </summary>
public sealed class LocalArtwork(IThumbnailRepository thumbnails, ThumbnailFiles files, ImageService images, StripWolfOptions options, ILogger<LocalArtwork> logger)
{
    /// <summary>Largest artwork file read</summary>
    public const long MaxFileBytes = 32L * 1024 * 1024;

    private const int MaxRemembered = 4096;

    private static readonly HashSet<string> AcceptedTypes = new(StringComparer.Ordinal) { "image/jpeg", "image/png", "image/webp", "image/gif" };

    private readonly ConcurrentDictionary<string, (long Size, DateTime Modified)> _refused = new(StringComparer.Ordinal);

    /// <summary>A series or book and the artwork files that belong to it now (natural order; empty when it has none)</summary>
    public sealed record Owner(ThumbnailOwner Kind, string Id, IReadOnlyList<ScannedArtwork> Files);

    /// <summary>
    /// Brings the SIDECAR thumbnails of <paramref name="owners"/> in line with their files: new and changed files (size or time
    /// differ, or every file with <paramref name="force"/>) are imported, rows of files that are gone are removed. Owners not listed
    /// are not touched. Returns the number of thumbnails added, replaced or removed (0: nothing was written).
    /// </summary>
    public async Task<int> SyncAsync(string libraryRoot, IReadOnlyList<Owner> owners, IReadOnlyList<SidecarRow> stored, bool force, CancellationToken cancellationToken)
    {
        var byOwner = stored.GroupBy(row => (row.Owner, row.OwnerId)).ToDictionary(group => group.Key, group => group.ToList());
        var gone = new List<SidecarRow>();
        var changes = 0;
        foreach (var owner in owners)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = byOwner.TryGetValue((owner.Kind, owner.Id), out var list) ? list : [];
            for (var i = 0; i < owner.Files.Count; i++)
            {
                var file = owner.Files[i];
                var row = rows.Find(r => r.SourcePath == file.Path);
                if (row is not null)
                {
                    rows.Remove(row);
                    if (!force && row.IsSameFile(file.Size, file.LastWriteUtc))
                    {
                        continue;
                    }
                }
                else if (!force && _refused.TryGetValue(file.Path, out var refused) && refused == (file.Size, file.LastWriteUtc))
                {
                    continue;
                }
                if (await ImportAsync(owner, file, first: i == 0, libraryRoot, cancellationToken))
                {
                    changes++;
                }
                else if (row is not null)
                {
                    // the file changed into something that is not usable: its old cover goes
                    gone.Add(row);
                }
            }
            gone.AddRange(rows);
        }
        if (gone.Count > 0)
        {
            files.Delete(await thumbnails.RemoveSidecarsAsync(gone, cancellationToken));
            changes += gone.Count;
        }
        return changes;
    }

    private async Task<bool> ImportAsync(Owner owner, ScannedArtwork file, bool first, string libraryRoot, CancellationToken cancellationToken)
    {
        try
        {
            if (LibraryRoots.ResolveBookPath(file.Path, libraryRoot) is not { } path)
            {
                throw new InvalidDataException("The file is not inside the library root");
            }
            await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (source.Length is 0 or > MaxFileBytes)
            {
                throw new InvalidDataException($"The file is empty or larger than {MaxFileBytes / 1024 / 1024} MB");
            }
            var header = new byte[64];
            var read = await source.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken);
            if (PageMediaTypes.Sniff(header.AsSpan(0, read)) is not { } mediaType || !AcceptedTypes.Contains(mediaType))
            {
                throw new InvalidDataException("The file is not a JPEG, PNG, WebP or GIF image");
            }
            source.Position = 0;
            var thumbnail = await files.WriteAsync(owner.Kind == ThumbnailOwner.Series ? "as" : "ab", owner.Id, ThumbnailType.Sidecar,
                destination => images.CreateThumbnailAsync(source, destination, options.ThumbnailWidth, options.ThumbnailHeight, cancellationToken,
                    Application.Threading.WorkPriority.Background), cancellationToken);
            try
            {
                var added = await thumbnails.PutSidecarAsync(owner.Kind, owner.Id, thumbnail, new SidecarSource(file.Path, file.Size, file.LastWriteUtc), first, cancellationToken);
                files.Delete(added.RemovedFiles);
            }
            catch
            {
                files.Delete([thumbnail.FileName]);
                throw;
            }
            _refused.TryRemove(file.Path, out _);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            // ImageTooLargeException is an IOException
            logger.LogWarning("Local artwork {File} is not used: {Reason}", file.FileName, exception.Message);
            if (_refused.Count >= MaxRemembered)
            {
                _refused.Clear();
            }
            _refused[file.Path] = (file.Size, file.LastWriteUtc);
            return false;
        }
    }
}
