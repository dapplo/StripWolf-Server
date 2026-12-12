namespace StripWolf.Server.Application.Uploads;

/// <summary>
/// Deletes expired upload sessions (idle longer than <c>StripWolf:UploadIdleHours</c>) and orphaned temp files: at startup (every
/// orphan, e.g. a direct upload cut by a crash) and then every ten minutes.
/// </summary>
public sealed class UploadSweeper(UploadService uploads, TimeProvider clock, ILogger<UploadSweeper> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var startup = true;
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                await uploads.SweepAsync(startup, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Sweeping upload sessions failed");
            }
            startup = false;
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
