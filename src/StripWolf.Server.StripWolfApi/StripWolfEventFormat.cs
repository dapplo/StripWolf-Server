using System.Text.Json;
using StripWolf.Server.Contracts.Json;

namespace StripWolf.Server.StripWolfApi;

/// <summary>The StripWolf-only server-sent events in the StripWolf API's contract</summary>
public sealed class StripWolfEventFormat : IStripWolfEventFormat
{
    public string ScanProgress(Domain.ScanProgressInfo progress) => JsonSerializer.Serialize(progress.ToDto(), StripWolfJsonContext.Default.ScanProgressDto);
}
