using System.Globalization;
using System.Net;
using Microsoft.JSInterop;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Services;

public enum UploadState
{
    Queued,
    Uploading,
    Paused,
    Verifying,

    /// <summary>Received whole; the server converts, identifies and stores it (placement AUTO)</summary>
    Checking,
    Done,
    Failed,
}

/// <summary>One file in the upload queue (the bytes stay in the browser's File object, see wwwroot/js/upload.js)</summary>
public sealed class UploadItem
{
    public required string Key { get; init; }
    public required string FileName { get; init; }
    public required long Size { get; init; }
    public required string LibraryId { get; init; }
    public string? Series { get; init; }
    public string? ReplacesBookId { get; init; }

    /// <summary>Where the book goes (<see cref="UploadPlacements"/>; null for a replacement)</summary>
    public string? Placement { get; init; }
    public UploadState State { get; internal set; } = UploadState.Queued;
    public long Sent { get; internal set; }
    public string? Error { get; internal set; }

    /// <summary>False when retrying cannot help (the file itself was refused); the user has to pick another file</summary>
    public bool CanRetry { get; internal set; }
    public string? SessionId { get; internal set; }
    public BookDto? Book { get; internal set; }
    internal bool PauseRequested { get; set; }

    public bool Active => State is UploadState.Queued or UploadState.Uploading or UploadState.Verifying or UploadState.Checking;
}

/// <summary>
/// The upload queue. Registered as a scoped service, which in Blazor WebAssembly lives as long as the app: uploads keep
/// running while the user browses. Files are sent one or two at a time (the server limits sessions per user), each in
/// chunks from the browser's File object, never read whole into memory.
/// </summary>
public sealed class UploadQueue(ApiClient api, Interop interop) : IAsyncDisposable
{
    /// <summary>Formats the server can store (it checks the content too; this only saves a pointless upload)</summary>
    public static readonly string[] Extensions = [".cbz", ".zip", ".cbr", ".rar", ".cb7", ".7z", ".cbt", ".tar", ".pdf", ".epub"];

    private const int MaxNetworkRetries = 5;
    private readonly List<UploadItem> _items = [];
    private Task<IJSObjectReference?>? _module;
    private DotNetObjectReference<UploadQueue>? _self;
    private UploadCapabilitiesDto? _capabilities;
    private bool _warning;

    public IReadOnlyList<UploadItem> Items => _items;

    public bool HasActive => _items.Any(i => i.Active);

    /// <summary>Raised on every change of the queue (progress included)</summary>
    public event Action? Changed;

    /// <summary>The server's upload limits and the libraries the user can upload to; null when uploads are not available</summary>
    public async Task<UploadCapabilitiesDto?> CapabilitiesAsync(bool reload = false)
    {
        if (_capabilities is null || reload)
        {
            try
            {
                _capabilities = (await api.CapabilitiesAsync())?.Uploads;
            }
            catch (Exception e) when (e is ApiException or HttpRequestException)
            {
                return _capabilities;
            }
        }
        return _capabilities;
    }

    public Task<IJSObjectReference?> ModuleAsync() => _module ??= LoadAsync();

    private async Task<IJSObjectReference?> LoadAsync()
    {
        var module = await interop.ImportAsync("./js/upload.js");
        if (module is null)
        {
            _module = null;
        }
        return module;
    }

    /// <summary>Adds picked files; files the server would refuse anyway fail at once with a clear reason</summary>
    public void Add(IEnumerable<PickedFile> files, string libraryId, string? series, string? replacesBookId, string? placement = null)
    {
        foreach (var file in files)
        {
            var item = new UploadItem
            {
                Key = file.Key, FileName = file.Name, Size = file.Size, LibraryId = libraryId,
                Series = string.IsNullOrWhiteSpace(series) || placement is UploadPlacements.Auto or UploadPlacements.Oneshot ? null : series.Trim(),
                ReplacesBookId = replacesBookId, Placement = replacesBookId is null ? placement : null,
            };
            if (!Extensions.Any(e => file.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            {
                Fail(item, Text.UploadUnsupported, false);
            }
            else if (file.Size == 0)
            {
                Fail(item, Text.UploadEmpty, false);
            }
            else if (_capabilities is { } caps && file.Size > caps.MaxFileBytes)
            {
                Fail(item, Text.UploadTooLarge(caps.MaxFileBytes), false);
            }
            _items.Add(item);
            if (item.State == UploadState.Failed)
            {
                _ = ForgetFileAsync(item);
            }
        }
        Notify();
        Pump();
    }

    public async Task PauseAsync(UploadItem item)
    {
        if (item.State == UploadState.Queued)
        {
            item.State = UploadState.Paused;
            Notify();
            return;
        }
        if (item.State != UploadState.Uploading)
        {
            return;
        }
        item.PauseRequested = true;
        if (await ModuleAsync() is { } module)
        {
            await Interop.CallOnAsync(module, "pause", item.Key);
        }
    }

    public void Resume(UploadItem item)
    {
        if (item.State == UploadState.Paused || (item.State == UploadState.Failed && item.CanRetry))
        {
            item.State = UploadState.Queued;
            item.Error = null;
            Notify();
            Pump();
        }
    }

    /// <summary>Stops and forgets a file; the server deletes the bytes it has already received</summary>
    public async Task CancelAsync(UploadItem item)
    {
        item.PauseRequested = true;
        _items.Remove(item);
        await ForgetFileAsync(item);
        if (item.SessionId is { } id && item.State != UploadState.Done)
        {
            try
            {
                await api.CancelUploadAsync(id);
            }
            catch (HttpRequestException)
            {
                // the server's housekeeping removes it after the idle time
            }
        }
        Notify();
        Pump();
    }

    public void ClearFinished()
    {
        _items.RemoveAll(i => i.State == UploadState.Done || (i.State == UploadState.Failed && !i.CanRetry));
        Notify();
    }

    [JSInvokable]
    public void Progress(string key, long offset)
    {
        if (_items.FirstOrDefault(i => i.Key == key) is { } item && offset > item.Sent)
        {
            item.Sent = offset;
            Notify();
        }
    }

    private int Parallel => Math.Clamp(_capabilities?.MaxSessionsPerUser ?? 1, 1, 2);

    private void Pump()
    {
        while (_items.Count(i => i.State is UploadState.Uploading or UploadState.Verifying) < Parallel
            && _items.FirstOrDefault(i => i.State == UploadState.Queued) is { } next)
        {
            next.State = UploadState.Uploading;
            next.PauseRequested = false;
            _ = RunAsync(next);
        }
        UpdateWarning();
    }

    private async Task RunAsync(UploadItem item)
    {
        try
        {
            await UploadAsync(item);
        }
        catch (Exception e) when (e is ApiException or HttpRequestException or JSException or InvalidOperationException)
        {
            if (item.State is UploadState.Uploading or UploadState.Verifying)
            {
                Fail(item, Text.ErrorUnexpected, true);
            }
        }
        finally
        {
            if (item.State == UploadState.Failed && !item.CanRetry)
            {
                await ForgetFileAsync(item);
            }
            Notify();
            Pump();
        }
    }

    private async Task UploadAsync(UploadItem item)
    {
        await CapabilitiesAsync();
        var module = await ModuleAsync() ?? throw new InvalidOperationException("upload.js could not be loaded");
        _self ??= DotNetObjectReference.Create(this);
        var networkFailures = 0;
        while (true)
        {
            if (!_items.Contains(item))
            {
                return; // cancelled
            }
            var session = await SessionAsync(item);
            if (session is null)
            {
                return; // failed, reason set
            }
            item.Sent = session.Offset;
            Notify();
            if (session.Offset < session.Size)
            {
                var result = await SendAsync(module, item, session);
                if (!_items.Contains(item))
                {
                    return;
                }
                switch (result.Status)
                {
                    case 200:
                        item.Sent = result.Offset;
                        break;
                    case -1:
                        item.State = UploadState.Paused;
                        return;
                    case -2:
                        Fail(item, Text.UploadFileGone, false);
                        return;
                    case 0 or 500 or 502 or 503 or 504 when ++networkFailures <= MaxNetworkRetries:
                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 1 << networkFailures)));
                        continue; // the next round asks the server for its offset
                    case 409 when result.Offset >= 0 && ++networkFailures <= MaxNetworkRetries:
                        continue; // the server has another offset (an earlier chunk was lost or did arrive): resume from there
                    case 404:
                        item.SessionId = null;
                        Fail(item, Text.UploadExpired, true);
                        return;
                    default:
                        Fail(item, Text.UploadError((HttpStatusCode)Math.Max(0, result.Status), result.Message), result.Status is 0 or 409 or 429 or >= 500);
                        return;
                }
                if (item.PauseRequested)
                {
                    item.State = UploadState.Paused;
                    return;
                }
            }
            item.State = UploadState.Verifying;
            Notify();
            try
            {
                BookDto? book;
                if (item.Placement == UploadPlacements.Auto && item.ReplacesBookId is null)
                {
                    // converting, the barcode, the OCR and the catalogues can take longer than a request may wait
                    await api.CompleteUploadInBackgroundAsync(session.Id);
                    item.State = UploadState.Checking;
                    Notify();
                    book = await WaitForCheckAsync(item, session.Id);
                    if (book is null)
                    {
                        return;
                    }
                }
                else
                {
                    book = await api.CompleteUploadAsync(session.Id);
                }
                item.State = UploadState.Done;
                item.Book = book;
                item.SessionId = null;
                await ForgetFileAsync(item);
                return;
            }
            catch (ApiException e) when (e.Status == HttpStatusCode.Conflict && e.Message.Contains("incomplete", StringComparison.Ordinal)
                && ++networkFailures <= MaxNetworkRetries)
            {
                item.State = UploadState.Uploading;
                continue;
            }
            catch (ApiException e)
            {
                // the server keeps the session only when a retry can succeed (busy, too many, server error)
                var kept = e.Status is HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests || (int)e.Status >= 500;
                if (!kept || await api.UploadAsync(session.Id) is null)
                {
                    item.SessionId = null;
                }
                Fail(item, Text.UploadError(e.Status, e.Message), item.SessionId is not null);
                if (item.SessionId is null)
                {
                    await ForgetFileAsync(item);
                }
                return;
            }
            catch (HttpRequestException)
            {
                if (++networkFailures > MaxNetworkRetries)
                {
                    Fail(item, Text.ErrorNetwork, true);
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 1 << networkFailures)));
            }
        }
    }

    /// <summary>Sends the rest of the file through upload.js; a failing module counts as a network failure</summary>
    private async Task<SendResult> SendAsync(IJSObjectReference module, UploadItem item, UploadSessionDto session)
    {
        try
        {
            return SendResult.Parse(await module.InvokeAsync<string[]>("send", item.Key, $"api/stripwolf/v1/uploads/{ApiClient.Esc(session.Id)}",
                session.Offset, session.ChunkSize, _self));
        }
        catch (JSException)
        {
            return new SendResult(0, -1, "");
        }
    }

    /// <summary>The item's server session: the existing one (with the server's offset) or a new one; null after a failure</summary>
    private async Task<UploadSessionDto?> SessionAsync(UploadItem item)
    {
        if (item.SessionId is { } id)
        {
            try
            {
                if (await api.UploadAsync(id) is { } existing)
                {
                    return existing;
                }
            }
            catch (HttpRequestException)
            {
                Fail(item, Text.ErrorNetwork, true);
                return null;
            }
            item.SessionId = null; // expired or swept: start again
        }
        try
        {
            var created = await api.CreateUploadAsync(new UploadCreateDto
            {
                LibraryId = item.LibraryId, Series = item.Series, FileName = item.FileName, Size = item.Size, ReplacesBookId = item.ReplacesBookId, Placement = item.Placement,
            });
            item.SessionId = created.Id;
            return created;
        }
        catch (ApiException e)
        {
            Fail(item, Text.UploadError(e.Status, e.Message), e.Status is HttpStatusCode.TooManyRequests or HttpStatusCode.InsufficientStorage || (int)e.Status >= 500);
            if (!item.CanRetry)
            {
                await ForgetFileAsync(item);
            }
            return null;
        }
        catch (HttpRequestException)
        {
            Fail(item, Text.ErrorNetwork, true);
            return null;
        }
    }

    private static void Fail(UploadItem item, string message, bool canRetry)
    {
        item.State = UploadState.Failed;
        item.Error = message;
        item.CanRetry = canRetry;
    }

    private async Task ForgetFileAsync(UploadItem item)
    {
        if (await ModuleAsync() is { } module)
        {
            await Interop.CallOnAsync(module, "forget", item.Key);
        }
    }

    private void Notify()
    {
        UpdateWarning();
        Changed?.Invoke();
    }

    private void UpdateWarning()
    {
        var active = HasActive;
        if (active == _warning)
        {
            return;
        }
        _warning = active;
        _ = SetWarningAsync(active);
    }

    private async Task SetWarningAsync(bool on)
    {
        if (await ModuleAsync() is { } module)
        {
            await Interop.CallOnAsync(module, "setLeaveWarning", on);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _self?.Dispose();
        if (_module is { IsCompletedSuccessfully: true, Result: { } module })
        {
            try
            {
                await module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
            }
        }
    }

    /// <summary>
    /// Polls a background completion until the server stored the file (its book) or refused it (null, the item failed); a lost
    /// connection is retried, a forgotten session (the server restarted) fails the item so it can be uploaded again
    /// </summary>
    private async Task<BookDto?> WaitForCheckAsync(UploadItem item, string id)
    {
        var failures = 0;
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            UploadSessionDto? session;
            try
            {
                session = await api.UploadAsync(id);
            }
            catch (HttpRequestException) when (++failures <= MaxNetworkRetries * 4)
            {
                continue;
            }
            switch (session?.State)
            {
                case UploadStates.Stored when session.BookId is { } bookId:
                    return await api.BookAsync(bookId) ?? throw new ApiException(HttpStatusCode.NotFound, Text.UploadError(HttpStatusCode.NotFound, ""));
                case UploadStates.Checking:
                    continue;
                default:
                    item.SessionId = session is { State: UploadStates.Uploading } ? id : null;
                    Fail(item, session?.Error ?? Text.UploadError(HttpStatusCode.NotFound, ""), item.SessionId is not null);
                    if (item.SessionId is null)
                    {
                        await ForgetFileAsync(item);
                    }
                    return null;
            }
        }
    }

    private sealed record SendResult(int Status, long Offset, string Message)
    {
        public static SendResult Parse(string[] parts) =>
            new(parts.Length > 0 && int.TryParse(parts[0], CultureInfo.InvariantCulture, out var status) ? status : 0,
                parts.Length > 1 && long.TryParse(parts[1], CultureInfo.InvariantCulture, out var offset) ? offset : -1,
                parts.Length > 2 ? parts[2] : "");
    }
}

/// <summary>A file the browser registered in upload.js (the name is the user's, shown only as text)</summary>
public sealed record PickedFile(string Key, string Name, long Size);
