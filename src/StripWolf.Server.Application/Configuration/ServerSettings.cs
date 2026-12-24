using System.Globalization;

namespace StripWolf.Server.Application.Configuration;

/// <summary>Where the value a setting has comes from</summary>
public enum ServerSettingSource
{
    /// <summary>The built-in default: neither the container nor an admin set it</summary>
    Default,

    /// <summary>The container's configuration (environment variables <c>StripWolf__Name</c>, appsettings.json, command line)</summary>
    Container,

    /// <summary>An admin's value from the browser, stored in the database; wins over the container's</summary>
    Override,
}

/// <summary>One setting as the admin page shows it</summary>
/// <param name="Definition">What the setting is</param>
/// <param name="Value">The value it has now: the override when there is one, else the container's value (empty for a secret)</param>
/// <param name="Source">Where <paramref name="Value"/> comes from</param>
/// <param name="ContainerValue">The value without an override: the container's or the built-in default (empty for a secret)</param>
/// <param name="ContainerSet">The container sets the setting (or a secret has a value without an override)</param>
/// <param name="RunningValue">The value the running server uses (differs from <paramref name="Value"/> until the restart a <see cref="ServerSettingApply.Restart"/> setting needs; empty for a secret)</param>
/// <param name="ValueSet">A secret has a value now; for other settings whether <paramref name="Value"/> is not empty</param>
/// <param name="RestartNeeded">The saved value takes effect only after the server is restarted</param>
public sealed record ServerSettingState(
    ServerSettingDefinition Definition,
    string Value,
    ServerSettingSource Source,
    string ContainerValue,
    bool ContainerSet,
    string RunningValue,
    bool ValueSet,
    bool RestartNeeded);

/// <summary>
/// Server-wide settings that admins change in the browser on top of the container's configuration (docs/install.md, "Settings in the
/// browser"). The container's values (<see cref="StripWolfOptions"/>, bound at start-up) stay the base; an admin's value is stored in
/// the database (<see cref="IServerSettingRepository"/>, names <c>option:&lt;key&gt;</c>) and wins over it until it is reset.
/// <para>
/// The stored values are put into the one <see cref="StripWolfOptions"/> instance by <see cref="LoadAsync"/> before any other
/// service is made (<c>InitializeStripWolfAsync</c>), so every service sees them as if the container had set them. A change of a
/// <see cref="ServerSettingApply.Live"/> setting is written into the options at once (the services read it every time); a change of a
/// <see cref="ServerSettingApply.Restart"/> setting is only saved and waits for the next start, so a half-applied value (a pool sized
/// by the old number, a counter by the new) never happens.
/// </para>
/// </summary>
public sealed class ServerSettings
{
    /// <summary>The prefix of the stored overrides' names</summary>
    public const string StorePrefix = "option:";

    private readonly StripWolfOptions _options;
    private readonly IServerSettingRepository _store;
    private readonly ILogger<ServerSettings> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, string> _container = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _defaults = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _overrides = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _running = new(StringComparer.Ordinal);
    private bool _loaded;

    public ServerSettings(StripWolfOptions options, IServerSettingRepository store, ILogger<ServerSettings> logger)
    {
        _options = options;
        _store = store;
        _logger = logger;
        // made before LoadAsync changes anything: the options hold the container's values here
        var defaults = new StripWolfOptions();
        foreach (var definition in ServerSettingDefinitions.All)
        {
            _container[definition.Key] = definition.Read(options);
            _defaults[definition.Key] = definition.Read(defaults);
            _running[definition.Key] = _container[definition.Key];
        }
    }

    /// <summary>
    /// Reads the stored overrides and puts them into the options (once; later calls do nothing). An override that is no longer valid
    /// (a newer server with other limits) is logged; a number is moved to the nearest allowed one, anything else is left out.
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_loaded)
            {
                return;
            }
            foreach (var definition in ServerSettingDefinitions.All)
            {
                var stored = await _store.GetAsync(StorePrefix + definition.Key, cancellationToken);
                if (stored is null)
                {
                    continue;
                }
                if (definition.Normalize(stored, out var error) is not { } value)
                {
                    if (definition.Nearest(stored) is not { } nearest)
                    {
                        _logger.LogWarning("Ignoring the saved setting {Key}: {Error}", definition.Key, error);
                        continue;
                    }
                    _logger.LogWarning("The saved setting {Key} is {Stored}, using {Value}: {Error}", definition.Key, stored, nearest, error);
                    value = nearest;
                }
                _overrides[definition.Key] = value;
                definition.Write(_options, value);
                _running[definition.Key] = definition.Read(_options);
                _logger.LogInformation("Setting {Key} comes from the browser, not the container", definition.Key);
            }
            _loaded = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Every setting with its value, its origin and whether it waits for a restart</summary>
    public async Task<IReadOnlyList<ServerSettingState>> ListAsync(CancellationToken cancellationToken = default)
    {
        await LoadAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return ServerSettingDefinitions.All.Select(State).ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Any saved value waits for a restart</summary>
    public async Task<bool> RestartNeededAsync(CancellationToken cancellationToken = default) =>
        (await ListAsync(cancellationToken)).Any(state => state.RestartNeeded);

    /// <summary>
    /// Saves the values of <paramref name="values"/> (key → value) and resets the settings of <paramref name="reset"/> to the
    /// container's values, all or nothing: an unknown key or an invalid value changes nothing and throws a bad request. A value equal
    /// to the container's is saved too (it then stays when the container's changes); reset to follow the container again.
    /// </summary>
    public async Task<IReadOnlyList<ServerSettingState>> UpdateAsync(IReadOnlyDictionary<string, string?> values, IReadOnlyCollection<string> reset,
        CancellationToken cancellationToken = default)
    {
        var changes = new List<(ServerSettingDefinition Definition, string? Value)>();
        foreach (var (key, raw) in values)
        {
            var definition = ServerSettingDefinitions.Find(key) ?? throw ServiceException.BadRequest($"Unknown setting {key}");
            if (definition.Normalize(raw, out var error) is not { } value)
            {
                throw ServiceException.BadRequest(error ?? $"Invalid value of {definition.Key}");
            }
            changes.Add((definition, value));
        }
        foreach (var key in reset)
        {
            var definition = ServerSettingDefinitions.Find(key) ?? throw ServiceException.BadRequest($"Unknown setting {key}");
            if (changes.Any(change => change.Definition == definition))
            {
                throw ServiceException.BadRequest($"{definition.Key} is both changed and reset");
            }
            changes.Add((definition, null));
        }

        await LoadAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            CheckTogether(changes);
            foreach (var (definition, value) in changes)
            {
                await _store.SetAsync(StorePrefix + definition.Key, value, cancellationToken);
                if (value is null)
                {
                    _overrides.Remove(definition.Key);
                }
                else
                {
                    _overrides[definition.Key] = value;
                }
                if (definition.Apply == ServerSettingApply.Live)
                {
                    definition.Write(_options, value ?? _container[definition.Key]);
                    _running[definition.Key] = definition.Read(_options);
                }
                _logger.LogInformation(value is null ? "Setting {Key} reset to the container's value" : "Setting {Key} changed in the browser", definition.Key);
            }
            return ServerSettingDefinitions.All.Select(State).ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Settings that must fit each other (<see cref="ServerSettingDefinition.NotAbove"/>) as they will be after <paramref name="changes"/>;
    /// only pairs that are changed are checked, so a pair the container sets wrongly never keeps an admin from saving something else
    /// </summary>
    private void CheckTogether(IReadOnlyList<(ServerSettingDefinition Definition, string? Value)> changes)
    {
        foreach (var lower in ServerSettingDefinitions.All)
        {
            if (lower.NotAbove is not { } key || !changes.Any(change => change.Definition == lower || change.Definition.Key == key))
            {
                continue;
            }
            var upper = ServerSettingDefinitions.Find(key)!;
            if (Number(lower) is { } low && Number(upper) is { } high && low > high)
            {
                throw ServiceException.BadRequest($"{lower.Key} ({low}) must not be higher than {upper.Key} ({high}): {lower.NotAboveWhy}");
            }
        }

        // null: switched off, so there is nothing to compare
        long? Number(ServerSettingDefinition definition)
        {
            var changed = changes.FirstOrDefault(change => change.Definition == definition);
            var value = (changed.Definition is null ? _overrides.GetValueOrDefault(definition.Key) : changed.Value) ?? _container[definition.Key];
            return value != definition.Off && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
        }
    }

    private ServerSettingState State(ServerSettingDefinition definition)
    {
        var container = _container[definition.Key];
        var overridden = _overrides.TryGetValue(definition.Key, out var stored);
        var value = overridden ? stored! : container;
        var running = _running[definition.Key];
        // compared in the normal form, so "4" and " 4" or a list's spacing are the same value
        var restart = definition.Apply == ServerSettingApply.Restart && !string.Equals(Normal(definition, value), Normal(definition, running), StringComparison.Ordinal);
        var containerSet = !string.Equals(Normal(definition, container), Normal(definition, _defaults[definition.Key]), StringComparison.Ordinal);
        var source = overridden ? ServerSettingSource.Override : containerSet ? ServerSettingSource.Container : ServerSettingSource.Default;
        return definition.Kind == ServerSettingKind.Secret
            ? new ServerSettingState(definition, "", source, "", container.Length > 0, "", value.Length > 0, restart)
            : new ServerSettingState(definition, value, source, container, containerSet, running, value.Length > 0, restart);
    }

    private static string Normal(ServerSettingDefinition definition, string value) => definition.Normalize(value, out _) ?? value;
}
