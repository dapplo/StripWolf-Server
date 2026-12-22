namespace StripWolf.Server.HelperMode;

/// <summary>The address of a server as someone types it</summary>
internal static class HelperAddress
{
    /// <summary>The address as the server is asked at; without http:// it is added. Null when it is none.</summary>
    public static string? Normalize(string address) =>
        Domain.PairingAddress.TryNormalize(address.Contains("://", StringComparison.Ordinal) ? address : "http://" + address, out var normalized, out _) ? normalized : null;
}
