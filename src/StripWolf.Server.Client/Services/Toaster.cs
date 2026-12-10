namespace StripWolf.Server.Client.Services;

/// <summary>Short notifications shown at the bottom of the screen (an aria-live region)</summary>
public sealed class Toaster
{
    private readonly List<Toast> _toasts = [];
    private int _next;

    public IReadOnlyList<Toast> Toasts => _toasts;

    public event Action? Changed;

    public void Info(string text) => Add(text, false);

    public void Error(string text) => Add(text, true);

    /// <summary>Shows an error for an exception from the API; 401 is skipped because the shell redirects to sign-in</summary>
    public void Error(Exception e)
    {
        switch (e)
        {
            case ApiException { Status: System.Net.HttpStatusCode.Unauthorized }:
                return;
            case ApiException { Status: System.Net.HttpStatusCode.Forbidden }:
                Add(Text.ErrorForbidden, true);
                return;
            case ApiException api:
                Add(Text.ErrorRequest(api.Message), true);
                return;
            case HttpRequestException:
                Add(Text.ErrorNetwork, true);
                return;
            case OperationCanceledException:
                return;
            default:
                Add(Text.ErrorUnexpected, true);
                return;
        }
    }

    public void Dismiss(int id)
    {
        _toasts.RemoveAll(t => t.Id == id);
        Changed?.Invoke();
    }

    private void Add(string text, bool error)
    {
        var toast = new Toast(++_next, text, error);
        _toasts.Add(toast);
        if (_toasts.Count > 4)
        {
            _toasts.RemoveAt(0);
        }
        Changed?.Invoke();
        _ = RemoveLaterAsync(toast.Id, error ? 7000 : 3500);
    }

    private async Task RemoveLaterAsync(int id, int delay)
    {
        await Task.Delay(delay);
        Dismiss(id);
    }
}

public sealed record Toast(int Id, string Text, bool IsError);
