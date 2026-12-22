namespace StripWolf.Helpers;

/// <summary>What a helper remembers between two starts</summary>
/// <param name="Server">The server's address</param>
/// <param name="Key">The helper's key: a secret, although it opens nothing but the helper's endpoints</param>
/// <param name="Folders">The server's folders and where they are here; an empty place: not on this computer</param>
/// <param name="Speed">One of <see cref="SearchSpeeds"/>, null: the default</param>
public sealed record HelperSettings(string Server, string Key, HelperFolderPair[] Folders, string? Speed = null);

/// <summary>Port: keeps the <see cref="HelperSettings"/> where only the program's user can read them</summary>
public interface IHelperStore
{
    /// <summary>The stored settings, null when there are none (or they cannot be read)</summary>
    HelperSettings? Load();

    void Save(HelperSettings settings);

    /// <summary>Forgets the server; nothing happens when there are no settings</summary>
    void Delete();
}

/// <summary>How far a helper is set up</summary>
public enum HelperSetupStep
{
    /// <summary>It has no server yet</summary>
    Pair,

    /// <summary>It does not know where the server's folders are here</summary>
    Folders,

    /// <summary>It helps, unless it is paused</summary>
    Run,
}

/// <summary>What went wrong, until it is tried again</summary>
public enum HelperProblem
{
    /// <summary>What was entered is no address of a server</summary>
    Address,

    /// <summary>The code is wrong or has expired</summary>
    Code,

    /// <summary>The server does not answer</summary>
    Unreachable,

    /// <summary>The server is too old to have helpers, or no StripWolf Server</summary>
    TooOld,

    /// <summary>The server does not know this helper any more: an admin removed it</summary>
    Removed,
}

/// <summary>What a helper shows of itself (<see cref="HelperRunner.State"/>)</summary>
/// <param name="Step">How far it is set up</param>
/// <param name="Server">The address of its server (after it was removed there: of the last one)</param>
/// <param name="Phase">What it does in the step <see cref="HelperSetupStep.Run"/>, else and while it is paused null</param>
/// <param name="Paused">Its user paused it</param>
/// <param name="ServerVersion">In the phase <see cref="HelperPhase.OtherVersion"/>: the version of the server</param>
/// <param name="Fit">In that phase: which of the two needs an update</param>
/// <param name="Problem">What went wrong, null when nothing did</param>
/// <param name="Speed">One of <see cref="SearchSpeeds"/></param>
/// <param name="Progress">What it did since the program started</param>
/// <param name="Now">What it does now, and what the server has left</param>
/// <param name="BooksPerMinute">Over the last five minutes, null when it searched none</param>
/// <param name="BytesPerSecond">The pages read, over the same minutes; null when it read none</param>
/// <param name="ReadingShare">The part (0 to 1) of the search time of those minutes spent waiting for pages, null when it searched none</param>
/// <param name="Minutes">Each of the last 30 minutes, the oldest first; the last one is not over</param>
public sealed record HelperState(HelperSetupStep Step, string? Server, HelperPhase? Phase, bool Paused, string? ServerVersion, HelperFit Fit, HelperProblem? Problem, string Speed,
    HelperProgress Progress, HelperNow Now, double? BooksPerMinute, double? BytesPerSecond, double? ReadingShare, IReadOnlyList<HelperMinute> Minutes);

/// <summary>A minute of a helper</summary>
/// <param name="Start">When it began (UTC)</param>
/// <param name="Books">Books searched</param>
/// <param name="Codes">Of those, books with a code</param>
/// <param name="Bytes">Their pages, encoded as in the comics</param>
public sealed record HelperMinute(DateTime Start, int Books, int Codes, long Bytes);

/// <summary>A folder of the server and where it is on the helper's computer</summary>
/// <param name="Library">The library, null for a folder that is no library's</param>
/// <param name="Server">The folder on the server</param>
/// <param name="Local">The same folder here; empty: its pages are read through the server</param>
/// <param name="Found">The folder is there and may be the server's</param>
public sealed record HelperPlace(string? Library, string Server, string? Local, bool Found)
{
    /// <summary>The folder is there, but it has none of the server's comics: another one was chosen (<see cref="Found"/> is false)</summary>
    public bool IsOther { get; init; }
}
