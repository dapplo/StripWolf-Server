using StripWolf.Server.Domain.Formats;
using System.Buffers.Binary;

namespace StripWolf.Server.Application.ComicFiles;

/// <summary>A detected book format with its Komga media type.</summary>
/// <param name="Format">The container format.</param>
/// <param name="MediaType">Komga's media type string (for RAR with <c>; version=4</c> or <c>; version=5</c>).</param>
public readonly record struct DetectedBookFormat(BookFormat Format, string MediaType);
