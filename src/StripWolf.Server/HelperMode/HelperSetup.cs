using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Domain;

namespace StripWolf.Server.HelperMode;

/// <summary>
/// Finds out what a helper needs to know: from its stored settings and options, else by asking (<paramref name="input"/> null: nobody
/// is there to answer, so what is missing is an error)
/// </summary>
internal sealed class HelperSetup(IHelperServer server, string folder, HelperArguments arguments, TextReader? input, TextWriter output)
{
    private bool _paired;

    public bool CanAsk => input is not null;

    /// <summary>The settings to work with, stored; null (after saying why) when something is missing</summary>
    /// <exception cref="HelperServerException">The server cannot be reached, or refused the code given as an option.</exception>
    public async Task<HelperSettings?> GetAsync(CancellationToken cancellationToken)
    {
        // what the options ask for is done once: later rounds (the server removed this helper) ask
        var settings = _paired || !(arguments.Setup || arguments.Code is not null) ? HelperSettings.Load(folder) : null;
        if (settings is not null && arguments.Server is { } wanted && Normalize(wanted) != settings.Server)
        {
            settings = null;
        }
        if (settings is null)
        {
            settings = await PairAsync(cancellationToken);
            if (settings is null)
            {
                return null;
            }
            settings.Save(folder);
        }
        _paired = true;
        var folders = await FoldersAsync(settings, cancellationToken);
        if (!folders.SequenceEqual(settings.Folders))
        {
            settings = settings with { Folders = folders };
            settings.Save(folder);
        }
        return settings;
    }

    private async Task<HelperSettings?> PairAsync(CancellationToken cancellationToken)
    {
        var (given, code) = (arguments.Server, _paired ? null : arguments.Code);
        if (input is null && (given is null || code is null))
        {
            await output.WriteLineAsync("This helper is not paired with a server yet: give --server and --code (the server's page \"Helpers\" makes one).");
            return null;
        }
        while (true)
        {
            given ??= await AskAsync("Address of the server, such as http://nas:25600: ", cancellationToken);
            if (given is null)
            {
                return null;
            }
            if (Normalize(given) is not { } address)
            {
                await output.WriteLineAsync($"\"{given}\" is no address of a server.");
                given = null;
                if (input is null)
                {
                    return null;
                }
                continue;
            }
            code ??= await AskAsync("Code from the server's page \"Helpers\": ", cancellationToken);
            if (code is null)
            {
                return null;
            }
            try
            {
                var answer = await server.PairAsync(address, new HelperPairRequest(code, arguments.Name ?? Environment.MachineName), cancellationToken);
                await output.WriteLineAsync($"Paired with {answer.ServerName} ({answer.ServerVersion}).");
                return new HelperSettings(address, answer.Key, []);
            }
            catch (HelperServerException exception) when (input is not null)
            {
                await output.WriteLineAsync(exception.Message + ".");
                code = null;
                if (exception.Problem != HelperServerProblem.NotAllowed)
                {
                    given = null;
                }
            }
        }
    }

    /// <summary>Where the server's folders are here: as given, as stored, beside one already known, or as answered</summary>
    private async Task<HelperFolderPair[]> FoldersAsync(HelperSettings settings, CancellationToken cancellationToken)
    {
        HelperFolders known;
        try
        {
            known = await server.FoldersAsync(new HelperConnection(settings.Server, settings.Key), cancellationToken);
        }
        catch (HelperServerException exception) when (exception.Problem == HelperServerProblem.Unreachable && settings.Folders.Length > 0)
        {
            // the server is off at the moment: the worker waits for it
            return settings.Folders;
        }
        // the options first; a folder of theirs may also be one above the libraries' (/comics for /comics/English)
        List<HelperFolderPair> folders = [.. arguments.Folders];
        folders.AddRange(settings.Folders.Where(stored => folders.All(pair => pair.Server != stored.Server)));
        foreach (var library in known.Folders.DistinctBy(library => library.Path))
        {
            if (folders.Any(pair => pair.Server == library.Path) || new HelperFolderMap(folders).LocalPath(library.Path) is { } inside && Directory.Exists(inside))
            {
                continue;
            }
            var local = Beside(library.Path, folders);
            if (local is null && input is not null)
            {
                await output.WriteLineAsync($"The comics of \"{library.Library}\" are in {library.Path} on the server.");
                local = await AskFolderAsync(cancellationToken);
            }
            else if (local is not null)
            {
                await output.WriteLineAsync($"The comics of \"{library.Library}\" ({library.Path}) are taken from {local}.");
            }
            folders.Add(new HelperFolderPair(library.Path, local ?? ""));
        }
        foreach (var pair in folders.Where(pair => pair.Local.Length > 0 && !Directory.Exists(pair.Local)))
        {
            await output.WriteLineAsync($"{pair.Local} is not there: the pages of its comics are read through the server.");
        }
        return [.. folders];
    }

    private async Task<string?> AskFolderAsync(CancellationToken cancellationToken)
    {
        while (await AskAsync("The same folder on this computer (Enter: read the pages through the server): ", cancellationToken) is { Length: > 0 } answer)
        {
            // a folder dragged into the window comes in quotes
            var path = answer.Trim('"');
            if (Path.IsPathFullyQualified(path) && Directory.Exists(path))
            {
                return path;
            }
            await output.WriteLineAsync($"There is no folder {path} here.");
        }
        return null;
    }

    /// <summary>A folder beside a known one: with /comics/English at \\nas\comics\English, /comics/Deutsch is \\nas\comics\Deutsch when that exists</summary>
    private static string? Beside(string serverPath, IEnumerable<HelperFolderPair> folders)
    {
        var name = serverPath[(serverPath.LastIndexOfAny(['/', '\\']) + 1)..];
        foreach (var pair in folders.Where(pair => pair.Local.Length > 0))
        {
            var cut = pair.Server.LastIndexOfAny(['/', '\\']);
            if (cut < 0 || serverPath.Length != cut + 1 + name.Length || !serverPath.StartsWith(pair.Server[..(cut + 1)], StringComparison.Ordinal)
                || !string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(pair.Local)), pair.Server[(cut + 1)..], StringComparison.OrdinalIgnoreCase)
                || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(pair.Local)) is not { } parent)
            {
                continue;
            }
            if (Path.Combine(parent, name) is var local && Directory.Exists(local))
            {
                return local;
            }
        }
        return null;
    }

    /// <summary>The answer, null when there is none (the input ended)</summary>
    private async Task<string?> AskAsync(string question, CancellationToken cancellationToken)
    {
        if (input is null)
        {
            return null;
        }
        await output.WriteAsync(question);
        await output.FlushAsync(cancellationToken);
        // a console read cannot be cancelled: the wait for it can
        return (await Task.Run(input.ReadLine, CancellationToken.None).WaitAsync(cancellationToken))?.Trim();
    }

    /// <summary>The address as the server is asked at; without http:// it is added. Null when it is none.</summary>
    private static string? Normalize(string address) =>
        PairingAddress.TryNormalize(address.Contains("://", StringComparison.Ordinal) ? address : "http://" + address, out var normalized, out _) ? normalized : null;
}
