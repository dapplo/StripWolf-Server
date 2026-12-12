namespace StripWolf.Server.Data.Migrations;

/// <summary>
/// The copy an admin keeps of a group of duplicates (docs/stripwolf-api.md, "Duplicates"). The first schema change after release
/// v0.1.0, so a numbered migration of its own.
/// </summary>
internal static class M0002DuplicateChoices
{
    public static readonly Migration Migration = new(2, "duplicate choices", """
        -- per group of GET duplicates (reason FILE: key = file hash, ISBN: key = ISBN-13) the book an admin keeps; the other books of
        -- the group are the copies to clean up. Only a hint: nothing is hidden or deleted because of it. A choice whose book is no
        -- longer in its group (deleted, moved, hash or ISBN changed) is treated as undecided.
        CREATE TABLE duplicate_choice (
            reason TEXT NOT NULL CHECK (reason IN ('FILE', 'ISBN')),
            key TEXT NOT NULL,
            kept_book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            chosen_by TEXT NULL REFERENCES "user" (id) ON DELETE SET NULL,
            chosen_date TEXT NOT NULL,
            PRIMARY KEY (reason, key)
        ) WITHOUT ROWID;
        CREATE INDEX ix_duplicate_choice_kept ON duplicate_choice (kept_book_id);
        """);
}
