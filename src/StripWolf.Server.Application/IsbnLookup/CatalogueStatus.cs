namespace StripWolf.Server.Application.IsbnLookup;

/// <summary>The health of a catalogue in one word</summary>
public static class CatalogueStatus
{
    /// <summary>A catalogue that was asked this often since the start without finding anything is reported (<c>NOTHING_FOUND</c>)</summary>
    public const int NothingFoundThreshold = 20;

    /// <summary>The health in one word (<c>IsbnCatalogueDto.Status</c>)</summary>
    public static string Status(CatalogueHealth health) => health switch
    {
        { BlockedUntil: not null } => "RATE_LIMITED",
        { Asked: 0 } => "NOT_ASKED",
        { ProblemsInARow: > 0, LastProblemReason: { } reason } when reason.StartsWith("unreadable", StringComparison.Ordinal) || reason == "answer too large" => "UNREADABLE",
        { ProblemsInARow: >= 3 } => "FAILING",
        { Found: 0 } when health.Asked >= NothingFoundThreshold => "NOTHING_FOUND",
        _ => "OK",
    };

}
