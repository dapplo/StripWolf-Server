using Microsoft.AspNetCore.Components;
using StripWolf.Server.Client.Services;

namespace StripWolf.Server.Client.Components;

/// <summary>Base for pages and components that call the API: shared services and error handling</summary>
public abstract class AppComponent : ComponentBase, IDisposable
{
    private CancellationTokenSource _cts = new();

    [Inject] protected ApiClient Api { get; set; } = default!;
    [Inject] protected Session Session { get; set; } = default!;
    [Inject] protected Toaster Toaster { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;
    [Inject] protected Interop Interop { get; set; } = default!;

    private bool _disposed;

    /// <summary>Cancelled when the component goes away or <see cref="RestartToken"/> is called</summary>
    protected CancellationToken Token => _disposed ? new CancellationToken(true) : _cts.Token;

    /// <summary>True once the component is gone (late async continuations must not touch the UI)</summary>
    protected bool IsDisposed => _disposed;

    /// <summary>Cancels the requests of the previous parameters (e.g. route id changed) and returns a fresh token</summary>
    protected CancellationToken RestartToken()
    {
        // the old source is only cancelled, never disposed: requests still running may read its token
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        return Token;
    }

    /// <summary>Runs an action and turns failures into a toast; true on success</summary>
    protected async Task<bool> TryAsync(Func<Task> action, string? success = null)
    {
        try
        {
            await action();
            if (success is not null)
            {
                Toaster.Info(success);
            }
            return true;
        }
        catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException)
        {
            if (!Token.IsCancellationRequested)
            {
                Toaster.Error(e);
            }
            return false;
        }
    }

    public virtual void Dispose()
    {
        _disposed = true;
        _cts.Cancel();
        GC.SuppressFinalize(this);
    }
}
