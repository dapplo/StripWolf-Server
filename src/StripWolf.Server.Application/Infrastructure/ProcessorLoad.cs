namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// The processor time the server used lately, for the status page (<see cref="ServerStatus"/>). It keeps a sample every
/// <see cref="Interval"/>, so everybody who asks gets the same answer: the last minute.
/// </summary>
public sealed class ProcessorLoad(TimeProvider clock) : BackgroundService
{
    /// <summary>How often a sample is kept</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    /// <summary>Samples kept: together they reach back a minute</summary>
    private const int SamplesKept = 6;

    private readonly Lock _lock = new();
    private readonly Queue<(long At, TimeSpan Cpu)> _samples = new();

    /// <summary>The processor time used since the oldest sample; null in the first second after the start</summary>
    public (TimeSpan Cpu, TimeSpan Window)? Recent()
    {
        lock (_lock)
        {
            if (!_samples.TryPeek(out var oldest))
            {
                return null;
            }
            var window = clock.GetElapsedTime(oldest.At);
            return window < TimeSpan.FromSeconds(1) ? null : (Environment.CpuUsage.TotalTime - oldest.Cpu, window);
        }
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        Sample();
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                Sample();
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    private void Sample()
    {
        lock (_lock)
        {
            if (_samples.Count == SamplesKept)
            {
                _samples.Dequeue();
            }
            _samples.Enqueue((clock.GetTimestamp(), Environment.CpuUsage.TotalTime));
        }
    }
}
