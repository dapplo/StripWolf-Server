namespace StripWolf.Server.Application.Libraries;

/// <summary>Tells everyone who can see a library that it was added, changed or deleted (the server-sent events of both APIs)</summary>
public interface ILibraryEvents
{
    void LibraryAdded(string libraryId);

    void LibraryChanged(string libraryId);

    void LibraryDeleted(string libraryId);
}
