using System.Text.Json.Serialization;

namespace StripWolf.Server.Contracts.Komga;

/// <summary>An author of a book (or aggregated over a series' books)</summary>
public sealed record AuthorDto(string Name, string Role);

/// <summary>A notable entity (character, team, location...). StripWolf does not store them yet: always empty lists.</summary>
public sealed record NotableEntityDto(string Kind, string Name);

/// <summary>A web link of a series or book</summary>
public sealed record WebLinkDto(string Label, string Url);

/// <summary>An alternate title of a series</summary>
public sealed record AlternateTitleDto(string Label, string Title);

/// <summary>Body of <c>GET /api/v1/claim</c></summary>
public sealed record ClaimStatusDto(bool IsClaimed);

/// <summary>Body of <c>GET /api/v1/actuator/info</c>: <c>{"build":{"version":"..."}}</c></summary>
public sealed record ActuatorInfoDto(BuildInfoDto Build);

/// <summary>The <c>build</c> part of <see cref="ActuatorInfoDto"/></summary>
public sealed record BuildInfoDto(string Version);

/// <summary>Count of series per first character (<c>POST /api/v1/series/list/alphabetical-groups</c>)</summary>
public sealed record GroupCountDto(string Group, int Count);

/// <summary>
/// Spring Boot's error body, which Komga returns for 4xx/5xx: <c>timestamp, status, error, message, path</c>
/// </summary>
public sealed record KomgaErrorDto(
    [property: JsonConverter(typeof(Json.SpringErrorTimestampConverter))] DateTimeOffset Timestamp,
    int Status,
    string Error,
    string Message,
    string Path);
