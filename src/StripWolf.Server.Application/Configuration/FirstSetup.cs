namespace StripWolf.Server.Application.Configuration;

/// <summary>How far the setup wizard of a new server is</summary>
public enum FirstSetupState
{
    /// <summary>A server without a library that nobody has set up yet: the browser opens the wizard</summary>
    New,

    /// <summary>An admin began the wizard and left it before the end: the browser offers to go on</summary>
    Started,

    /// <summary>The wizard was finished or skipped, or the server had libraries before it knew the wizard</summary>
    Done,
}

/// <param name="State">How far the wizard is</param>
/// <param name="Step">The step to go on with while it is <see cref="FirstSetupState.Started"/></param>
public sealed record FirstSetupStatus(FirstSetupState State, string? Step);

/// <summary>
/// Remembers whether the setup wizard of the browser is done (docs/architecture.md, "Setup wizard"). The wizard saves everything it
/// asks for as ordinary libraries, users and settings; only this mark is its own.
/// </summary>
public sealed class FirstSetup(IServerSettingRepository settings, ILibraryRepository libraries)
{
    /// <summary>The setting that holds the mark: <see cref="DoneValue"/>, or the step an unfinished wizard is at; not set on a new server</summary>
    public const string SettingName = "first_setup";

    private const string DoneValue = "DONE";
    private const int MaxStepLength = 40;

    public async Task<FirstSetupStatus> GetAsync(CancellationToken cancellationToken = default) =>
        await settings.GetAsync(SettingName, cancellationToken) switch
        {
            DoneValue => new(FirstSetupState.Done, null),
            { } step => new(FirstSetupState.Started, step),
            null => new((await libraries.ListAsync(LibraryAccess.All, cancellationToken)).Count > 0 ? FirstSetupState.Done : FirstSetupState.New, null),
        };

    /// <summary>The wizard is at <paramref name="step"/> (lower case letters, the client's own name for it)</summary>
    /// <exception cref="ServiceException">The name of the step is not valid.</exception>
    public Task StartAsync(string? step, CancellationToken cancellationToken = default)
    {
        if (step is not { Length: > 0 and <= MaxStepLength } || !step.All(char.IsAsciiLetterLower))
        {
            throw ServiceException.BadRequest($"step must be 1 to {MaxStepLength} lower case letters");
        }
        return settings.SetAsync(SettingName, step, cancellationToken);
    }

    /// <summary>The wizard was finished or skipped: the browser does not open it by itself again</summary>
    public Task FinishAsync(CancellationToken cancellationToken = default) => settings.SetAsync(SettingName, DoneValue, cancellationToken);
}
