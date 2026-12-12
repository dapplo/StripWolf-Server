using StripWolf.Server.Domain;


namespace StripWolf.Server.Application.Persistence;

/// <summary>What an admin decided about one file (<c>file_override.action</c>)</summary>
public enum FileOverride
{
    /// <summary>Treat the file as a comic anyway: it is part of the catalogue whatever its classification</summary>
    Include,

    /// <summary>Keep the file out of the catalogue (reason IGNORED_BY_ADMIN)</summary>
    Ignore,
}
