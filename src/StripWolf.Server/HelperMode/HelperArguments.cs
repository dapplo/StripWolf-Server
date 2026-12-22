using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Application.Identification;

namespace StripWolf.Server.HelperMode;

/// <summary>The command line of <c>StripWolf.Server helper</c> (docs/helpers.md)</summary>
internal sealed class HelperArguments
{
    public const string Usage = """
        StripWolf.Server helper: this computer helps a StripWolf Server to search comics for barcodes and ISBNs.

        Without options it asks for what it needs the first time and remembers it.

          --server <address>       the server, such as http://nas:25600
          --code <code>            the code from the server's page "Helpers"
          --name <name>            how the server lists this computer (default: its name)
          --map <server>=<here>    a folder of the server and where it is on this computer, such as
                                   /comics=\\nas\comics; once per folder. Empty after the "=": not on this computer
          --speed <speed>          QUIET (one book at a time), BALANCED (half the processors, default) or FAST
          --data <folder>          where the settings are kept (default: data/helper next to the program)
          --setup                  ask for everything again
          --verbose                write more
        """;

    public string? Server { get; private set; }

    public string? Code { get; private set; }

    public string? Name { get; private set; }

    public string? Speed { get; private set; }

    public string? Data { get; private set; }

    public List<HelperFolderPair> Folders { get; } = [];

    public bool Setup { get; private set; }

    public bool Verbose { get; private set; }

    public bool Help { get; private set; }

    /// <summary>Reads the arguments; false with what is wrong with them</summary>
    public static bool TryParse(IReadOnlyList<string> args, out HelperArguments parsed, out string error)
    {
        parsed = new HelperArguments();
        error = "";
        for (var index = 0; index < args.Count; index++)
        {
            var name = args[index];
            switch (name)
            {
                case "--setup":
                    parsed.Setup = true;
                    continue;
                case "--verbose":
                    parsed.Verbose = true;
                    continue;
                case "--help" or "-h" or "-?" or "/?":
                    parsed.Help = true;
                    continue;
                case "--server" or "--code" or "--name" or "--map" or "--speed" or "--data" when index + 1 < args.Count:
                    break;
                default:
                    error = name.StartsWith("--", StringComparison.Ordinal) && index + 1 == args.Count ? $"{name} is unknown or its value is missing" : $"Unknown option {name}";
                    return false;
            }
            var value = args[++index].Trim();
            switch (name)
            {
                case "--server":
                    parsed.Server = value;
                    break;
                case "--code":
                    parsed.Code = value;
                    break;
                case "--name":
                    parsed.Name = value;
                    break;
                case "--data":
                    parsed.Data = value;
                    break;
                case "--speed":
                    parsed.Speed = IdentificationSpeeds.All.FirstOrDefault(speed => string.Equals(speed, value, StringComparison.OrdinalIgnoreCase));
                    if (parsed.Speed is null)
                    {
                        error = $"--speed must be one of {string.Join(", ", IdentificationSpeeds.All)}";
                        return false;
                    }
                    break;
                case "--map":
                    var separator = value.IndexOf('=', StringComparison.Ordinal);
                    if (separator <= 0)
                    {
                        error = "--map needs the server's folder and this computer's, such as /comics=\\\\nas\\comics";
                        return false;
                    }
                    parsed.Folders.Add(new HelperFolderPair(value[..separator].Trim(), value[(separator + 1)..].Trim()));
                    break;
            }
        }
        return true;
    }
}
