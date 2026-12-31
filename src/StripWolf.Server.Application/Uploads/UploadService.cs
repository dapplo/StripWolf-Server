using System.Collections.Concurrent;

namespace StripWolf.Server.Application.Uploads;

/// <summary>Free space of the volume holding a path (virtual so tests can simulate a full disk)</summary>
public class DiskSpace
{
    /// <summary>Available bytes for the process on the volume of <paramref name="path"/>; long.MaxValue when unknown</summary>
    public virtual long Available(string path)
    {
        try
        {
            return new DriveInfo(path).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return long.MaxValue;
        }
    }
}

/// <summary>A book file to store: the verified temp file plus where it should go</summary>
/// <param name="Library">The target library (it has a write folder or a writable root)</param>
/// <param name="Series">Sanitized series folder name, null for a one-shot</param>
/// <param name="BaseName">Sanitized file name without extension</param>
/// <param name="Replaces">The book the upload replaces: it is superseded (hidden), its file is never changed or deleted</param>
/// <param name="Placement">Where the book goes (<see cref="UploadPlacements"/>); <c>SERIES</c> for a replacement</param>
public sealed record UploadTarget(Library Library, string? Series, string BaseName, BookFileState? Replaces, string Placement = UploadPlacements.Series);

/// <summary>
/// Uploads of book files (docs/stripwolf-api.md, "Uploads"): resumable sessions whose bytes are streamed to
/// <c>DataPath/uploads/{id}.part</c>, and the shared pipeline that verifies a finished file (length, hash, detected format, analysis)
/// and stores it in a writable library through <see cref="LibraryFiles"/>. Every refusal is an <see cref="ServiceException"/>.
/// </summary>
public sealed class UploadService(
    IComicFiles comicFiles,
    StripWolfOptions options,
    ServerPaths paths,
    DiskSpace disk,
    IUploadRepository uploads,
    ILibraryRepository libraries,
    IBookRepository books,
    SeriesScanner seriesScanner,
    BookIdentifier identifier,
    BookPreparer preparer,
    TaskQueue queue,
    TimeProvider clock,
    ILogger<UploadService> logger)
{
    public const string OffsetHeader = "Upload-Offset";

    /// <summary>The <see cref="ServiceException.Code"/> of a file that cannot be stored because its name is taken</summary>
    public const string NameTaken = "NAME_TAKEN";
    private const int CopyBufferBytes = 64 * 1024;

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _sessionLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _directUploads = new(StringComparer.Ordinal);

    /// <summary>Uploads completed in the background (<see cref="CompleteInBackgroundAsync"/>): checking, or how it ended (kept an hour)</summary>
    private readonly ConcurrentDictionary<string, BackgroundOutcome> _outcomes = new(StringComparer.Ordinal);

    private sealed record BackgroundOutcome(string UserId, UploadSession Session, DateTime? Finished);
    private readonly SemaphoreSlim _workers = new(Math.Clamp(options.UploadWorkers, 1, 8));

    public long MaxBytes => Math.Max(1, options.UploadMaxBytes);

    public int ChunkBytes => Math.Clamp(options.UploadChunkBytes, 64 * 1024, 64 * 1024 * 1024);

    public TimeSpan Idle => TimeSpan.FromHours(options.UploadIdleHours > 0 ? options.UploadIdleHours : 24);

    /// <summary>Whether the user may upload at all (the UPLOAD role; admins always)</summary>
    public static bool MayUpload(AuthenticatedUser user) => user.IsAdmin || user.HasRole(UserRoles.Upload);

    /// <summary>
    /// Whether the user may upload a file that replaces a book (<c>replacesBookId</c>): the UPLOAD and the BOOK_REPLACE role; admins
    /// always. Server-internal supersedes (the CBZ conversion) do not go through uploads and need no role.
    /// </summary>
    public static bool MayReplace(AuthenticatedUser user) => user.IsAdmin || (user.HasRole(UserRoles.Upload) && user.HasRole(UserRoles.BookReplace));

    /// <summary>The libraries with a write folder (<see cref="LibraryRoots.WriteFolder"/>) the user can see and upload to</summary>
    public async Task<List<Library>> UploadLibrariesAsync(AuthenticatedUser user, CancellationToken cancellationToken)
    {
        if (!MayUpload(user))
        {
            return [];
        }
        return (await libraries.ListAsync(user.Access, cancellationToken)).Where(library => LibraryRoots.WriteFolder(library) is not null && !library.Unavailable).ToList();
    }

    public string TempFile(string sessionId) => Path.Join(paths.UploadsPath, sessionId + ".part");

    public UploadSession Describe(UploadSessionRow row) => new()
    {
        Id = row.Id,
        LibraryId = row.LibraryId,
        Series = row.Series,
        FileName = row.FileName,
        Size = row.Size,
        Offset = row.Received,
        ChunkSize = ChunkBytes,
        Expires = row.LastModified + Idle,
        ReplacesBookId = row.ReplacesBookId,
        Placement = row.Placement ?? (row.Series is null && row.ReplacesBookId is null ? UploadPlacements.Auto : UploadPlacements.Series),
    };

    /// <summary><c>POST /uploads</c>: validates everything that can be checked before the bytes arrive and creates the session and its empty temp file</summary>
    public async Task<UploadSessionRow> CreateAsync(AuthenticatedUser user, UploadCreate request, CancellationToken cancellationToken)
    {
        if (request.Size is not { } size || size <= 0)
        {
            throw ServiceException.BadRequest("size (the file size in bytes) is required");
        }
        if (size > MaxBytes)
        {
            throw new ServiceException(ServiceError.PayloadTooLarge, $"Files are limited to {MaxBytes} bytes");
        }
        if (string.IsNullOrWhiteSpace(request.FileName) || request.FileName.Length > 1024 || request.Series is { Length: > 1024 })
        {
            throw ServiceException.BadRequest("fileName is required (at most 1024 characters)");
        }
        var hash = request.Xxh128;
        if (hash is not null && (hash.Length != 32 || !hash.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f')))
        {
            throw ServiceException.BadRequest("xxh128 must be 32 lowercase hex characters");
        }
        var target = await ResolveTargetAsync(user, request.LibraryId, request.Series, request.FileName, request.ReplacesBookId, request.Placement, cancellationToken);
        if (BookFormats.FromExtension(request.FileName) is { } guess)
        {
            CheckAccepted(target.Library, guess);
            // An early conflict check with the extension the name suggests (the final check uses the detected format)
            CheckFreeName(target, guess);
        }
        CheckSpace(target.Library, size);

        var (result, row) = await uploads.CreateAsync(user.Id, target.Library.Id, target.Series, target.BaseName, size, hash, target.Replaces?.BookId, target.Placement,
            Math.Max(1, options.UploadSessionsPerUser), Math.Max(1, options.UploadSessionsTotal), cancellationToken);
        if (result != UploadCreateResult.Created || row is null)
        {
            throw new ServiceException(ServiceError.TooManyRequests, result == UploadCreateResult.TooManyForUser
                ? $"At most {options.UploadSessionsPerUser} uploads per user at a time: finish or cancel one first"
                : "The server has too many uploads in progress, try again later");
        }
        try
        {
            CreateTempFile(TempFile(row.Id)).Dispose();
        }
        catch
        {
            await uploads.DeleteAsync(row.Id, CancellationToken.None);
            throw;
        }
        logger.LogInformation("Upload {Id} started by {User}: {Size} bytes into library {Library}", row.Id, user.Id, size, target.Library.Name);
        return row;
    }

    /// <summary>A session of the caller that has not expired; 404 otherwise (other users' sessions do not exist for the caller)</summary>
    public async Task<UploadSessionRow> GetOwnAsync(AuthenticatedUser user, string id, CancellationToken cancellationToken)
    {
        if (!IsId(id) || await uploads.GetAsync(id, cancellationToken) is not { } row || row.UserId != user.Id)
        {
            throw ServiceException.NotFound();
        }
        if (row.LastModified + Idle < clock.GetUtcNow().UtcDateTime)
        {
            await RemoveSessionAsync(row.Id);
            throw ServiceException.NotFound("The upload expired");
        }
        return row;
    }

    /// <summary>
    /// <c>PATCH /uploads/{id}?offset=N</c>: appends the request body at <paramref name="offset"/>, which must equal the bytes received
    /// so far (409 with <c>Upload-Offset</c> otherwise). Streams to disk; on a dropped connection the bytes that arrived are kept, so
    /// the client resumes from the returned offset. Over-long bodies are rolled back.
    /// </summary>
    public async Task<UploadSessionRow> AppendAsync(AuthenticatedUser user, string id, long offset, IUploadBody body)
    {
        var cancellationToken = body.Aborted;
        var row = await GetOwnAsync(user, id, cancellationToken);
        var gate = Lock(row.Id);
        if (!await gate.WaitAsync(0, cancellationToken))
        {
            throw Conflict("Another request is writing to this upload", row.Received);
        }
        try
        {
            row = await GetOwnAsync(user, id, cancellationToken);
            var path = TempFile(row.Id);
            if (!File.Exists(path))
            {
                await RemoveSessionAsync(row.Id);
                throw ServiceException.NotFound("The upload's data is gone; start again");
            }
            var length = new FileInfo(path).Length;
            if (length < row.Received)
            {
                // The temp file lost data (crash before the last write reached the disk): resume from what is there
                await uploads.SetReceivedAsync(row.Id, length, cancellationToken);
                row = row with { Received = length };
            }
            if (offset != row.Received)
            {
                throw Conflict($"Expected offset {row.Received}", row.Received);
            }
            var remaining = row.Size - row.Received;
            var declared = body.Length;
            if (declared > ChunkBytes)
            {
                throw new ServiceException(ServiceError.PayloadTooLarge, $"Chunks are limited to {ChunkBytes} bytes") { Headers = OffsetHeaders(row.Received) };
            }
            if (declared > remaining)
            {
                throw new ServiceException(ServiceError.PayloadTooLarge, "More bytes than the declared size") { Headers = OffsetHeaders(row.Received) };
            }
            if (disk.Available(paths.UploadsPath) < Math.Min(remaining, (long)ChunkBytes) + options.UploadReserveBytes)
            {
                throw new ServiceException(ServiceError.InsufficientStorage, "Not enough free disk space") { Headers = OffsetHeaders(row.Received) };
            }
            body.Limit(ChunkBytes);

            long written = 0;
            await using (var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
            {
                file.SetLength(row.Received);
                file.Position = row.Received;
                var buffer = new byte[CopyBufferBytes];
                ServiceException? failure = null;
                while (true)
                {
                    int read;
                    try
                    {
                        read = await body.ReadAsync(buffer);
                    }
                    catch (UploadBodyException exception)
                    {
                        // Over the chunk limit or malformed: nothing of this request is kept
                        file.SetLength(row.Received);
                        throw new ServiceException(exception.TooLarge ? ServiceError.PayloadTooLarge : ServiceError.BadRequest,
                            exception.TooLarge ? $"Chunks are limited to {ChunkBytes} bytes" : "Malformed request body")
                        {
                            Headers = OffsetHeaders(row.Received),
                        };
                    }
                    catch (Exception exception) when (exception is IOException or OperationCanceledException)
                    {
                        // The connection dropped: keep what arrived, the client resumes from there
                        break;
                    }
                    if (read == 0)
                    {
                        break;
                    }
                    if (written + read > remaining)
                    {
                        file.SetLength(row.Received);
                        throw new ServiceException(ServiceError.PayloadTooLarge, "More bytes than the declared size") { Headers = OffsetHeaders(row.Received) };
                    }
                    try
                    {
                        await file.WriteAsync(buffer.AsMemory(0, read), CancellationToken.None);
                    }
                    catch (IOException)
                    {
                        // Disk full or failing: keep the bytes written before
                        file.SetLength(row.Received + written);
                        failure = new ServiceException(ServiceError.InsufficientStorage, "The chunk could not be written (disk full?)")
                        {
                            Headers = OffsetHeaders(row.Received + written),
                        };
                        break;
                    }
                    written += read;
                }
                file.Flush(flushToDisk: true);
                await uploads.SetReceivedAsync(row.Id, row.Received + written, CancellationToken.None);
                if (failure is not null)
                {
                    throw failure;
                }
            }
            return row with { Received = row.Received + written, LastModified = clock.GetUtcNow().UtcDateTime };
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary><c>DELETE /uploads/{id}</c></summary>
    public async Task CancelAsync(AuthenticatedUser user, string id, CancellationToken cancellationToken)
    {
        var row = await GetOwnAsync(user, id, cancellationToken);
        await RemoveSessionAsync(row.Id);
        logger.LogInformation("Upload {Id} cancelled", row.Id);
    }

    /// <summary>
    /// <c>GET /uploads/{id}</c>: the session, or how its completion in the background went (an hour after it ended, or while the
    /// session lives)
    /// </summary>
    public async Task<UploadSession> StatusAsync(AuthenticatedUser user, string id, CancellationToken cancellationToken)
    {
        if (_outcomes.TryGetValue(id, out var outcome) && outcome.UserId == user.Id)
        {
            return outcome.Session;
        }
        return Describe(await GetOwnAsync(user, id, cancellationToken));
    }

    /// <summary>
    /// <c>POST /uploads/{id}/complete?background=true</c>: like <see cref="CompleteAsync"/>, but answers at once with the session in
    /// state <c>CHECKING</c>; the file is converted, identified and stored in the background (with placement <c>AUTO</c> that can take
    /// a while: a conversion, the barcode, the OCR, the catalogues), and <c>GET /uploads/{id}</c> tells how it ended. Asking again
    /// while it runs answers the same.
    /// </summary>
    public async Task<UploadSession> CompleteInBackgroundAsync(AuthenticatedUser user, string id, CancellationToken cancellationToken)
    {
        if (_outcomes.TryGetValue(id, out var running) && running.UserId == user.Id && running.Finished is null)
        {
            return running.Session;
        }
        var row = await GetOwnAsync(user, id, cancellationToken);
        if (row.Received != row.Size)
        {
            throw Conflict($"The upload is incomplete: {row.Received} of {row.Size} bytes received", row.Received);
        }
        var checking = Describe(row) with { State = UploadStates.Checking };
        if (!_outcomes.TryAdd(id, new BackgroundOutcome(user.Id, checking, null)))
        {
            if (_outcomes.TryGetValue(id, out var other) && other.UserId == user.Id && other.Finished is null)
            {
                return other.Session;
            }
            _outcomes[id] = new BackgroundOutcome(user.Id, checking, null);
        }
        _ = Task.Run(async () =>
        {
            UploadSession ended;
            try
            {
                var book = await CompleteAsync(user, id, CancellationToken.None);
                ended = checking with { State = UploadStates.Stored, BookId = book.Id, Offset = checking.Size };
            }
            catch (Exception exception)
            {
                if (exception is not ServiceException)
                {
                    logger.LogError(exception, "Upload {Id} could not be stored", id);
                }
                ended = checking with { State = UploadStates.Failed, Error = exception is ServiceException ? exception.Message : "The file could not be stored" };
            }
            _outcomes[id] = new BackgroundOutcome(user.Id, ended, clock.GetUtcNow().UtcDateTime);
        }, CancellationToken.None);
        return checking;
    }

    /// <summary>
    /// <c>POST /uploads/{id}/complete</c>: verifies and stores the file. The session ends either way, except when the upload is
    /// incomplete (409), busy (409) or the server failed (5xx), so the client can retry.
    /// </summary>
    public async Task<Book> CompleteAsync(AuthenticatedUser user, string id, CancellationToken cancellationToken)
    {
        var row = await GetOwnAsync(user, id, cancellationToken);
        var gate = Lock(row.Id);
        if (!await gate.WaitAsync(0, cancellationToken))
        {
            throw Conflict("Another request is writing to this upload", row.Received);
        }
        var finished = false;
        try
        {
            row = await GetOwnAsync(user, id, cancellationToken);
            if (row.Received != row.Size)
            {
                throw Conflict($"The upload is incomplete: {row.Received} of {row.Size} bytes received", row.Received);
            }
            var path = TempFile(row.Id);
            try
            {
                // Everything is checked again: access, roles and the library may have changed since the session started
                var target = await ResolveTargetAsync(user, row.LibraryId, row.Series, row.FileName, row.ReplacesBookId,
                    row.Placement ?? (row.Series is null ? UploadPlacements.Auto : UploadPlacements.Series), cancellationToken, sanitized: true);
                var result = await StoreAsync(user, target, path, row.Size, row.Xxh128, cancellationToken);
                finished = true;
                return result;
            }
            catch (ServiceException exception) when (exception.Status is >= 400 and < 500 and not 409 and not 429 and not 401)
            {
                finished = true;
                throw;
            }
            catch (ServiceException exception) when (exception.Status == 409 && exception.Headers is null)
            {
                // A name conflict or a read-only library: retrying the same session cannot succeed
                finished = true;
                throw;
            }
        }
        finally
        {
            gate.Release();
            if (finished)
            {
                await RemoveSessionAsync(row.Id);
            }
        }
    }

    /// <summary>
    /// <c>POST /libraries/{id}/books</c> (multipart, <c>series</c> and <c>file</c>): the one-request path for small files and tools.
    /// The file part is streamed to one temp file, then goes through the same pipeline as a completed session.
    /// </summary>
    public async Task<Book> UploadDirectAsync(AuthenticatedUser user, string libraryId, IUploadBody body)
    {
        var cancellationToken = body.Aborted;
        if (body.Length is not { } length)
        {
            throw new ServiceException(ServiceError.LengthRequired, "Content-Length is required");
        }
        if (length > MaxBytes + 64 * 1024)
        {
            throw new ServiceException(ServiceError.PayloadTooLarge, $"Files are limited to {MaxBytes} bytes");
        }
        body.Limit(MaxBytes + 64 * 1024);
        // Library, role and space are checked before reading the body
        var library = await WritableLibraryAsync(user, libraryId, cancellationToken);
        CheckSpace(library, length);
        if (_directUploads.AddOrUpdate(user.Id, 1, (_, count) => count + 1) > Math.Max(1, options.UploadSessionsPerUser))
        {
            Release(user.Id);
            throw new ServiceException(ServiceError.TooManyRequests, $"At most {options.UploadSessionsPerUser} uploads per user at a time");
        }
        var path = Path.Join(paths.UploadsPath, "direct-" + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            var form = await body.ReadFormAsync(path, MaxBytes, CreateTempFile);
            var target = await ResolveTargetAsync(user, libraryId, form.Series, form.FileName ?? "", form.ReplacesBookId, form.Placement, cancellationToken);
            return await StoreAsync(user, target, path, form.Size, form.Xxh128, cancellationToken);
        }
        finally
        {
            Release(user.Id);
            TryDelete(path);
        }

        void Release(string userId)
        {
            if (_directUploads.AddOrUpdate(userId, 0, (_, count) => count - 1) <= 0)
            {
                _directUploads.TryRemove(new KeyValuePair<string, int>(userId, 0));
            }
        }
    }

    /// <summary>Deletes a session and its temp file</summary>
    public async Task RemoveSessionAsync(string id)
    {
        await uploads.DeleteAsync(id, CancellationToken.None);
        TryDelete(TempFile(id));
        _sessionLocks.TryRemove(id, out _);
    }

    /// <summary>Removes expired sessions and temp files without a session (at startup every orphan, later those older than an hour)</summary>
    public async Task SweepAsync(bool startup, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var (id, outcome) in _outcomes)
        {
            if (outcome.Finished is { } finished && now - finished > TimeSpan.FromHours(1))
            {
                _outcomes.TryRemove(id, out _);
            }
        }
        foreach (var expired in await uploads.DeleteExpiredAsync(now - Idle, cancellationToken))
        {
            TryDelete(TempFile(expired));
            _sessionLocks.TryRemove(expired, out _);
            logger.LogInformation("Upload {Id} expired", expired);
        }
        var ids = await uploads.ListIdsAsync(cancellationToken);
        foreach (var file in new DirectoryInfo(paths.UploadsPath).EnumerateFiles())
        {
            var name = file.Name;
            var session = name.EndsWith(".part", StringComparison.Ordinal) ? name[..^5] : null;
            if (session is not null && ids.Contains(session))
            {
                continue;
            }
            // A direct upload in progress has a young temp file
            if (startup || now - file.LastWriteTimeUtc > TimeSpan.FromHours(1))
            {
                TryDelete(file.FullName);
            }
        }
    }

    /// <summary>The verification and storing pipeline shared by sessions and direct uploads</summary>
    private async Task<Book> StoreAsync(AuthenticatedUser user, UploadTarget target, string path, long size, string? hash, CancellationToken cancellationToken)
    {
        await _workers.WaitAsync(cancellationToken);
        try
        {
            var (format, analysis) = await CheckFileAsync(target.Library, path, size, hash, cancellationToken);
            if (target.Placement == UploadPlacements.Auto)
            {
                return await StoreDetectedAsync(user, target, path, hash, format, analysis, cancellationToken);
            }
            // Never over an existing file. A replacement whose name is taken (e.g. by the original it replaces, in the same
            // folder) gets a free name ("Name (2)"); a plain upload with a taken name is refused.
            var library = target.Library;
            // SERIES (and a replacement): the series named; ONESHOT: the one-shots folder (AUTO: StoreDetectedAsync). Never the write
            // folder's root, except for a replacement of a one-shot there
            var (folder, baseName, numbered) = target.Placement switch
            {
                UploadPlacements.Series => (SeriesFolder(target), target.BaseName, target.Replaces is not null),
                _ => (OneshotFolder(library, target.BaseName), target.BaseName, false),
            };
            var destination = Place(library, NewSeriesFolder(library, folder, analysis), baseName, FileNameSanitizer.ExtensionOf(format), path, numbered);

            return await RegisterAsync(user, target, destination, format, analysis.Pages.Count);
        }
        finally
        {
            _workers.Release();
        }
    }

    /// <summary>Registers a stored upload as a book of its library (the file is in the library already)</summary>
    private async Task<Book> RegisterAsync(AuthenticatedUser user, UploadTarget target, string destination, BookFormat format, int pages, string? receivedHash = null)
    {
        var library = target.Library;
        // From here the file is in the library; the database follows (a crash now is repaired by the next scan)
        var registered = await seriesScanner.ScanFileAsync(library, destination, CancellationToken.None)
            ?? throw new InvalidOperationException("The stored file was not registered");
        // A replacement supersedes the original: hidden while this book lives, its place, edited metadata, read progress and
        // read list memberships carried over (IUploadRepository.RecordUploadAsync)
        await uploads.RecordUploadAsync(registered.BookId, user.Id, target.Replaces?.BookId, pages, receivedHash, CancellationToken.None);
        QueueFollowUps(library);
        logger.LogInformation("Upload by {User} stored as book {Book} in library {Library} ({Format}, {Pages} pages)",
            user.Id, registered.BookId, library.Name, format, pages);
        return await books.GetAsync(registered.BookId, user.Id, user.Access, CancellationToken.None)
            ?? await books.GetAsync(registered.BookId, user.Id, LibraryAccess.System, CancellationToken.None)
            ?? throw new InvalidOperationException("The stored book is gone");
    }

    /// <summary>
    /// Placement <c>AUTO</c>, the steps of a file of an import folder (docs/imports.md): converted to CBZ first when the library
    /// converts it (then only the CBZ is stored), its series worked out from ComicInfo.xml, EPUB metadata, the file name, the barcode,
    /// the imprint-page OCR and the catalogues (as far as the library allows them; barcode and OCR read the CBZ), the gaps of its
    /// ComicInfo.xml filled, then stored. An existing series it clearly belongs to takes it (also when its number is taken or unknown:
    /// the user chose to upload it), a new series only when two sources agree; the file is then named after the series
    /// ("Series 05 - Title", a taken name gets a free one). Anything else is a one-shot. The caller holds a worker slot.
    /// </summary>
    private async Task<Book> StoreDetectedAsync(AuthenticatedUser user, UploadTarget target, string path, string? hash, BookFormat format, BookAnalysis analysis,
        CancellationToken cancellationToken)
    {
        var library = target.Library;
        var work = Path.Join(paths.UploadsPath, $"convert-{Guid.NewGuid():N}.cbz");
        var filled = Path.Join(paths.UploadsPath, $"place-{Guid.NewGuid():N}.part");
        try
        {
            var scan = LibraryRoots.WriteFolder(library) is not null || library.Writable
                ? await preparer.ConvertAsync(library, path, format, analysis, work, $"Upload {target.BaseName}", cancellationToken)
                : null;
            var rules = NamingRules.For(library.NamingLanguages);
            var clues = (await identifier.CluesAsync(library, path, target.BaseName, format, analysis, rules, isbnSources: true, cancellationToken, scan))
                .Where(clue => !string.IsNullOrWhiteSpace(clue.Series) || clue.Number is not null || clue.Title is not null || clue.Isbn is not null)
                .ToList();
            var plan = await identifier.PlanAsync(library, clues, target.BaseName, rules, cancellationToken);
            var isbn = clues.Select(clue => clue.Isbn).FirstOrDefault(value => value is not null);
            var place = plan.Target is { } planned
                && (plan.Sure || (planned.SeriesId is not null && plan.Reason is ImportReasons.NumberTaken or ImportReasons.NoNumber))
                ? planned
                : null;
            var (folder, baseName, numbered) = place is not null
                ? (place.Folder, FileNameSanitizer.Sanitize(place.FileName, "Book"), true)
                : (OneshotFolder(library, target.BaseName), target.BaseName, false);
            var gaps = new ComicInfoGaps(place?.Series, place?.Number, place?.Title, isbn, analysis.Pages.Count);
            var source = scan?.Path ?? path;
            var from = await preparer.TryWriteFilledAsync(source, gaps, filled, cancellationToken) ? filled : source;
            var storedFormat = scan is null ? format : BookFormat.Cbz;
            // the stored file is not the one that arrived: remember the uploaded one's hash, so the client's file is still recognized
            var receivedHash = from == path ? null : hash ?? await comicFiles.ComputeHashAsync(path, cancellationToken);
            var destination = Place(library, NewSeriesFolder(library, folder, analysis), baseName, FileNameSanitizer.ExtensionOf(storedFormat), from, numbered);
            return await RegisterAsync(user, target, destination, storedFormat, analysis.Pages.Count, receivedHash);
        }
        finally
        {
            TryDelete(work);
            TryDelete(filled);
        }
    }

    /// <summary>
    /// Stores a book file a sync downloaded from another server (docs/remote-sync.md) into <paramref name="library"/>'s write folder,
    /// with the same checks as an upload (size, hash, format, readable archive, no decompression bomb). <paramref name="series"/> is
    /// the remote series folder name (joining a local series of that name), null for a one-shot; <paramref name="seriesUrl"/> instead
    /// names a local series of the library to join (its folder, relative to the root or write folder, is used in the write folder). A
    /// taken name gets a free one ("Name (2)"). The book is not recorded as anyone's upload. Returns the new book's and its series' ids.
    /// </summary>
    public async Task<(string BookId, string SeriesId)> StoreSyncedAsync(Library library, string? series, string? seriesUrl, string fileName, string path, long size, string? hash,
        CancellationToken cancellationToken)
    {
        await _workers.WaitAsync(cancellationToken);
        try
        {
            if (LibraryRoots.WriteFolder(library) is null || library.Unavailable)
            {
                throw new ServiceException(ServiceError.Conflict, "The library has no write folder, or its folder is unavailable");
            }
            var (format, analysis) = await CheckFileAsync(library, path, size, hash, cancellationToken);
            string? folder = null;
            if (seriesUrl is not null && RelativeSeriesFolder(library, seriesUrl) is { } joined)
            {
                folder = joined;
            }
            else if (!string.IsNullOrWhiteSpace(series))
            {
                folder = FileNameSanitizer.Sanitize(series, "Synced");
                if (await uploads.FindSeriesUrlAsync(library.Id, folder, cancellationToken) is { } namedUrl && RelativeSeriesFolder(library, namedUrl) is { } relative)
                {
                    folder = relative;
                }
            }
            var baseName = FileNameSanitizer.BookBaseName(fileName, "Book");
            folder ??= await FolderWithoutSeriesAsync(library, analysis, baseName, cancellationToken);
            var destination = Place(library, NewSeriesFolder(library, folder, analysis), baseName, FileNameSanitizer.ExtensionOf(format), path, numbered: true);
            var registered = await seriesScanner.ScanFileAsync(library, destination, CancellationToken.None)
                ?? throw new InvalidOperationException("The stored file was not registered");
            QueueFollowUps(library);
            logger.LogInformation("Synced file stored as book {Book} in library {Library} ({Format}, {Pages} pages)", registered.BookId, library.Name, format, analysis.Pages.Count);
            return registered;
        }
        finally
        {
            _workers.Release();
        }
    }

    /// <summary>
    /// Stores a file of an import folder (docs/imports.md), copied to <paramref name="path"/> outside the libraries, into
    /// <paramref name="library"/>'s write folder: in <paramref name="folder"/> (relative to the write folder, '/' separated, each
    /// component sanitized), named <paramref name="baseName"/> plus the extension of its format, with the same checks as an upload.
    /// A taken name is refused (409), never replaced; with <paramref name="numbered"/> (a better copy that replaces a book) it gets a free
    /// one ("Name (2)"). Returns the new book's id and the stored file's path.
    /// </summary>
    public async Task<(string BookId, string Path)> StoreImportedAsync(Library library, string folder, string baseName, string path, long size, string hash,
        CancellationToken cancellationToken, bool numbered = false)
    {
        await _workers.WaitAsync(cancellationToken);
        try
        {
            if (LibraryRoots.WriteFolder(library) is null || library.Unavailable)
            {
                throw new ServiceException(ServiceError.Conflict, "The library has no write folder, or its folder is unavailable");
            }
            var (format, analysis) = await CheckFileAsync(library, path, size, hash, cancellationToken);
            var components = folder.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(component => FileNameSanitizer.Sanitize(component, "Imported"));
            var destination = Place(library, NewSeriesFolder(library, string.Join('/', components), analysis), FileNameSanitizer.Sanitize(baseName, "Book"), FileNameSanitizer.ExtensionOf(format), path,
                numbered);
            var registered = await seriesScanner.ScanFileAsync(library, destination, CancellationToken.None)
                ?? throw new InvalidOperationException("The stored file was not registered");
            QueueFollowUps(library);
            logger.LogInformation("Imported file stored as book {Book} in library {Library} ({Format}, {Pages} pages)", registered.BookId, library.Name, format,
                analysis.Pages.Count);
            return (registered.BookId, destination);
        }
        finally
        {
            _workers.Release();
        }
    }

    /// <summary>Length, hash, format and readability of a finished file (throws <see cref="ServiceException"/>)</summary>
    private async Task<(BookFormat Format, BookAnalysis Analysis)> CheckFileAsync(Library library, string path, long size, string? hash, CancellationToken cancellationToken)
    {
        var length = new FileInfo(path).Length;
        if (length != size)
        {
            throw new ServiceException(ServiceError.UnprocessableEntity, $"The file has {length} bytes, not the declared {size}");
        }
        if (hash is not null && await comicFiles.ComputeHashAsync(path, cancellationToken) != hash)
        {
            throw new ServiceException(ServiceError.UnprocessableEntity, "The file's XXH128 does not match: the upload is corrupt");
        }
        var format = comicFiles.DetectFormat(path)?.Format
            ?? throw new ServiceException(ServiceError.UnsupportedMediaType, "Not a supported book format (CBZ, CBR, CB7, CBT, PDF, EPUB, ACBF)");
        CheckAccepted(library, format);
        // a PDF through PDFium: its pages and content kind (a comic PDF is converted before it is placed)
        var analysis = await preparer.AnalyzeAsync(path, cancellationToken);
        Verify(analysis, format, size);
        return (format, analysis);
    }

    /// <summary>
    /// Moves the file into <paramref name="folderPath"/> of the folder the library's new books go to; with <paramref name="numbered"/> a taken name gets a free one.
    /// The stored file is then dropped from the operating system's cache: the upload, the hash and the check read all of it (and a
    /// move to another volume copies it), which Docker and Synology would count as the container's memory.
    /// </summary>
    private string Place(Library library, string? folderPath, string baseName, string extension, string path, bool numbered)
    {
        try
        {
            using var folder = LibraryFiles.OpenSeriesFolder(library, folderPath);
            for (var attempt = 1; ; attempt++)
            {
                var destination = LibraryFiles.ResolveFile(library, folder.Path, Numbered(baseName, attempt) + extension);
                try
                {
                    LibraryFiles.MoveInto(library, path, destination, overwrite: false);
                    comicFiles.ForgetCachedFile(destination);
                    return destination;
                }
                catch (LibraryWriteException exception) when (exception.Conflict && numbered && attempt < MaxNameAttempts && File.Exists(path))
                {
                    // taken: try the next number
                }
            }
        }
        catch (LibraryWriteException exception)
        {
            throw exception.Conflict
                ? new ServiceException(ServiceError.Conflict, "A file with this name already exists in the series") { Code = NameTaken }
                : new ServiceException(ServiceError.Conflict, "The file cannot be stored there: " + exception.Message);
        }
    }

    /// <summary>
    /// The analysis and the hash of a stored book: one task per library, however many books an import or a series of uploads stores
    /// (the analysis takes every book not analyzed yet; a book stored while it runs queues the next one)
    /// </summary>
    private void QueueFollowUps(Library library)
    {
        queue.Enqueue(new AnalyzePendingTask(library.Id));
        if (library.HashFiles)
        {
            queue.Enqueue(new HashLibraryTask(library.Id));
        }
    }

    /// <summary>
    /// Archives must be readable comics. PDF and EPUB are accepted when readable (a comic EPUB) or unsupported here (PDFs are not
    /// rendered during an upload, text and DRM EPUBs are download-only); the scan of the stored file classifies them for real.
    /// Throws 422 when the file cannot be stored as a book.
    /// </summary>
    private static void Verify(BookAnalysis analysis, BookFormat format, long size)
    {
        if (Problem(analysis, format, size) is { } message)
        {
            throw new ServiceException(ServiceError.UnprocessableEntity, message);
        }
    }

    /// <summary>Why a file cannot be stored as a book (see <see cref="Verify"/>), in English; null when it can</summary>
    public static string? Problem(BookAnalysis analysis, BookFormat format, long size)
    {
        if (!BookFormats.IsComicArchive(format))
        {
            if (analysis.Status == MediaStatus.Ready
                || (analysis.Status == MediaStatus.Unsupported && analysis.Comment is MediaComments.UnsupportedMediaType or MediaComments.Encrypted))
            {
                return null;
            }
            return "The file is damaged";
        }
        var message = analysis.Comment switch
        {
            MediaComments.Encrypted => "Encrypted archives are not supported",
            MediaComments.MultiVolume => "Multi-volume archives are not supported",
            MediaComments.NoPages => "The archive contains no images",
            _ when analysis.Status != MediaStatus.Ready => "The archive is damaged",
            { } comment when comment.StartsWith(MediaComments.SomeEntriesFailed, StringComparison.Ordinal) =>
                "Some entries of the archive cannot be read (damaged, oversized or a decompression bomb)",
            _ => null,
        };
        if (message is not null)
        {
            return message;
        }
        // Comics are images, which hardly compress: an archive that unpacks to far more than its size is a bomb
        var unpacked = analysis.Pages.Sum(page => page.Size) + analysis.Files.Sum(file => file.Size);
        return unpacked > (size * 20) + (64L * 1024 * 1024) ? "The archive unpacks to far more than its size (a decompression bomb)" : null;
    }

    /// <summary>How many names a replacement tries ("Name", "Name (2)" ... "Name (99)") before giving up with 409</summary>
    private const int MaxNameAttempts = 99;

    /// <summary>The base name for the <paramref name="attempt"/>th try: the name itself, then "Name (2)", "Name (3)" ... (shortened to stay in the name limits)</summary>
    internal static string Numbered(string baseName, int attempt)
    {
        if (attempt <= 1)
        {
            return baseName;
        }
        var suffix = $" ({attempt.ToString(System.Globalization.CultureInfo.InvariantCulture)})";
        return FileNameSanitizer.Sanitize(baseName, "Book", FileNameSanitizer.MaxLength - suffix.Length) + suffix;
    }

    /// <summary>
    /// The series folder of a new book that came without a series (an upload without one, a remote one-shot): the library's
    /// one-shots folder when it has one, else the series its ComicInfo.xml names, else the series its file name starts with
    /// ("Asterix 05 - …"), else a folder named after the book itself. An existing series of that name (also in a sub-folder) is
    /// joined. So nothing lands in the write folder's root.
    /// </summary>
    private async Task<string> FolderWithoutSeriesAsync(Library library, BookAnalysis analysis, string baseName, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(library.OneshotsDirectory))
        {
            return FileNameSanitizer.Sanitize(library.OneshotsDirectory, "_oneshots");
        }
        var rules = NamingRules.For(library.NamingLanguages);
        var name = new[]
            {
                analysis.ComicInfo?.Series,
                BookNameParser.Parse(baseName, rules).Series,
                baseName,
            }
            .Select(candidate => string.IsNullOrWhiteSpace(candidate) ? null : SeriesNameChooser.WithoutStatusTags(candidate.Trim()).Trim())
            .First(candidate => !string.IsNullOrEmpty(candidate))!;
        var folder = FileNameSanitizer.Sanitize(name, "Book");
        return await uploads.FindSeriesUrlAsync(library.Id, folder, cancellationToken) is { } url && RelativeSeriesFolder(library, url) is { } relative
            ? relative
            : folder;
    }

    /// <summary>
    /// Where the folder of a new series goes in a library sorted by author (<see cref="FolderTarget.AuthorSeries"/>): into the folder of the
    /// writer its file names. Without one it goes to the top, and "Arrange files" offers the move once a catalogue knew the writer. A folder
    /// that is there already stays.
    /// </summary>
    private static string? NewSeriesFolder(Library library, string? folder, BookAnalysis analysis)
    {
        if (library.FolderTarget != FolderTarget.AuthorSeries || string.IsNullOrEmpty(folder) || folder.Contains('/')
            || string.Equals(folder, library.OneshotsDirectory, StringComparison.OrdinalIgnoreCase)
            || analysis.ComicInfo is not { } info
            || ComicInfoMapping.ToBookMetadata(info).Authors?.FirstOrDefault(author => author.Role == "writer")?.Name is not { } writer)
        {
            return folder;
        }
        var folders = LibraryFolders.Of(library);
        if (folders.HasSeriesFolder(Path.Join(folders.Root, folder)))
        {
            return folder;
        }
        var top = new[] { folders.Root, folders.Write }.Where(Directory.Exists).SelectMany(path => Directory.EnumerateDirectories(path!)).Select(path => Path.GetFileName(path)!)
            .Where(name => !name.StartsWith('.'));
        return FolderPlanner.AuthorFolder(library.FolderRules, top, writer) is { } author ? author + "/" + folder : folder;
    }

    /// <summary>The folder of a one-shot upload: the library's one-shots folder, else a folder named after the book (never the root)</summary>
    private static string OneshotFolder(Library library, string baseName) =>
        string.IsNullOrEmpty(library.OneshotsDirectory)
            ? FileNameSanitizer.Sanitize(baseName, "Book")
            : FileNameSanitizer.Sanitize(library.OneshotsDirectory, "_oneshots");

    /// <summary>The folder (in the write folder) an upload with placement <c>SERIES</c> goes to: its series (a replacement of a one-shot: the one-shots folder or the root)</summary>
    private static string? SeriesFolder(UploadTarget target) =>
        target.Series ?? (string.IsNullOrEmpty(target.Library.OneshotsDirectory) ? null : FileNameSanitizer.Sanitize(target.Library.OneshotsDirectory, "_oneshots"));

    /// <summary>
    /// The folder of a series relative to the library folder it lies in (root or write folder), '/' separated, every component a
    /// sanitized name; null when it lies in neither or a component would change by sanitizing
    /// </summary>
    internal static string? RelativeSeriesFolder(Library library, string seriesUrl)
    {
        foreach (var folder in new[] { library.Root, library.WritePath })
        {
            if (string.IsNullOrEmpty(folder) || !PathSafety.IsUnder(seriesUrl, folder))
            {
                continue;
            }
            var relative = Path.GetRelativePath(folder, seriesUrl).Replace('\\', '/');
            var components = relative.Split('/');
            if (relative == "." || components.Any(component => component is "" or "." or ".." || FileNameSanitizer.Sanitize(component, "_") != component))
            {
                return null;
            }
            return relative;
        }
        return null;
    }

    private void CheckFreeName(UploadTarget target, BookFormat format)
    {
        if (target.Replaces is not null || target.Placement != UploadPlacements.Series)
        {
            // a replacement takes a free name when its name is taken
            return;
        }
        try
        {
            // also in the write folder of a writable library: a book that still lies there has the name too
            string[] roots = [LibraryFiles.BooksRoot(target.Library), LibraryFiles.WritableRoot(target.Library)];
            if (roots.Any(root => File.Exists(Path.Join(root, SeriesFolder(target) ?? "", target.BaseName + FileNameSanitizer.ExtensionOf(format)))))
            {
                throw new ServiceException(ServiceError.Conflict, "A file with this name already exists in the series") { Code = NameTaken };
            }
        }
        catch (LibraryWriteException exception)
        {
            throw new ServiceException(ServiceError.Conflict, exception.Message);
        }
    }

    private static void CheckAccepted(Library library, BookFormat format)
    {
        var accepted = format switch
        {
            BookFormat.Pdf => library.ScanPdf,
            BookFormat.Epub => library.ScanEpub,
            _ => library.ScanCbx,
        };
        if (!accepted)
        {
            throw new ServiceException(ServiceError.UnsupportedMediaType, $"The library does not accept {format} files");
        }
    }

    private void CheckSpace(Library library, long size)
    {
        var needed = size + Math.Max(0, options.UploadReserveBytes);
        if (disk.Available(paths.UploadsPath) < needed || disk.Available(LibraryRoots.BooksFolder(library) ?? library.Root) < needed)
        {
            throw new ServiceException(ServiceError.InsufficientStorage, "Not enough free disk space for this file");
        }
    }

    /// <summary>A library with a write folder the caller can see and may upload to</summary>
    private async Task<Library> WritableLibraryAsync(AuthenticatedUser user, string? libraryId, CancellationToken cancellationToken)
    {
        if (!MayUpload(user))
        {
            throw ServiceException.Forbidden();
        }
        if (string.IsNullOrEmpty(libraryId) || !IsId(libraryId) || await libraries.GetAsync(libraryId, user.Access, cancellationToken) is not { } library)
        {
            throw ServiceException.NotFound("Unknown library");
        }
        if (LibraryRoots.WriteFolder(library) is null)
        {
            throw new ServiceException(ServiceError.Conflict, "The library is read-only and has no write folder");
        }
        if (library.Unavailable)
        {
            throw new ServiceException(ServiceError.Conflict, "The library's folder is unavailable");
        }
        return library;
    }

    /// <summary>
    /// Where an upload goes. With <paramref name="replacesBookId"/> (only with the BOOK_REPLACE role, admins always) the upload becomes
    /// a new book that supersedes that book, in any library: the original's file is never changed or deleted, only hidden. The new
    /// book goes into the write folder of library <paramref name="libraryId"/> (default: the original's library when it has one) and the
    /// series folder <paramref name="series"/> (default: the original's folder name). The book is identified by its id only, never
    /// by a file name. Names are sanitized here unless already <paramref name="sanitized"/> (stored sessions).
    /// </summary>
    private async Task<UploadTarget> ResolveTargetAsync(AuthenticatedUser user, string? libraryId, string? series, string fileName, string? replacesBookId,
        string? placement, CancellationToken cancellationToken, bool sanitized = false)
    {
        if (placement is not null && !UploadPlacements.All.Contains(placement))
        {
            throw ServiceException.BadRequest($"placement must be one of {string.Join(", ", UploadPlacements.All)}");
        }
        if (!MayUpload(user))
        {
            throw ServiceException.Forbidden();
        }
        BookFileState? replaces = null;
        if (!string.IsNullOrEmpty(replacesBookId))
        {
            // Checked before the book is looked up (no hint whether it exists); again at complete, the role may be gone by then
            if (!MayReplace(user))
            {
                throw new ServiceException(ServiceError.Forbidden, $"Replacing a book needs the {UserRoles.BookReplace} role");
            }
            replaces = (IsId(replacesBookId) ? await uploads.GetFileStateAsync(replacesBookId, user.Access, cancellationToken) : null)
                ?? throw ServiceException.NotFound("Unknown book");
            if (await uploads.FindLiveReplacementAsync(replaces.BookId, cancellationToken) is { } existing)
            {
                throw new ServiceException(ServiceError.Conflict, $"The book is already replaced by {existing}: replace that one instead");
            }
            if (string.IsNullOrEmpty(libraryId))
            {
                libraryId = replaces.Writable
                    ? replaces.LibraryId
                    : throw ServiceException.BadRequest("libraryId (a library that takes uploads) is required: the book to replace is in a read-only library without a write folder");
            }
            if (string.IsNullOrWhiteSpace(series))
            {
                // Default: the folder name of the original's series (its file may lie elsewhere, docs/loose-books.md)
                series = (await books.GetAsync(replaces.BookId, user.Id, LibraryAccess.All, cancellationToken)) is { Oneshot: false }
                    ? Path.GetFileName(replaces.SeriesUrl)
                    : null;
            }
        }
        var library = await WritableLibraryAsync(user, libraryId, cancellationToken);
        // a replacement goes where its original's series is; otherwise a named series is SERIES and no series is AUTO by default
        placement = replaces is not null ? UploadPlacements.Series
            : placement ?? (string.IsNullOrWhiteSpace(series) ? UploadPlacements.Auto : UploadPlacements.Series);
        if (placement == UploadPlacements.Series && replaces is null && string.IsNullOrWhiteSpace(series))
        {
            throw ServiceException.BadRequest("series is required for placement SERIES");
        }
        if (placement != UploadPlacements.Series)
        {
            series = null;
        }
        string? folder;
        string baseName;
        if (sanitized)
        {
            folder = series;
            baseName = fileName;
        }
        else
        {
            folder = string.IsNullOrWhiteSpace(series) ? null : FileNameSanitizer.Sanitize(series, "Uploads");
            baseName = FileNameSanitizer.BookBaseName(fileName, "Book");
            if (folder is not null && await uploads.FindSeriesUrlAsync(library.Id, folder, cancellationToken) is { } seriesUrl
                && RelativeSeriesFolder(library, seriesUrl) is { } relative)
            {
                // an existing series in a sub-folder: the same place in the write folder, so the book joins that series
                folder = relative;
            }
        }
        return new UploadTarget(library, folder, baseName, replaces, placement);
    }

    private SemaphoreSlim Lock(string id) => _sessionLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));

    private static ServiceException Conflict(string message, long offset) => new(ServiceError.Conflict, message) { Headers = OffsetHeaders(offset) };

    public static Dictionary<string, string> OffsetHeaders(long offset) =>
        new(StringComparer.Ordinal) { [OffsetHeader] = offset.ToString(System.Globalization.CultureInfo.InvariantCulture) };

    /// <summary>Ids are TSIDs: never used in a path unless they are letters and digits</summary>
    public static bool IsId(string id) => id.Length is > 0 and <= 32 && id.All(char.IsAsciiLetterOrDigit);

    /// <summary>A new temp file, mode 600 (created with that mode, never readable by others even for a moment)</summary>
    private static FileStream CreateTempFile(string path)
    {
        var settings = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows())
        {
            settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        return new FileStream(path, settings);
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not delete the upload temp file {File}: {Reason}", Path.GetFileName(path), exception.Message);
        }
    }
}
