namespace StripWolf.Server.Data.Migrations;

/// <summary>
/// Sync scoping: hard deletions of series and books record their library, so <c>/sync</c> lists a deleted id only to users who could
/// see that library; an index on <c>entity_id</c> lets a library's own change cursor be computed quickly (strong ETag of
/// <c>GET /api/stripwolf/v1/libraries/{id}/series</c>).
/// </summary>
internal static class M0003SyncScope
{
    public static readonly Migration Migration = new(3, "sync_scope", """
        ALTER TABLE change_log ADD COLUMN library_id TEXT NULL;
        CREATE INDEX ix_change_log_entity ON change_log (entity_id, seq);

        DROP TRIGGER tr_book_deleted;
        CREATE TRIGGER tr_book_deleted AFTER DELETE ON book BEGIN
            DELETE FROM thumbnail WHERE owner_kind = 'book' AND owner_id = OLD.id;
            DELETE FROM search_fts WHERE rowid = (SELECT rowid FROM search_doc WHERE kind = 'book' AND entity_id = OLD.id);
            DELETE FROM search_doc WHERE kind = 'book' AND entity_id = OLD.id;
            INSERT INTO change_log (kind, entity_id, user_id, deleted, created_date, library_id) VALUES ('book', OLD.id, NULL, 1, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), OLD.library_id);
        END;

        DROP TRIGGER tr_series_deleted;
        CREATE TRIGGER tr_series_deleted AFTER DELETE ON series BEGIN
            DELETE FROM thumbnail WHERE owner_kind = 'series' AND owner_id = OLD.id;
            DELETE FROM search_fts WHERE rowid = (SELECT rowid FROM search_doc WHERE kind = 'series' AND entity_id = OLD.id);
            DELETE FROM search_doc WHERE kind = 'series' AND entity_id = OLD.id;
            INSERT INTO change_log (kind, entity_id, user_id, deleted, created_date, library_id) VALUES ('series', OLD.id, NULL, 1, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), OLD.library_id);
        END;
        """);
}
