namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>HelperRepository</c> (computers that help with the searches, docs/helpers.md)</summary>
public interface IHelperRepository
{
    /// <summary>Stores a new helper (only the HMAC of its key); its id</summary>
    Task<string> CreateAsync(string name, string keyHash, CancellationToken cancellationToken = default);

    /// <summary>The helper with this key, null when there is none (or it was removed)</summary>
    Task<Helper?> FindByKeyHashAsync(string keyHash, CancellationToken cancellationToken = default);

    /// <summary>Every helper, by name</summary>
    Task<List<Helper>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Notes that a helper reported and adds the books it searched and the codes it found since the last time</summary>
    Task NoteAsync(string id, DateTime seen, int books, int codes, CancellationToken cancellationToken = default);

    /// <summary>Removes a helper: its key stops working at once. False when there is none with this id.</summary>
    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>A few book files of a library in one of its folders, from both ends of the folder; their path as the scanner found it</summary>
    Task<List<HelperFile>> SampleFilesAsync(string libraryId, string folder, CancellationToken cancellationToken = default);
}

/// <summary>A computer that helps with the searches</summary>
/// <param name="Id">Its id</param>
/// <param name="Name">The name it was paired with</param>
/// <param name="Created">When it was paired (UTC)</param>
/// <param name="LastSeen">When it last reported (UTC, to a few minutes), null when it never did</param>
/// <param name="Books">Books it searched in all</param>
/// <param name="Codes">Of those, books it found an ISBN or an issue UPC in</param>
public sealed record Helper(string Id, string Name, DateTime Created, DateTime? LastSeen, long Books, long Codes);
