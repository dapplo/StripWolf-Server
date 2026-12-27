using System.Diagnostics.CodeAnalysis;
using Microsoft.JSInterop;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Small helpers in <c>wwwroot/js/app.js</c> (storage, theme, clipboard, focus, scroll, infinite scroll, dialogs).
/// Every call is guarded: a failing browser API must never break a page (BL0016).
/// </summary>
public sealed class Interop(IJSRuntime js) : IAsyncDisposable
{
    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> ModuleAsync() => _module ??= LoadModuleAsync();

    private async Task<IJSObjectReference> LoadModuleAsync()
    {
        try
        {
            return await js.InvokeAsync<IJSObjectReference>("import", "./js/app.js");
        }
        catch (JSException)
        {
            _module = null; // try again next time
            throw;
        }
    }

    /// <summary>Imports another module (e.g. the reader); null when it cannot be loaded</summary>
    public async Task<IJSObjectReference?> ImportAsync(string path)
    {
        try
        {
            return await js.InvokeAsync<IJSObjectReference>("import", path);
        }
        catch (JSException)
        {
            return null;
        }
    }

    /// <summary>Calls a function of app.js; errors are swallowed (the UI works without the enhancement)</summary>
    public async Task CallAsync(string function, params object?[] args)
    {
        try
        {
            await (await ModuleAsync()).InvokeVoidAsync(function, args);
        }
        catch (Exception e) when (e is JSException or JSDisconnectedException or ObjectDisposedException)
        {
        }
    }

    /// <summary>Calls a function of app.js that returns a JS object (observer, focus trap); null on failure</summary>
    public async Task<IJSObjectReference?> CallForObjectAsync(string function, params object?[] args)
    {
        try
        {
            return await (await ModuleAsync()).InvokeAsync<IJSObjectReference>(function, args);
        }
        catch (Exception e) when (e is JSException or JSDisconnectedException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>Calls a method on a JS object; errors are swallowed</summary>
    public static async Task CallOnAsync(IJSObjectReference? target, string method, params object?[] args)
    {
        if (target is null)
        {
            return;
        }
        try
        {
            await target.InvokeVoidAsync(method, args);
        }
        catch (JSException)
        {
        }
        catch (JSDisconnectedException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Calls a method on a JS object for its result; the default when it fails</summary>
    public static async Task<T?> CallOnAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] T>(
        IJSObjectReference? target, string method, params object?[] args)
    {
        try
        {
            return target is null ? default : await target.InvokeAsync<T>(method, args);
        }
        catch (Exception e) when (e is JSException or JSDisconnectedException or ObjectDisposedException)
        {
            return default;
        }
    }

    /// <summary>Calls dispose() on a JS object and releases it</summary>
    public static async Task DisposeObjectAsync(IJSObjectReference? target)
    {
        if (target is null)
        {
            return;
        }
        await CallOnAsync(target, "dispose");
        try
        {
            await target.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
        }
    }

    public async Task<string?> GetItemAsync(string key)
    {
        try
        {
            return await (await ModuleAsync()).InvokeAsync<string?>("getItem", key);
        }
        catch (JSException)
        {
            return null;
        }
    }

    /// <summary>The names of <paramref name="codes"/> in the language <paramref name="ui"/>; empty when the browser cannot tell</summary>
    public async Task<string[]> LanguageNamesAsync(string ui, string[] codes)
    {
        try
        {
            return await (await ModuleAsync()).InvokeAsync<string[]>("languageNames", ui, codes);
        }
        catch (JSException)
        {
            return [];
        }
    }

    public Task SetItemAsync(string key, string value) => CallAsync("setItem", key, value);

    public async Task<string> GetThemeAsync()
    {
        try
        {
            return await (await ModuleAsync()).InvokeAsync<string>("getTheme");
        }
        catch (JSException)
        {
            return "dark";
        }
    }

    public Task SetThemeAsync(string theme) => CallAsync("setTheme", theme);

    public async Task<bool> CopyAsync(string text)
    {
        try
        {
            return await (await ModuleAsync()).InvokeAsync<bool>("copyText", text);
        }
        catch (JSException)
        {
            return false;
        }
    }

    /// <summary>False on a plain-HTTP address other than localhost (the connection is not encrypted); true when unsure</summary>
    public async Task<bool> IsSecureContextAsync()
    {
        try
        {
            return await (await ModuleAsync()).InvokeAsync<bool>("isSecureContext");
        }
        catch (JSException)
        {
            return true;
        }
    }

    /// <summary>Draws a part of a page (fractions of it) into <paramref name="canvas"/>; false when the page could not be loaded</summary>
    public async Task<bool> PaintPartAsync(Microsoft.AspNetCore.Components.ElementReference canvas, string src, StripWolf.Server.Contracts.StripWolf.CoverCropDto part, string? previewSrc = null, string? partPreviewSrc = null)
    {
        try
        {
            return await (await ModuleAsync()).InvokeAsync<bool>("paintPart", canvas, src, part.Left, part.Top, part.Width, part.Height, previewSrc, partPreviewSrc);
        }
        catch (Exception e) when (e is JSException or JSDisconnectedException or ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>POSTs the file chosen in <paramref name="input"/> as the raw body to <paramref name="url"/>; null when it worked, else the error</summary>
    public async Task<string?> UploadFileAsync(Microsoft.AspNetCore.Components.ElementReference input, string url)
    {
        try
        {
            return await (await ModuleAsync()).InvokeAsync<string?>("uploadFile", input, url);
        }
        catch (JSException exception)
        {
            return exception.Message;
        }
    }

    /// <summary>
    /// POSTs the file chosen in <paramref name="input"/> as the multipart field <paramref name="field"/> to <paramref name="url"/> (a
    /// poster upload: <c>selected=true</c> goes with it); null when it worked, else the error
    /// </summary>
    public async Task<string?> UploadFormFileAsync(Microsoft.AspNetCore.Components.ElementReference input, string url, string field = "file")
    {
        try
        {
            return await (await ModuleAsync()).InvokeAsync<string?>("uploadFormFile", input, url, field);
        }
        catch (JSException exception)
        {
            return exception.Message;
        }
    }

    /// <summary>True once the server answers normally again (after a restart into a restored backup)</summary>
    public async Task<bool> ServerIsUpAsync()
    {
        try
        {
            return await (await ModuleAsync()).InvokeAsync<bool>("serverIsUp");
        }
        catch (JSException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is { IsCompletedSuccessfully: true })
        {
            try
            {
                await _module.Result.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // page unloading
            }
        }
    }
}
