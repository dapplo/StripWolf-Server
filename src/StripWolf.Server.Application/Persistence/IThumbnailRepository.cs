namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ThumbnailRepository</c></summary>
public interface IThumbnailRepository
{
    /// <summary>
    /// Adds a thumbnail. With <paramref name="select"/> it becomes the selected one (others are unselected); with
    /// <paramref name="replaceSameType"/> the owner's other thumbnails of the same type are removed (a regenerated cover replaces the old one).
    /// The first thumbnail of an owner is always selected.
    /// </summary>
    Task<ThumbnailAdded> AddAsync(ThumbnailOwner owner, string ownerId, NewThumbnail thumbnail, bool select = true, bool replaceSameType = true, CancellationToken cancellationToken = default);

    /// <summary>The SIDECAR thumbnails of the series and books of a library (one indexed query; the scan diffs them in memory)</summary>
    Task<List<SidecarRow>> ListSidecarsAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the thumbnail made from a local artwork file, replacing the owner's SIDECAR row of the same file (Komga: "delete existing
    /// thumbnail with the same url"). It is selected when the row it replaces was, or, with <paramref name="selectIfNoneOrGenerated"/>
    /// (the owner's first artwork file), when the owner has no selected thumbnail or a generated one (Komga's
    /// <c>MarkSelectedPreference.IF_NONE_OR_GENERATED</c>): an uploaded poster the admin chose stays selected.
    /// </summary>
    Task<ThumbnailAdded> PutSidecarAsync(ThumbnailOwner owner, string ownerId, NewThumbnail thumbnail, SidecarSource source, bool selectIfNoneOrGenerated, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes SIDECAR rows whose file is gone and returns their stored files. When a removed row was selected, the owner's next
    /// thumbnail is selected: another artwork file first, then the generated cover, then the most recent upload.
    /// </summary>
    Task<List<string>> RemoveSidecarsAsync(IReadOnlyCollection<SidecarRow> rows, CancellationToken cancellationToken = default);

    /// <summary>All thumbnails of an owner, selected first</summary>
    Task<List<ThumbnailRecord>> ListAsync(ThumbnailOwner owner, string ownerId, CancellationToken cancellationToken = default);

    /// <summary>One thumbnail of an owner</summary>
    Task<ThumbnailRecord?> GetAsync(ThumbnailOwner owner, string ownerId, string thumbnailId, CancellationToken cancellationToken = default);

    /// <summary>The selected thumbnail of an owner (no fallback)</summary>
    Task<ThumbnailRecord?> GetSelectedAsync(ThumbnailOwner owner, string ownerId, CancellationToken cancellationToken = default);

    /// <summary>The cover of a book if the caller can see the book</summary>
    Task<ThumbnailRecord?> GetBookCoverAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>
    /// The cover a series shows if the caller can see it: its own selected thumbnail, otherwise the cover of the book chosen by the
    /// library's seriesCover setting (FIRST by default; the FIRST_UNREAD variants use <paramref name="userId"/>'s progress).
    /// </summary>
    Task<ThumbnailRecord?> GetSeriesCoverAsync(string seriesId, string userId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Covers of several books or series at once (for the thumbnail batch endpoint); missing or invisible ids are absent</summary>
    Task<Dictionary<string, ThumbnailRecord>> GetCoversAsync(ThumbnailOwner owner, IReadOnlyCollection<string> ids, string userId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Selects one of the owner's thumbnails; false when it does not exist</summary>
    Task<bool> SelectAsync(ThumbnailOwner owner, string ownerId, string thumbnailId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes one of the owner's thumbnails and returns its file name (null when not found). When it was selected, the most recent
    /// remaining one becomes selected.
    /// </summary>
    Task<string?> DeleteAsync(ThumbnailOwner owner, string ownerId, string thumbnailId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The cover choice of a book: the crop a person chose (<see cref="BookCoverSetting.Chosen"/>; a null crop is the whole page) and
    /// whether its series reads from right to left (for the automatic crop). Null when the book does not exist.
    /// </summary>
    Task<BookCoverSetting?> GetBookCoverSettingAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the crop a person chose for a book's cover (<paramref name="crop"/> null: the whole page), or with
    /// <paramref name="chosen"/> false goes back to the automatic choice. False when the book does not exist.
    /// </summary>
    Task<bool> SetBookCoverSettingAsync(string bookId, bool chosen, StripWolf.Formats.Images.CoverCrop? crop, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the automatic crop of a book's cover moved to the spine's fold found on cover page <paramref name="page"/>
    /// (<see cref="BookCoverSetting.Fold"/>); null forgets it
    /// </summary>
    Task SetBookCoverFoldAsync(string bookId, int page, StripWolf.Formats.Images.CoverCrop? fold, CancellationToken cancellationToken = default);

    /// <summary>
    /// Books of a library (ids after <paramref name="afterBookId"/>, in id order, at most <paramref name="limit"/>) whose cover may still
    /// show a whole wrap-around scan: no crop chosen, the cover page wide, the generated cover wider than high, and not looked at yet
    /// (<see cref="SetWideCoverCheckedAsync"/>)
    /// </summary>
    Task<List<string>> ListWideCoversAsync(string libraryId, string? afterBookId, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Remembers that the crop of wide covers looked at the generated cover a book has now, made from cover page <paramref name="page"/>:
    /// <see cref="ListWideCoversAsync"/> leaves the book out until its cover is made again or another page is its cover page
    /// </summary>
    Task SetWideCoverCheckedAsync(string bookId, int page, CancellationToken cancellationToken = default);

    /// <summary>How many books <see cref="ListWideCoversAsync"/> would list after <paramref name="afterBookId"/></summary>
    Task<int> CountWideCoversAsync(string libraryId, string? afterBookId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Books of a library (ids after <paramref name="afterBookId"/>, in id order, at most <paramref name="limit"/>) whose generated cover
    /// was made from another page than the one it is made from now (<see cref="BookPageInfo.CoverPageOf"/>): its first page became one
    /// readers skip, or is no longer. Books whose cover a person chose are left out.
    /// </summary>
    Task<List<string>> ListOutdatedCoversAsync(string libraryId, string? afterBookId, int limit, CancellationToken cancellationToken = default);

    /// <summary>How many books <see cref="ListOutdatedCoversAsync"/> would list after <paramref name="afterBookId"/></summary>
    Task<int> CountOutdatedCoversAsync(string libraryId, string? afterBookId, CancellationToken cancellationToken = default);

    /// <summary>The book a person chose for a series' cover (null: none)</summary>
    Task<string?> GetSeriesCoverBookAsync(string seriesId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes the cover of <paramref name="bookId"/> the series' cover (its own posters and artwork files are unselected, they stay
    /// offered), or with null goes back to the automatic choice (uploaded posters are unselected, the series' artwork file shows if it has
    /// one, else the book the library's rule picks). Selecting or
    /// uploading a series poster drops the chosen book. False when the series does not exist or the book is not one of its live books.
    /// </summary>
    Task<bool> SetSeriesCoverBookAsync(string seriesId, string? bookId, CancellationToken cancellationToken = default);
}
