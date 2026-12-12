

namespace StripWolf.Server.Application.Persistence;

/// <summary>A pairing as its owner sees it</summary>
public sealed record PairingRecord(string Id, string UserId, DateTime Expires, string BaseUrl, string? RedeemedDevice, string? ApiKeyId, DateTime? RedeemedDate);


/// <summary>What a redeemed pairing gives the app (<see cref="ApiKeyId"/> and <see cref="Comment"/> null for a browser sign-in)</summary>
public sealed record RedeemedPairing(string PairingId, string UserId, string Email, string BaseUrl, string? ApiKeyId, string? Comment);
