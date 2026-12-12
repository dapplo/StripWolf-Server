using StripWolf.Server.Domain;
using System.Globalization;


namespace StripWolf.Server.Application.Persistence;

/// <summary>The parts of a full sync pass, in order</summary>
public enum SyncPhase
{
    Series = 0,
    Book = 1,
    ReadProgress = 2,
    ReadLists = 3,
    Collections = 4,
}


/// <summary>
/// Where a full sync pass continues: the cursor the pass started at, the phase and the last id returned. Its text form
/// (<c>cursor.phase.afterId</c>) is the opaque <c>continuation</c> token of <c>GET /api/stripwolf/v1/sync</c>.
/// </summary>
public sealed record SyncPosition(long Cursor, SyncPhase Phase, string AfterId)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Cursor}.{(int)Phase}.{AfterId}");

    /// <summary>Parses a continuation token; null when it is malformed</summary>
    public static SyncPosition? Parse(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 64)
        {
            return null;
        }
        var parts = token.Split('.');
        if (parts.Length != 3
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var cursor)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var phase)
            || phase is < 0 or > (int)SyncPhase.Collections
            || parts[2].Length is 0 or > 32
            || !parts[2].All(char.IsAsciiLetterOrDigit))
        {
            return null;
        }
        return new SyncPosition(cursor, (SyncPhase)phase, parts[2]);
    }
}
