namespace StripWolf.Helpers;

/// <summary>Port: what a program brings along to be a helper (docs/helpers.md), besides the tools of the searches</summary>
public interface IHelperProgram : ISearchTools
{
    /// <summary>The program and its version, as the server's page Helpers shows it</summary>
    string Version { get; }

    /// <summary>One of <see cref="SearchSpeeds"/>; counts from the next run of the <see cref="HelperWorker"/></summary>
    string Speed { get; set; }

    /// <summary>The text recognition runs here; after a change call <see cref="HelperRunner.RestartAsync"/></summary>
    bool CanReadText { get; }

    /// <summary>
    /// Whether to help with these settings now. Asked before the work starts and every half minute of it, so a laptop can stop when it is
    /// carried out of the home network; while the answer is no, the helper is in the phase <see cref="HelperPhase.NotAllowedHere"/> and
    /// asks nothing of the server. After a change of mind call <see cref="HelperRunner.RestartAsync"/>. A program that does not care always may.
    /// </summary>
    Task<bool> MayHelpAsync(HelperSettings settings, CancellationToken cancellationToken) => Task.FromResult(true);

    /// <summary>How many books are searched side by side (<see cref="SearchSpeeds.Books"/>, with text recognition also <see cref="SearchSpeeds.TextBooksByMemory"/>)</summary>
    int SearchesAtOnce { get; }

    /// <summary>
    /// Loads the models of the text recognition, for one search at a time; disposing the reader unloads them. The long edge its text
    /// detection works at is the server's (<see cref="HelperLibrary.DetectionSide"/>), so both read the same.
    /// </summary>
    Task<ITextReader> LoadTextReaderAsync(int detectionSide, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a book of the server from its file on this computer. Null when this program cannot read such a file: its pages come from
    /// the server then.
    /// </summary>
    /// <param name="book">The book</param>
    /// <param name="file">Its file here, null when only <paramref name="converted"/> is</param>
    /// <param name="converted">The CBZ the server made from it here, null when there is none: quicker to read than the file</param>
    /// <param name="wanted">The pages the searches may ask for: a file that can only be read from its start is best read once for them</param>
    ISearchPages? Open(HelperBook book, string? file, string? converted, IReadOnlyCollection<int> wanted);

    /// <summary>Nothing was searched for a while and the models are unloaded: free memory can go back to the system</summary>
    void ReleaseMemory();

    /// <summary>A line about something the program's owner may want to know</summary>
    void LogWarning(string message, Exception? exception = null);
}
