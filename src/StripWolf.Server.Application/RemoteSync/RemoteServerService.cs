namespace StripWolf.Server.Application.RemoteSync;

/// <summary>What an admin enters for a remote server on the Remote servers page</summary>
/// <param name="Name">A name for it ("Tom's Komga")</param>
/// <param name="Kind">One of <see cref="RemoteKinds"/></param>
/// <param name="Url">Its address</param>
/// <param name="ApiKey">Its API key; null or empty keeps the stored one (required for a new server)</param>
/// <param name="Sync">Sync its books (docs/remote-sync.md); off: it is only used to pick books to import</param>
public sealed record RemoteServerRequest(string? Name, string? Kind, string? Url, string? ApiKey, bool Sync);

/// <summary>
/// The remote servers (the Remote servers page): one place for the address and API key of every remote Komga or StripWolf Server,
/// used by the sync (<see cref="RemoteSyncService"/>, only for servers with <see cref="RemoteServer.Sync"/>) and by imports from a
/// remote (<see cref="Imports.RemoteImportService"/>). Keys are stored sealed (<see cref="RemoteKeySealer"/>) and never leave the
/// server: the browser sees remote libraries, series, books and covers only through this server. A remote added as Komga that is a
/// StripWolf Server is refused (its own API applies its sharing settings and permissions).
/// </summary>
public sealed class RemoteServerService(IRemoteSyncRepository repository, IRemoteServers servers, RemoteKeySealer sealer, ILogger<RemoteServerService> logger)
{
    private const int MaxNameLength = 100;
    private const int MaxKeyLength = 512;

    public Task<List<RemoteServer>> ListAsync(CancellationToken cancellationToken) => repository.ListRemotesAsync(cancellationToken);

    public async Task<RemoteServer> GetAsync(string id, CancellationToken cancellationToken) =>
        await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();

    /// <summary>Adds a remote server; its sync settings start empty (nothing is synced until an admin maps its libraries)</summary>
    public async Task<RemoteServer> CreateAsync(RemoteServerRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ApiKey))
        {
            throw ServiceException.BadRequest("apiKey is required");
        }
        var remote = Connection(new RemoteServer(), request.Name, request.Kind, request.Url, request.ApiKey) with { Sync = request.Sync };
        var created = await AddAsync(remote, request.ApiKey, cancellationToken);
        logger.LogInformation("Remote server {Name} ({Kind} {Url}) added", created.Name, created.Kind, created.Url);
        return created;
    }

    /// <summary>Changes a remote server's address, key, name or whether it syncs; its sync settings stay</summary>
    public async Task<RemoteServer> UpdateAsync(string id, RemoteServerRequest request, CancellationToken cancellationToken)
    {
        var current = await GetAsync(id, cancellationToken);
        var remote = Connection(current, request.Name, request.Kind, request.Url, request.ApiKey) with { Sync = request.Sync };
        return await SaveAsync(remote, request.ApiKey, saveLibraries: false, cancellationToken);
    }

    /// <summary>Stores a new remote with its key (the key is sealed with the id the repository assigns)</summary>
    internal async Task<RemoteServer> AddAsync(RemoteServer remote, string apiKey, CancellationToken cancellationToken)
    {
        var key = apiKey.Trim();
        // the key is bound to the id, which the repository assigns: store a placeholder, then seal with the real id
        var created = await repository.AddRemoteAsync(remote with { KeyHint = RemoteKeySealer.Hint(key) }, [], cancellationToken);
        return await repository.UpdateRemoteAsync(created, sealer.Seal(created.Id, key), saveLibraries: false, cancellationToken) ?? created;
    }

    /// <summary>Saves a remote; a non-empty <paramref name="apiKey"/> replaces the stored key</summary>
    internal async Task<RemoteServer> SaveAsync(RemoteServer remote, string? apiKey, bool saveLibraries, CancellationToken cancellationToken)
    {
        byte[]? sealedKey = null;
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            sealedKey = sealer.Seal(remote.Id, apiKey.Trim());
            remote = remote with { KeyHint = RemoteKeySealer.Hint(apiKey.Trim()) };
        }
        return await repository.UpdateRemoteAsync(remote, sealedKey, saveLibraries, cancellationToken) ?? throw ServiceException.NotFound();
    }

    /// <summary>The checked name, kind and address of a remote (the key only checked for its length)</summary>
    internal static RemoteServer Connection(RemoteServer current, string? name, string? kind, string? url, string? apiKey)
    {
        name = name?.Trim() ?? "";
        if (name.Length is 0 or > MaxNameLength)
        {
            throw ServiceException.BadRequest($"name must have 1 to {MaxNameLength} characters");
        }
        if (kind is null || !RemoteKinds.All.Contains(kind))
        {
            throw ServiceException.BadRequest("kind must be KOMGA or STRIPWOLF");
        }
        if (!PairingAddress.TryNormalize(url, out var normalized, out var error))
        {
            throw ServiceException.BadRequest(error ?? "Invalid url");
        }
        if (apiKey is { Length: > MaxKeyLength })
        {
            throw ServiceException.BadRequest("apiKey is too long");
        }
        return current with { Name = name, Kind = kind, Url = normalized };
    }

    /// <summary>
    /// Checks a remote before it is saved (or a saved one, with <paramref name="remoteId"/> and no key): reachable, the key works, the
    /// kind is right (a StripWolf Server added as Komga is refused). Returns the libraries it offers.
    /// </summary>
    public async Task<IReadOnlyList<RemoteLibrary>> TestAsync(string? kind, string? url, string? apiKey, string? remoteId, CancellationToken cancellationToken)
    {
        if (kind is null || !RemoteKinds.All.Contains(kind))
        {
            throw ServiceException.BadRequest("kind must be KOMGA or STRIPWOLF");
        }
        if (!PairingAddress.TryNormalize(url, out var normalized, out var error))
        {
            throw ServiceException.BadRequest(error ?? "Invalid url");
        }
        var key = apiKey?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            key = remoteId is null ? null : await KeyOfAsync(remoteId, cancellationToken);
            if (key is null)
            {
                throw ServiceException.BadRequest("apiKey is required");
            }
        }
        var endpoint = new RemoteEndpoint(kind, normalized, key);
        await CheckKindAsync(endpoint, cancellationToken);
        return await servers.LibrariesAsync(endpoint, cancellationToken);
    }

    // ----- browsing a remote (picking books to import) -----

    /// <summary>The libraries a saved remote offers</summary>
    public async Task<IReadOnlyList<RemoteLibrary>> LibrariesAsync(string id, CancellationToken cancellationToken)
    {
        var endpoint = await EndpointAsync(id, cancellationToken);
        await CheckKindAsync(endpoint, cancellationToken);
        return await servers.LibrariesAsync(endpoint, cancellationToken);
    }

    /// <summary>A page of a saved remote's series (of one library when set), filtered by a part of the title</summary>
    public async Task<RemoteSeriesPage> SeriesAsync(string id, string? libraryId, string? search, string? cursor, CancellationToken cancellationToken) =>
        await servers.SeriesAsync(await EndpointAsync(id, cancellationToken), libraryId, search, cursor, cancellationToken);

    /// <summary>The books of one series of a saved remote</summary>
    public async Task<IReadOnlyList<RemoteBook>> SeriesBooksAsync(string id, string seriesId, CancellationToken cancellationToken) =>
        await servers.SeriesBooksAsync(await EndpointAsync(id, cancellationToken), seriesId, cancellationToken);

    /// <summary>The cover of a series or book of a saved remote, null when it has none</summary>
    public async Task<RemoteImage?> ThumbnailAsync(string id, bool series, string itemId, CancellationToken cancellationToken) =>
        await servers.ThumbnailAsync(await EndpointAsync(id, cancellationToken), series, itemId, cancellationToken);

    // ----- keys -----

    /// <summary>A remote added as Komga must not be a StripWolf Server: those are read through their own API, where their permissions apply</summary>
    public async Task CheckKindAsync(RemoteEndpoint endpoint, CancellationToken cancellationToken)
    {
        if (endpoint.Kind == RemoteKinds.Komga && await servers.IsStripWolfAsync(endpoint, cancellationToken))
        {
            throw new RemoteException(RemoteErrors.IsStripWolf, "This is a StripWolf Server: add it as StripWolf, so its sharing settings and permissions apply");
        }
    }

    /// <summary>How to reach a saved remote: its address with its unsealed key</summary>
    public async Task<RemoteEndpoint> EndpointAsync(string id, CancellationToken cancellationToken)
    {
        var remote = await GetAsync(id, cancellationToken);
        var key = await KeyOfAsync(id, cancellationToken)
            ?? throw new RemoteException(RemoteErrors.Unauthorized, "The stored API key cannot be read (the server secret changed): enter it again");
        return new RemoteEndpoint(remote.Kind, remote.Url, key);
    }

    private async Task<string?> KeyOfAsync(string remoteId, CancellationToken cancellationToken) =>
        await repository.GetSealedKeyAsync(remoteId, cancellationToken) is { } sealedKey ? sealer.Open(remoteId, sealedKey) : null;
}
