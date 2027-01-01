using StripWolf.Server.Client.Components;
using StripWolf.Server.Client.Services;

namespace StripWolf.Server.Client.Pages.Admin;

/// <summary>Base for the Libraries page and a library's own page: the numbers on their tabs, kept up to date</summary>
public abstract class LibraryAttentionPage : AppComponent
{
    private bool _working;

    /// <summary>What waits for an admin, per library and in all; null while it loads</summary>
    protected LibrariesAttentionDto? Attention { get; private set; }

    protected static TabItem Item(string key, string label, int count) => new(key, label, count, Text.WaitingForYou(count));

    protected override void OnInitialized() => Live.StatusChanged += OnLiveStatus;

    protected async Task LoadCountsAsync()
    {
        if (!Session.IsAdmin)
        {
            return;
        }
        try
        {
            Attention = await Api.LibrariesAttentionAsync(Token);
        }
        catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException)
        {
            // the numbers are an extra: the tabs work without them
        }
    }

    /// <summary>Background work (a scan, "Check again", an import) changes what waits: count again when it is done</summary>
    private void OnLiveStatus()
    {
        var working = Live.Tasks > 0;
        var done = _working && !working;
        _working = working;
        if (done)
        {
            _ = InvokeAsync(async () =>
            {
                await LoadCountsAsync();
                StateHasChanged();
            });
        }
    }

    public override void Dispose()
    {
        Live.StatusChanged -= OnLiveStatus;
        base.Dispose();
    }
}
