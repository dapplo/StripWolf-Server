using System.Net;
using System.Text.Json;
using Microsoft.JSInterop;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Keeps comics on this device for reading offline (js/offline.js, docs/client.md, "Reading offline"): the one open in the reader, and
/// the ones the user chose, one after the other while the site is open. The open book goes first.
/// </summary>
public sealed class OfflineBooks : IDisposable
{
    private const double BytesPerMegabyte = 1024 * 1024;

    /// <summary>How often a list of kept comics follows the pages coming in</summary>
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(1.5);

    private readonly Interop _interop;
    private readonly Prefs _prefs;
    private readonly ApiClient _api;
    private readonly Session _session;

    /// <summary>Books the server does not give (deleted, no longer allowed): not asked for again until the site is opened again</summary>
    private readonly HashSet<string> _skipped = new(StringComparer.Ordinal);

    private IJSObjectReference? _module;
    private string? _userId;
    private bool _reading;
    private bool _storing;

    public OfflineBooks(Interop interop, Prefs prefs, ApiClient api, Session session)
    {
        _interop = interop;
        _prefs = prefs;
        _api = api;
        _session = session;
        _session.Changed += OnSessionChanged;
        OnSessionChanged();
    }

    /// <summary>The chosen book that is being stored now</summary>
    public string? Current { get; private set; }

    /// <summary>What is on this device changed, or more of it arrived</summary>
    public event Action? Changed;

    private async Task<IJSObjectReference?> ModuleAsync() => _module ??= await _interop.ImportAsync("./js/offline.js");

    /// <summary>False without HTTPS and in browsers that cannot do it</summary>
    public async Task<bool> IsSupportedAsync() => await Interop.CallOnAsync<bool>(await ModuleAsync(), "isSupported");

    /// <summary>The comics on this device, and the ones that are to be stored</summary>
    public async Task<IReadOnlyList<OfflineBook>> ListAsync() =>
        await Interop.CallOnAsync<string>(await ModuleAsync(), "list") is { } json
            ? JsonSerializer.Deserialize(json, ClientJsonContext.Default.ListOfflineBook) ?? []
            : [];

    /// <summary>The numbers of the pages of this book that are on this device</summary>
    public async Task<IReadOnlyList<int>> StoredPagesAsync(BookDto book) =>
        await Interop.CallOnAsync<int[]>(await ModuleAsync(), "storedPages", book.Id, PageImages.Version(book)) ?? [];

    /// <summary>The bytes the browser still has for this site, null when it does not tell</summary>
    public async Task<long?> FreeAsync() => await Interop.CallOnAsync<double>(await ModuleAsync(), "free") is >= 1 and var bytes ? (long)bytes : null;

    // ---------- the book in the reader ----------

    /// <summary>Stores the open book in the background, from <paramref name="page"/> on; it stops when another book opens or at <see cref="StopReadingAsync"/></summary>
    public async Task ReadingAsync(BookDto book, IReadOnlyList<PageDto> pages, int page)
    {
        _reading = true;
        var outcome = await KeepAsync(book, pages, page, opened: true);
        Changed?.Invoke();
        if (outcome != "stopped")
        {
            _reading = false;
            await StoreAsync();
        }
    }

    /// <summary>Leaving the reader: the rest of the book is stored the next time it is opened, or when its turn comes if the user keeps it</summary>
    public async Task StopReadingAsync()
    {
        if (_reading)
        {
            await Interop.CallOnAsync(_module, "stop");
            _reading = false;
            _ = StoreAsync();
        }
    }

    private async Task<string?> KeepAsync(BookDto book, IReadOnlyList<PageDto> pages, int page, bool opened)
    {
        using var progress = new Timer(_ => Changed?.Invoke(), null, ProgressInterval, ProgressInterval);
        var limit = await _prefs.OfflineMegabytesAsync(_session.User) * BytesPerMegabyte;
        return await Interop.CallOnAsync<string>(await ModuleAsync(), "keep", book.Id, PageImages.Version(book), JsonSerializer.Serialize(new OfflineDescription(OfflineBook.Of(book)), ClientJsonContext.Default.OfflineDescription),
            limit, opened, OfflineReading.Answers(book), OfflineReading.Pages(book, pages, page));
    }

    // ---------- the books the user keeps ----------

    /// <summary>Keeps these books on this device until the user removes them</summary>
    public async Task PinAsync(IEnumerable<OfflineBook> books)
    {
        var chosen = books.ToList();
        _skipped.ExceptWith(chosen.Select(book => book.Id));
        await Interop.CallOnAsync(await ModuleAsync(), "pin",
            JsonSerializer.Serialize(chosen.ConvertAll(book => new OfflineDescription(book)), ClientJsonContext.Default.ListOfflineDescription));
        Changed?.Invoke();
        _ = StoreAsync();
    }

    public async Task RemoveAsync(IEnumerable<string> ids)
    {
        await Interop.CallOnAsync(await ModuleAsync(), "remove", (object)ids.ToArray());
        Changed?.Invoke();
        _ = StoreAsync(); // there may be room now for one that did not fit
    }

    /// <summary>Another limit for the opened comics: the ones opened longest ago go until it fits; <see cref="OfflineReading.Off"/> removes them all</summary>
    public async Task SetLimitAsync(UserDto user, int megabytes)
    {
        await _prefs.SetOfflineMegabytesAsync(user, megabytes);
        await Interop.CallOnAsync(await ModuleAsync(), "setLimit", megabytes * BytesPerMegabyte);
        Changed?.Invoke();
    }

    private void OnSessionChanged()
    {
        if (_session.User?.Id == _userId)
        {
            return;
        }
        _userId = _session.User?.Id;
        _ = _userId is null ? Interop.CallOnAsync(_module, "stop") : StoreAsync();
    }

    /// <summary>Stores what the user chose, one book after the other, until everything is there or a book is opened in the reader</summary>
    private async Task StoreAsync()
    {
        if (_storing || _reading || _userId is null)
        {
            return;
        }
        _storing = true;
        try
        {
            while (!_reading && _userId is not null
                && (await ListAsync()).FirstOrDefault(book => book.Waiting && !_skipped.Contains(book.Id)) is { } next)
            {
                Current = next.Id;
                Changed?.Invoke();
                await StoreAsync(next.Id);
            }
        }
        finally
        {
            _storing = false;
            Current = null;
            Changed?.Invoke();
        }
    }

    private async Task StoreAsync(string id)
    {
        // a scan on the server need not wait for this
        XhrHeaderHandler.LiveRefresh.Value = true;
        try
        {
            if (await _api.BookAsync(id) is not { } book || await KeepAsync(book, await _api.PagesAsync(id), 1, opened: false) == "unsupported")
            {
                _skipped.Add(id);
            }
        }
        catch (Exception e) when (OutOfReach(e))
        {
            await Interop.CallOnAsync(await ModuleAsync(), "waitForConnection");
        }
        catch (ApiException)
        {
            _skipped.Add(id);
        }
    }

    /// <summary>The server cannot be reached: no connection, or a proxy that says so. The site opened from this device is all there is.</summary>
    public static bool OutOfReach(Exception e) =>
        e is HttpRequestException or ApiException { Status: HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout };

    public void Dispose() => _session.Changed -= OnSessionChanged;
}
