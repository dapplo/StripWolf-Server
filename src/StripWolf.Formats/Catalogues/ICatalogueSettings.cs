namespace StripWolf.Formats.Catalogues;

/// <summary>
/// How the catalogues are asked (docs/isbn-lookup.md). Keys and accounts belong to whoever runs the program: each user enters their
/// own, none is built in.
/// </summary>
public interface ICatalogueSettings
{
    /// <summary>The catalogues (<see cref="LookupSources"/>) for ISBNs whose group has no list of its own, in order; empty: <see cref="LookupSources.Default"/></summary>
    List<string> Sources { get; }

    /// <summary>Lists that replace the built-in one of an ISBN prefix ("9783" or "978-3", <see cref="IsbnSourceGroups"/>). Replace the instance to change it, never its content</summary>
    Dictionary<string, List<string>> SourcesByGroup { get; }

    /// <summary>The user's Google Books API key, or null (Google's anonymous daily quota is often 0)</summary>
    string? GoogleBooksApiKey { get; }

    /// <summary>A contact address for the User-Agent, or null</summary>
    string? ContactEmail { get; }

    /// <summary>The API token of the user's metron.cloud account; without one (or user name and password) Metron is never asked</summary>
    string? MetronApiToken { get; }

    /// <summary>The older way to sign in to Metron, used with <see cref="MetronPassword"/> while there is no token</summary>
    string? MetronUsername { get; }

    /// <inheritdoc cref="MetronUsername" />
    string? MetronPassword { get; }

    /// <summary>
    /// The user name of the user's comics.org account (Grand Comics Database), used with <see cref="GcdPassword"/>; without an account
    /// it answers only a few requests an hour
    /// </summary>
    string? GcdUsername => null;

    /// <inheritdoc cref="GcdUsername" />
    string? GcdPassword => null;

    /// <summary>Least time between two requests to the same catalogue (Open Library allows one per second without a contact)</summary>
    int RequestIntervalMilliseconds { get; }

    /// <summary>Longest time one request may take</summary>
    int TimeoutSeconds { get; }
}
