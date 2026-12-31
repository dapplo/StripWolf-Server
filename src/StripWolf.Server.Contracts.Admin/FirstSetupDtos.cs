namespace StripWolf.Server.Contracts.Admin;

/// <summary>The values of <see cref="FirstSetupDto.State"/></summary>
public static class FirstSetupStates
{
    /// <summary>A server without a library that nobody has set up yet: the browser opens the wizard</summary>
    public const string New = "NEW";

    /// <summary>Begun and not finished: the browser offers to go on</summary>
    public const string Started = "STARTED";

    /// <summary>Finished or skipped, or not needed</summary>
    public const string Done = "DONE";
}

/// <summary>
/// <c>GET</c> and <c>PUT /api/stripwolf/v1/admin/server/setup</c> (admins): how far the setup wizard of a new server is
/// (docs/stripwolf-api.md, "Setup wizard")
/// </summary>
/// <param name="State">One of <see cref="FirstSetupStates"/>; a <c>PUT</c> takes <c>STARTED</c> and <c>DONE</c></param>
/// <param name="Step">The step to go on with while it is <c>STARTED</c>, else null</param>
public sealed record FirstSetupDto(string State, string? Step);
