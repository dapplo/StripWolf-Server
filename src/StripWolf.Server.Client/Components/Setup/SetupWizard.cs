using Microsoft.AspNetCore.Components;

namespace StripWolf.Server.Client.Components.Setup;

/// <summary>What the pages of the setup wizards share: the step shown, saving it before going on, and the server's note of how far a new server's setup is</summary>
public abstract class SetupWizard : AppComponent
{
    /// <summary>The step on the page, set with <c>@ref</c></summary>
    protected SetupStep? Current { get; set; }

    /// <summary>A step is being saved: the buttons wait</summary>
    protected bool Busy { get; private set; }

    /// <summary>The step to show, in the address so that a reload (another language) and the browser's back button work</summary>
    [SupplyParameterFromQuery(Name = "step")] public string? Step { get; set; }

    /// <summary>Saves the step on the page and then goes on with <paramref name="next"/>, unless something in it is missing or wrong</summary>
    protected async Task SaveAsync(Action next)
    {
        if (Busy)
        {
            return;
        }
        Busy = true;
        try
        {
            if (Current is null || await Current.SaveAsync())
            {
                next();
            }
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Notes on the server that a new server's setup is at <paramref name="step"/>, or done (null). One that is done stays done when an admin opens the wizard again.</summary>
    protected async Task<bool> NoteAsync(string? step)
    {
        if (Session.FirstSetup is not { } setup || setup.State == FirstSetupStates.Done)
        {
            return true;
        }
        var body = step is null ? new FirstSetupDto(FirstSetupStates.Done, null) : new FirstSetupDto(FirstSetupStates.Started, step);
        return await TryAsync(async () => Session.NoteFirstSetup(await Api.SaveFirstSetupAsync(body, Token)));
    }

    /// <summary>Ends a new server's setup and goes to the home page</summary>
    protected async Task SkipAllAsync()
    {
        Busy = true;
        if (await NoteAsync(null))
        {
            Nav.NavigateTo("");
        }
        Busy = false;
    }
}
