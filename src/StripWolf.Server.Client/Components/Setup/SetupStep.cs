using StripWolf.Server.Client.Services;

namespace StripWolf.Server.Client.Components.Setup;

/// <summary>One step of the setup wizard. It shows its fields; the wizard's page has the buttons and asks the step to save.</summary>
public abstract class SetupStep : AppComponent
{
    /// <summary>Saves what the step asks for. False: something is missing or wrong, which the step shows, so the wizard stays here.</summary>
    public virtual Task<bool> SaveAsync() => Task.FromResult(true);

    /// <summary>The server's words for a request it refused, or that it cannot be reached</summary>
    protected static string Message(Exception e) => e is HttpRequestException ? Text.ErrorNetwork : e.Message;
}
