using StripWolf.Helpers;
using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.HelperMode;

/// <summary>The shared <see cref="HelperRunner"/> behind the helper's page: runs it with the program, and speaks the page's JSON and status codes</summary>
internal sealed class HelperPageService(HelperRunner runner, HelperChoice choice) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => runner.RunAsync(stoppingToken);

    public HelperStatusDto Status
    {
        get
        {
            var state = runner.State;
            var (progress, now) = (state.Progress, state.Now);
            return new HelperStatusDto(
                state.Step switch
                {
                    HelperSetupStep.Pair => "PAIR",
                    HelperSetupStep.Folders => "FOLDERS",
                    _ => "RUN",
                },
                state.Server, Environment.MachineName, ServerVersion.Current, state.Paused ? "PAUSED" : PhaseName(state.Phase), state.ServerVersion, ProblemName(state.Problem),
                state.Speed, progress.Holding, progress.Books, progress.Codes, progress.LeftToServer, progress.Reading.Bytes, progress.Reading.FromServer,
                state.BooksPerMinute, state.BytesPerSecond, state.ReadingShare,
                [.. progress.Last.Select(book => new HelperSearchedDto(book.File, book.Code))],
                [.. now.Searches.Select(search => search is null ? new HelperSearchDto("IDLE", null, null, 0)
                    : new HelperSearchDto(StepName(search.Step), search.File, now.Waiting?.FirstOrDefault(library => library.Id == search.LibraryId)?.Name, Math.Round(search.Time.TotalSeconds, 1)))],
                now.Waiting is null ? null : [.. now.Waiting.Select(library => new HelperLibraryDto(library.Name, library.Barcodes, library.Texts))],
                [.. state.Minutes.Select(minute => new HelperMinuteDto(minute.Start, minute.Books, minute.Codes, minute.Bytes))])
            {
                Outdated = state.Fit switch
                {
                    HelperFit.HelperOlder => "HELPER",
                    HelperFit.ServerOlder => "SERVER",
                    _ => null,
                },
            };
        }
    }

    public Task PairAsync(string? address, string? code, string? name, CancellationToken cancellationToken) =>
        AnswerAsync(() => runner.PairAsync(string.IsNullOrWhiteSpace(address) ? null : HelperAddress.Normalize(address.Trim()), code, name, cancellationToken));

    public Task<HelperFolderDto[]> FoldersAsync(CancellationToken cancellationToken) => AnswerAsync(async () => ToDtos(await runner.FoldersAsync(cancellationToken)));

    public Task<HelperFolderDto[]> SetFoldersAsync(IReadOnlyList<HelperFolderDto> folders, CancellationToken cancellationToken) => AnswerAsync(async () =>
        ToDtos(await runner.SetFoldersAsync([.. folders.Select(folder => new HelperPlace(folder.Library, folder.Server, folder.Local, folder.Found))], cancellationToken)));

    public Task SetSpeedAsync(string? speed, CancellationToken cancellationToken) => AnswerAsync(() => runner.SetSpeedAsync(speed, cancellationToken));

    public Task PauseAsync(CancellationToken cancellationToken) => AnswerAsync(() => runner.PauseAsync(cancellationToken));

    public Task ResumeAsync(CancellationToken cancellationToken) => AnswerAsync(() => runner.ResumeAsync(cancellationToken));

    /// <summary>Helps no more: from the next start on the program is a server itself</summary>
    public async Task LeaveAsync(CancellationToken cancellationToken)
    {
        await AnswerAsync(() => runner.LeaveAsync(cancellationToken));
        choice.BeServer();
    }

    private static HelperFolderDto[] ToDtos(HelperPlace[] places) => [.. places.Select(place => new HelperFolderDto(place.Library, place.Server, place.Local, place.Found, place.IsOther))];

    private static Task AnswerAsync(Func<Task> work) => AnswerAsync(async () =>
    {
        await work();
        return true;
    });

    /// <summary>What the runner refuses, as the API says it</summary>
    private static async Task<T> AnswerAsync<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (HelperServerException exception)
        {
            throw new ServiceException(ServiceError.BadGateway, exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            throw new ServiceException(ServiceError.Conflict, exception.Message);
        }
        catch (ArgumentException exception)
        {
            throw ServiceException.BadRequest(exception.Message);
        }
    }

    private static string StepName(HelperStep step) => step switch
    {
        HelperStep.Barcode => "BARCODE",
        HelperStep.Text => "TEXT",
        _ => "READING",
    };

    private static string? PhaseName(HelperPhase? phase) => phase switch
    {
        null => null,
        HelperPhase.Working => "WORKING",
        HelperPhase.Waiting => "WAITING",
        HelperPhase.ServerPaused => "SERVER_PAUSED",
        HelperPhase.ServerConverting => "SERVER_CONVERTING",
        HelperPhase.Unreachable => "UNREACHABLE",
        HelperPhase.OtherVersion => "OTHER_VERSION",
        _ => "CONNECTING",
    };

    private static string? ProblemName(HelperProblem? problem) => problem switch
    {
        null => null,
        HelperProblem.Address => "ADDRESS",
        HelperProblem.Code => "CODE",
        HelperProblem.TooOld => "TOO_OLD",
        HelperProblem.Removed => "REMOVED",
        _ => "UNREACHABLE",
    };
}
