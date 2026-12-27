using Microsoft.JSInterop;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Services;

/// <summary>Keeps the comics opened in the reader on this device for reading offline (js/offline.js, docs/client.md, "Reading offline")</summary>
public sealed class OfflineBooks(Interop interop, Prefs prefs)
{
    private const double BytesPerMegabyte = 1024 * 1024;

    private IJSObjectReference? _module;

    private async Task<IJSObjectReference?> ModuleAsync() => _module ??= await interop.ImportAsync("./js/offline.js");

    /// <summary>Stores the open book in the background, from <paramref name="page"/> on; it stops when another book opens or at <see cref="StopAsync"/></summary>
    public async Task KeepAsync(UserDto? user, BookDto book, IReadOnlyList<PageDto> pages, int page)
    {
        var megabytes = await prefs.OfflineMegabytesAsync(user);
        if (user is null || megabytes == OfflineReading.Off)
        {
            return;
        }
        await Interop.CallOnAsync(await ModuleAsync(), "keep", book.Id, PageImages.Version(book), book.SeriesId, megabytes * BytesPerMegabyte,
            OfflineReading.Answers(book), OfflineReading.Pages(book, pages, page));
    }

    /// <summary>Leaving the reader: the rest of the book is stored the next time it is opened</summary>
    public Task StopAsync() => Interop.CallOnAsync(_module, "stop");

    /// <summary>Another limit: the comics opened longest ago go until it fits; <see cref="OfflineReading.Off"/> removes them all</summary>
    public async Task SetLimitAsync(UserDto user, int megabytes)
    {
        await prefs.SetOfflineMegabytesAsync(user, megabytes);
        await Interop.CallOnAsync(await ModuleAsync(), "setLimit", megabytes * BytesPerMegabyte);
    }
}
