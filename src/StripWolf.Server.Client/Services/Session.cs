using Microsoft.AspNetCore.Components;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Who is signed in, plus the libraries they can see. Nothing sensitive is kept: the session cookie is HttpOnly and the
/// password is only used for the one sign-in request.
/// </summary>
public sealed class Session
{
    private readonly ApiClient _api;
    private readonly NavigationManager _nav;
    private Task<bool>? _loading;

    public Session(ApiClient api, NavigationManager nav)
    {
        _api = api;
        _nav = nav;
        _api.Unauthorized += OnUnauthorized;
    }

    public UserDto? User { get; private set; }

    public IReadOnlyList<LibraryDto> Libraries { get; private set; } = [];

    /// <summary>For an admin every library, also one they may manage but not read (<see cref="Libraries"/> leaves it out); else empty</summary>
    public IReadOnlyList<AdminLibraryDto> AdminLibraries { get; private set; } = [];

    // Every capability mirrors a server policy exactly (Logic/Capabilities.cs), so no button leads to a 403.

    /// <summary>ADMIN: administration, metadata edits, collections and read lists</summary>
    public bool IsAdmin => Capabilities.IsAdmin(User?.Roles);

    /// <summary>FILE_DOWNLOAD (not implied by ADMIN, as in Komga)</summary>
    public bool CanDownload => Capabilities.CanDownload(User?.Roles);

    /// <summary>PAGE_STREAMING (not implied by ADMIN, as in Komga): the reader</summary>
    public bool CanReadPages => Capabilities.CanStreamPages(User?.Roles);

    /// <summary>The user has the UPLOAD role (admins implicitly)</summary>
    public bool HasUploadRole => Capabilities.HasUploadRole(User?.Roles);

    /// <summary>The user may upload a new version of a book: UPLOAD and BOOK_REPLACE (admins implicitly; the server checks again)</summary>
    public bool CanReplaceBooks => Capabilities.CanReplaceBooks(User?.Roles);

    /// <summary>PANEL_EDIT (admins implicitly): the panel editor</summary>
    public bool CanEditPanels => Capabilities.CanEditPanels(User?.Roles);

    /// <summary>The writable libraries the user can see (the server checks again on every upload)</summary>
    public IEnumerable<LibraryDto> UploadLibraries => HasUploadRole ? Libraries.Where(l => l.AcceptsUploads && !l.Unavailable) : [];

    /// <summary>Show the Upload entry: the role and at least one writable library</summary>
    public bool CanUpload => UploadLibraries.Any();

    /// <summary>Admins: the backups need a look (damage, a failed check or backup, no recent backup), for the navigation badge</summary>
    public bool BackupAlert { get; private set; }

    /// <summary>Admins: the database reported damage while the server ran (a banner on every page)</summary>
    public bool DatabaseDamaged { get; private set; }

    /// <summary>Reloads <see cref="BackupAlert"/> and <see cref="DatabaseDamaged"/> (admins only)</summary>
    public async Task RefreshBackupsAsync()
    {
        if (!IsAdmin)
        {
            return;
        }
        try
        {
            NoteBackups(await _api.BackupsAsync());
        }
        catch (Exception e) when (e is ApiException or HttpRequestException)
        {
            // an older server without backups, or a network hiccup: no badge
        }
    }

    /// <summary>Takes the alert state from a backup overview the Backups page loaded</summary>
    public void NoteBackups(BackupOverviewDto overview)
    {
        var damaged = overview.Damage is not null || overview.LastCheck is { Problem: not null };
        var alert = damaged || overview.LastResult is { Error: not null }
            || (overview.Enabled && (overview.Backups.Count == 0 || DateTime.UtcNow - overview.Backups.Max(b => b.Created) > TimeSpan.FromDays(2)));
        if (alert != BackupAlert || damaged != DatabaseDamaged)
        {
            BackupAlert = alert;
            DatabaseDamaged = damaged;
            Changed?.Invoke();
        }
    }

    /// <summary>Admins: how far the setup wizard of the server is; null when that is not known</summary>
    public FirstSetupDto? FirstSetup { get; private set; }

    /// <summary>Takes the state the wizard saved</summary>
    public void NoteFirstSetup(FirstSetupDto setup)
    {
        FirstSetup = setup;
        Changed?.Invoke();
    }

    private async Task LoadFirstSetupAsync()
    {
        if (!IsAdmin)
        {
            return;
        }
        try
        {
            FirstSetup = await _api.FirstSetupAsync();
        }
        catch (Exception e) when (e is ApiException or HttpRequestException)
        {
            // a network hiccup: the wizard is not offered
        }
    }

    /// <summary>Raised when the user or the libraries change</summary>
    public event Action? Changed;

    /// <summary>Loads the user once; redirects to /claim or /login when there is no session. True when signed in.</summary>
    public Task<bool> EnsureAsync()
    {
        if (User is not null)
        {
            return Task.FromResult(true);
        }
        return _loading ??= LoadAsync();
    }

    private async Task<bool> LoadAsync()
    {
        try
        {
            var user = await _api.MeOrNullAsync();
            if (user is null)
            {
                await RedirectToSignInAsync();
                return false;
            }
            await SetUserAsync(user);
            return true;
        }
        catch (HttpRequestException)
        {
            // opened offline (the service worker kept the app) without someone signed in: the sign-in page says what is wrong
            await RedirectToSignInAsync();
            return false;
        }
        finally
        {
            _loading = null;
        }
    }

    public async Task SetUserAsync(UserDto user)
    {
        User = user;
        // both before anybody is told: the first page decides with them whether a new server opens the setup wizard
        await Task.WhenAll(LoadLibrariesAsync(), LoadFirstSetupAsync());
        Changed?.Invoke();
        await RefreshBackupsAsync();
    }

    public async Task ReloadLibrariesAsync()
    {
        await LoadLibrariesAsync();
        Changed?.Invoke();
    }

    private async Task LoadLibrariesAsync()
    {
        try
        {
            var administered = IsAdmin ? _api.AdminLibrariesAsync() : Task.FromResult(new List<AdminLibraryDto>());
            var visible = _api.LibrariesAsync();
            await Task.WhenAll(visible, administered);
            Libraries = (await visible).OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();
            AdminLibraries = (await administered).OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is ApiException or HttpRequestException or TaskCanceledException)
        {
            // keeps the list it has: a busy or restarting server is no reason to show "No libraries yet"
        }
    }

    public string LibraryName(string id) =>
        Libraries.FirstOrDefault(l => l.Id == id)?.Name ?? AdminLibraries.FirstOrDefault(l => l.Id == id)?.Name ?? "";

    /// <summary>Signs out (<paramref name="ended"/>: the server already ended the session, e.g. "Sign out everywhere") and shows the sign-in page</summary>
    public async Task SignOutAsync(bool ended = false)
    {
        try
        {
            if (!ended)
            {
                await _api.LogoutAsync();
            }
        }
        catch (HttpRequestException)
        {
            // offline: the cookie stays, but the UI forgets the user anyway
        }
        Clear();
        _nav.NavigateTo("login", replace: true);
    }

    private void Clear()
    {
        User = null;
        FirstSetup = null;
        Libraries = [];
        AdminLibraries = [];
        Changed?.Invoke();
    }

    private void OnUnauthorized()
    {
        if (User is null)
        {
            return;
        }
        Clear();
        _ = RedirectToSignInAsync();
    }

    private async Task RedirectToSignInAsync()
    {
        var relative = _nav.ToBaseRelativePath(_nav.Uri);
        if (relative.StartsWith("login", StringComparison.Ordinal) || relative.StartsWith("claim", StringComparison.Ordinal)
            || relative.StartsWith("lost-password", StringComparison.Ordinal)
            || relative.StartsWith("welcome", StringComparison.Ordinal)
            || relative.StartsWith(StripWolf.Server.Contracts.StripWolf.PairingAddress.SignInPath, StringComparison.Ordinal))
        {
            return;
        }
        var claimed = true;
        try
        {
            claimed = (await _api.ClaimStatusAsync()).IsClaimed;
        }
        catch (Exception e) when (e is ApiException or HttpRequestException)
        {
            // fall back to the login page
        }
        if (!claimed)
        {
            _nav.NavigateTo("claim", replace: true);
            return;
        }
        _nav.NavigateTo(string.IsNullOrEmpty(relative) ? "login" : "login?returnUrl=" + Uri.EscapeDataString(relative), replace: true);
    }
}
