namespace StripWolf.Server.Application.RemoteSync;

/// <summary>
/// Downloads a book file from a remote server into a temp file, for the sync and for imports from a remote: at most at the download
/// speed limit (shared by both), never more than the size the remote lists, and a broken connection resumes where it stopped.
/// </summary>
public sealed class RemoteDownloader(IRemoteServers servers, SyncBandwidth bandwidth, TimeProvider clock, ILogger<RemoteDownloader> logger)
{
    /// <summary>Attempts per book download (a broken connection resumes where it stopped)</summary>
    public const int Attempts = 3;

    /// <summary>
    /// Downloads <paramref name="book"/> into <paramref name="temp"/>, continuing a part already there. <paramref name="started"/> hears
    /// where each attempt starts, <paramref name="received"/> every piece that arrives. A failure is a <see cref="RemoteException"/>.
    /// </summary>
    public async Task DownloadAsync(RemoteEndpoint endpoint, RemoteBook book, string temp, Action<long>? started, Action<int>? received, string label,
        CancellationToken cancellationToken)
    {
        if (book.Size <= 0)
        {
            // the free-space check and the download bound both go by the size the remote lists
            throw new RemoteException(RemoteErrors.BadAnswer, "The remote lists no size for this file");
        }
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var offset = File.Exists(temp) ? new FileInfo(temp).Length : 0;
                if (offset >= book.Size)
                {
                    offset = 0;
                }
                using var download = await servers.OpenFileAsync(endpoint, book.Id, offset, cancellationToken);
                var fileOptions = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous };
                if (!OperatingSystem.IsWindows())
                {
                    fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }
                await using var file = new FileStream(temp, fileOptions);
                file.SetLength(download.Offset);
                file.Position = download.Offset;
                started?.Invoke(download.Offset);
                // never more than the listed size: the free-space check went by it, and a remote must not be able to fill the disk
                var total = download.Offset;
                await SyncBandwidth.CopyAsync(download.Content, file, bandwidth.Download, bytes =>
                {
                    received?.Invoke(bytes);
                    total += bytes;
                    if (total > book.Size)
                    {
                        throw new RemoteException(RemoteErrors.BadAnswer, $"The remote sends more than the {book.Size} bytes it listed for this file");
                    }
                }, cancellationToken);
                await file.FlushAsync(cancellationToken);
                if (file.Length < book.Size)
                {
                    throw new IOException($"The download ended after {file.Length} of {book.Size} bytes");
                }
                return;
            }
            catch (Exception exception) when (attempt < Attempts && !cancellationToken.IsCancellationRequested
                && exception is IOException or HttpRequestException or RemoteException { Code: RemoteErrors.Unreachable or RemoteErrors.Http })
            {
                logger.LogInformation("{Label}: download of {File} broke ({Reason}), resuming", label, book.FileName, exception.Message);
                await Task.Delay(TimeSpan.FromSeconds(2 << attempt), clock, cancellationToken);
            }
            catch (IOException exception) when (!cancellationToken.IsCancellationRequested)
            {
                throw new RemoteException(RemoteErrors.Http, exception.Message, exception);
            }
        }
    }
}
