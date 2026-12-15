namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ServerSettingRepository</c></summary>
public interface IServerSettingRepository
{
    /// <summary>The value of the setting <paramref name="name"/>, or null when it is not set</summary>
    Task<string?> GetAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Sets the setting <paramref name="name"/>; null removes it</summary>
    Task SetAsync(string name, string? value, CancellationToken cancellationToken = default);
}
