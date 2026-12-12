
namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>PairingRepository</c></summary>
public interface IPairingRepository
{
    /// <summary>
    /// Stores a pairing for the user (bound to their security stamp). When the user already has <paramref name="maxActive"/>
    /// unused pairings, the oldest ones are deleted. Null when the user does not exist.
    /// </summary>
    Task<string?> CreateAsync(string userId, string codeHash, string shortHash, string? deviceName, string baseUrl, DateTime expires, int maxActive, CancellationToken cancellationToken = default);

    /// <summary>One of the user's pairings, null when unknown, not theirs or cleaned up</summary>
    Task<PairingRecord?> GetAsync(string id, string userId, CancellationToken cancellationToken = default);

    /// <summary>Deletes one of the user's pairings (cancels an unused code); false when unknown or not theirs</summary>
    Task<bool> DeleteAsync(string id, string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Redeems a pairing by the hash of its long code (<paramref name="shortCode"/> false) or of its short code: when it exists, is
    /// unused, unexpired and the user's security stamp is unchanged, stores the API key (hash only) with the comment
    /// "StripWolf on &lt;device&gt;" (made unique among the user's keys) and marks the pairing used. Null otherwise, without saying why.
    /// Without <paramref name="apiKeyHash"/> (a browser sign-in) no key is created; the pairing is only marked used, and the caller
    /// issues a session.
    /// </summary>
    Task<RedeemedPairing?> RedeemAsync(string codeHash, bool shortCode, string? apiKeyHash, string? deviceName, CancellationToken cancellationToken = default);
}
