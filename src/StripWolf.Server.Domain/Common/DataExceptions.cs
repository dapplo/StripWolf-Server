namespace StripWolf.Server.Domain;

/// <summary>A write conflicts with existing data (duplicate email, collection/read list name, API key comment); the host answers 400 like Komga</summary>
public sealed class DataConflictException(string message) : Exception(message);
