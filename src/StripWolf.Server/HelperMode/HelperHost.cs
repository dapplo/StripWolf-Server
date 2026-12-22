using System.Globalization;
using System.Runtime.InteropServices;
using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Application.Identification;
using StripWolf.Server.Remotes;

namespace StripWolf.Server.HelperMode;

/// <summary>
/// <c>StripWolf.Server helper</c>: this program as a helper of another StripWolf Server (docs/helpers.md) instead of a server. It
/// listens on no port and has no database; it pairs with the server once, asks where the server's folders are on this computer, and
/// then searches books until it is stopped (Ctrl+C, or closing its window). Exit codes: 0 stopped, 1 failed, 2 wrong or missing
/// options, 3 the server does not know it (any more).
/// </summary>
internal static class HelperHost
{
    private const int Failed = 1, WrongOptions = 2, NotAllowed = 3;

    private static readonly TimeSpan StatusEvery = TimeSpan.FromMinutes(1);

    public static async Task<int> RunAsync(IReadOnlyList<string> args)
    {
        if (!HelperArguments.TryParse(args, out var arguments, out var error))
        {
            await Console.Error.WriteLineAsync(error);
            await Console.Error.WriteLineAsync();
            await Console.Error.WriteLineAsync(HelperArguments.Usage);
            return WrongOptions;
        }
        if (arguments.Help)
        {
            Console.WriteLine(HelperArguments.Usage);
            return 0;
        }
        // neither is disposed: a second signal may arrive while the program ends
        var stop = new CancellationTokenSource();
        var stopped = new TaskCompletionSource();
        void Stop(PosixSignalContext signal)
        {
            signal.Cancel = true;
            stop.Cancel();
            if (signal.Signal != PosixSignal.SIGINT)
            {
                // Windows ends the program when this returns (its window was closed): the books go back to the server first
                stopped.Task.Wait(TimeSpan.FromSeconds(4));
            }
        }
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var hangup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Stop);
        try
        {
            return await RunAsync(arguments, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return 0;
        }
        finally
        {
            stopped.SetResult();
        }
    }

    private static async Task<int> RunAsync(HelperArguments arguments, CancellationToken cancellationToken)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true)
            .AddEnvironmentVariables()
            .Build();
        var options = configuration.GetSection(StripWolfOptions.Section).Get<StripWolfOptions>() ?? new StripWolfOptions();
        options.DataPath = Path.GetFullPath(options.DataPath, AppContext.BaseDirectory);
        options.DataPath = arguments.Data is { } data ? Path.GetFullPath(data) : new HelperChoice(options).Folder;
        SetSpeed(options, arguments.Speed ?? HelperSettings.Load(options.DataPath)?.Speed);

        await using var provider = Services(options, arguments.Verbose ? LogLevel.Debug : LogLevel.Warning).BuildServiceProvider();

        Console.WriteLine($"StripWolf Server {ServerVersion.Current}, as a helper");
        var setup = new HelperSetup(provider.GetRequiredService<IHelperServer>(), options.DataPath, arguments, Console.IsInputRedirected ? null : Console.In, Console.Out);
        while (true)
        {
            HelperSettings? settings;
            try
            {
                settings = await setup.GetAsync(cancellationToken);
            }
            catch (HelperServerException exception)
            {
                await Console.Error.WriteLineAsync(exception.Message);
                return exception.Problem == HelperServerProblem.NotAllowed ? NotAllowed : Failed;
            }
            if (settings is null)
            {
                return WrongOptions;
            }
            var worker = provider.GetRequiredService<HelperWorker>();
            try
            {
                await WorkAsync(worker, settings, cancellationToken);
                Console.WriteLine("Stopped. " + Status(worker.Progress));
                return 0;
            }
            catch (HelperServerException exception)
            {
                await Console.Error.WriteLineAsync(exception.Message);
                if (exception.Problem != HelperServerProblem.NotAllowed)
                {
                    return Failed;
                }
                HelperSettings.Delete(options.DataPath);
                if (!setup.CanAsk)
                {
                    return NotAllowed;
                }
            }
        }
    }

    /// <summary>What a helper is made of: the server's searches and page readers, without its catalogue</summary>
    internal static ServiceCollection Services(StripWolfOptions options, LogLevel level)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(level).AddSimpleConsole(console => console.SingleLine = true));
        services.AddHelper(options);
        return services;
    }

    /// <summary>The speed of a helper, whatever the settings of a server say (its hours are not this computer's)</summary>
    internal static void SetSpeed(StripWolfOptions options, string? speed)
    {
        options.IdentificationSpeed = speed ?? IdentificationSpeeds.Balanced;
        options.IdentificationSlot = "";
    }

    internal static void AddHelper(this IServiceCollection services, StripWolfOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton(TimeProvider.System);
        services.AddBookSearches(options);
        services.AddSingleton<RemoteTransport>();
        services.AddSingleton<IHelperServer, HelperServerClient>();
        services.AddSingleton<HelperSearch>();
        // one per run: the page starts it anew after a pause
        services.AddTransient<HelperWorker>();
    }

    private static async Task WorkAsync(HelperWorker worker, HelperSettings settings, CancellationToken cancellationToken)
    {
        void Show(HelperPhase phase, string? text) => Say(phase switch
        {
            HelperPhase.Connecting => $"Connecting to {settings.Server} (Ctrl+C stops)",
            HelperPhase.Working => "Searching books",
            HelperPhase.Waiting => "Nothing to do at the moment, waiting for books",
            HelperPhase.ServerPaused => "The background work of the server is paused, waiting until it goes on",
            HelperPhase.Unreachable => $"{text}. Trying again",
            HelperPhase.OtherVersion => $"The server runs version {text}, this program is {ServerVersion.Current}: they find codes in different ways, so the server takes no results. Bring both to the same version",
            _ => phase.ToString(),
        });
        worker.PhaseChanged += Show;
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var status = ReportAsync(worker, watching.Token);
        try
        {
            await worker.RunAsync(new HelperConnection(settings.Server, settings.Key), new HelperFolderMap(settings.Folders), cancellationToken);
        }
        finally
        {
            worker.PhaseChanged -= Show;
            await watching.CancelAsync();
            await status;
        }
    }

    /// <summary>A line a minute while books are searched; and Windows stays awake meanwhile</summary>
    private static async Task ReportAsync(HelperWorker worker, CancellationToken cancellationToken)
    {
        var said = 0;
        var last = TimeProvider.System.GetTimestamp();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                var progress = worker.Progress;
                if (progress.Holding > 0)
                {
                    KeepAwake.Now();
                }
                if (TimeProvider.System.GetElapsedTime(last) is var since && since >= StatusEvery && progress.Books != said)
                {
                    Say(string.Create(CultureInfo.InvariantCulture, $"{Status(progress)}, {(progress.Books - said) / since.TotalMinutes:0} a minute"));
                    said = progress.Books;
                    last = TimeProvider.System.GetTimestamp();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // the helper stops
        }
    }

    private static string Status(HelperProgress progress) => string.Create(CultureInfo.InvariantCulture,
        $"{progress.Books} books searched, {progress.Codes} with a code{(progress.LeftToServer > 0 ? $", {progress.LeftToServer} left to the server" : "")}, {progress.Reading.Bytes / 1_000_000.0:0} MB of pages read{(progress.Reading.FromServer > 0 ? $" ({progress.Reading.FromServer / 1_000_000.0:0} MB of it through the server)" : "")}{(progress.Time > TimeSpan.Zero ? $", {100 * (progress.Reading.Time / progress.Time):0} % of the time waiting for pages" : "")}");

    private static void Say(string text) => Console.WriteLine($"{DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)} {text}");
}

/// <summary>Tells Windows that the computer is in use, so it does not go to sleep in the middle of the work (the screen may turn off)</summary>
internal static partial class KeepAwake
{
    private const uint SystemRequired = 1;

    public static void Now()
    {
        if (OperatingSystem.IsWindows())
        {
            // without ES_CONTINUOUS: starts the idle time over, once, whatever thread it is called on
            _ = SetThreadExecutionState(SystemRequired);
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);
}
