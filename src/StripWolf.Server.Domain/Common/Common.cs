namespace StripWolf.Server.Domain;

/// <summary>An author of a book (or aggregated over a series' books)</summary>
public sealed record Author(string Name, string Role);

/// <summary>A notable entity (character, team, location...). StripWolf does not store them yet: always empty lists.</summary>
public sealed record NotableEntity(string Kind, string Name);

/// <summary>A web link of a series or book</summary>
public sealed record WebLink(string Label, string Url);

/// <summary>An alternate title of a series</summary>
public sealed record AlternateTitle(string Label, string Title);




/// <summary>Count of series per first character (<c>POST /api/v1/series/list/alphabetical-groups</c>)</summary>
public sealed record GroupCount(string Group, int Count);

