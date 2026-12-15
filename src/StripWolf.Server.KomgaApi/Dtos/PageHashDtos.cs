namespace StripWolf.Server.KomgaApi.Dtos;

/// <summary>Komga's <c>PageHashKnownDto</c> (<c>GET /api/v1/page-hashes</c>)</summary>
public sealed record PageHashKnownDto(string Hash, long? Size, string Action, int DeleteCount, int MatchCount, DateTime Created, DateTime LastModified);

/// <summary>Komga's <c>PageHashUnknownDto</c> (<c>GET /api/v1/page-hashes/unknown</c>)</summary>
public sealed record PageHashUnknownDto(string Hash, long? Size, int MatchCount);

/// <summary>Komga's <c>PageHashMatchDto</c> (<c>GET /api/v1/page-hashes/{hash}</c>; also the body of <c>delete-match</c>)</summary>
public sealed record PageHashMatchDto(string BookId, string Url, int PageNumber, string FileName, long FileSize, string MediaType);

/// <summary>Komga's <c>PageHashCreationDto</c> (body of <c>PUT /api/v1/page-hashes</c>)</summary>
public sealed record PageHashCreationDto(string? Hash, long? Size, string? Action);
