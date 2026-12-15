using System.Text.Json.Serialization;

namespace StripWolf.Server.Contracts.Admin;

/// <summary>Age restriction in a create/update body; restriction is ALLOW_ONLY, EXCLUDE or NONE (removes it)</summary>
public sealed record AgeRestrictionUpdateDto(int Age, string Restriction);

/// <summary>Shared libraries in a create/update body</summary>
public sealed record SharedLibrariesUpdateDto(bool All, IReadOnlyList<string> LibraryIds);

/// <summary>Body of <c>POST /api/v2/users</c></summary>
public sealed record UserCreationDto
{
    public string Email { get; init; } = "";
    public string Password { get; init; } = "";
    public IReadOnlyList<string> Roles { get; init; } = [];
    public AgeRestrictionUpdateDto? AgeRestriction { get; init; }
    public IReadOnlyList<string>? LabelsAllow { get; init; }
    public IReadOnlyList<string>? LabelsExclude { get; init; }
    public SharedLibrariesUpdateDto? SharedLibraries { get; init; }
}

/// <summary>Body of <c>PATCH /api/v2/users/{id}</c>: every field is optional, explicit null clears where it makes sense</summary>
public sealed record UserUpdateDto
{
    [JsonConverter(typeof(OptionalConverter<AgeRestrictionUpdateDto?>))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Optional<AgeRestrictionUpdateDto?> AgeRestriction { get; init; }

    [JsonConverter(typeof(OptionalConverter<IReadOnlyList<string>?>))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Optional<IReadOnlyList<string>?> LabelsAllow { get; init; }

    [JsonConverter(typeof(OptionalConverter<IReadOnlyList<string>?>))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Optional<IReadOnlyList<string>?> LabelsExclude { get; init; }

    [JsonConverter(typeof(OptionalConverter<IReadOnlyList<string>?>))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Optional<IReadOnlyList<string>?> Roles { get; init; }

    [JsonConverter(typeof(OptionalConverter<SharedLibrariesUpdateDto?>))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Optional<SharedLibrariesUpdateDto?> SharedLibraries { get; init; }
}
