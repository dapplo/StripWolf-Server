namespace StripWolf.Server.Domain;

/// <summary>A user's own bookmark on a page (the bookmarks inside the file are <see cref="PageDetails.Bookmark"/>)</summary>
/// <param name="Page">1-based page number</param>
/// <param name="Note">The reader's words, empty without</param>
/// <param name="Created">When it was set</param>
/// <param name="LastModified">When it was set or its note changed last</param>
public sealed record PageBookmark(int Page, string Note, DateTime Created, DateTime LastModified);

/// <summary>A book with the user's bookmarks in it, in page order</summary>
public sealed record BookmarkedBook(Book Book, IReadOnlyList<PageBookmark> Bookmarks);

/// <summary>All bookmarks the user has in a book now; empty when the last one was removed</summary>
public sealed record SyncBookmarks(string BookId, IReadOnlyList<PageBookmark> Bookmarks);
