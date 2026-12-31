# Data layer

`StripWolf.Server.Persistence` stores everything in one SQLite file through plain `Microsoft.Data.Sqlite`: hand-written SQL, parameters for every value, no ORM, no reflection (Native AOT). It implements the repository ports declared in `StripWolf.Server.Application/Persistence` (`ILibraryRepository`, `IBookRepository`, ...) and returns the domain's read models (`StripWolf.Server.Domain`); the API adapters map them to their DTOs (`docs/architecture.md`, "Projects"). It references only Application and Domain.

## Opening the database

```csharp
var database = await Database.OpenAsync(new DatabaseOptions
{
    DataPath = config.DataPath,        // folder of stripwolf.db, created when missing
    MaxReaders = 4,                    // pooled read-only connections
    CacheSizeKib = 4096,               // SQLite cache_size per connection
    BusyTimeout = TimeSpan.FromSeconds(10),
    Clock = TimeProvider.System,       // every timestamp the repositories write comes from here
}, ct);
services.AddSingleton(database);
services.AddSingleton<SeriesRepository>();   // every repository takes Database in its constructor and is stateless
```

`OpenAsync` sets WAL mode with `journal_size_limit` 64 MiB, `auto_vacuum=INCREMENTAL` (only a new, empty file takes it) and the pragmas (`foreign_keys=ON`, `synchronous=NORMAL`, `busy_timeout`, `cache_size`, `temp_store=MEMORY`; readers also get `query_only=ON`) and applies pending migrations. It runs `PRAGMA optimize` after opening; call `database.OptimizeAsync()` once a day or after a large scan. `CompactAsync` gives free pages back to the disk when they are at least 25 % of the file and 8 MiB: in place with `PRAGMA incremental_vacuum` in incremental mode, otherwise (a file made before that mode) with one `VACUUM` that also switches the mode, but only when the data and the temp volume have room for the copy (the live data plus 64 MiB; `temp_store=FILE` for it, so the copy is not held in RAM). It ends with `wal_checkpoint(TRUNCATE)`, also when there was too little to give back. `FileStateAsync` reports the file size, its free pages and the WAL size. The daily `MaintenanceTask` runs both, and deleting a library queues one. Dispose the `Database` on shutdown (it closes every connection).

- **One writer**: `WriteAsync(session => ...)` waits for an async lock and runs the delegate in a transaction (committed on return, rolled back on exception). Writes are therefore serialized and short. Do not do file I/O inside them.
- **Pooled readers**: `ReadAsync(session => ...)` borrows a read-only connection; WAL lets readers run while the writer writes. Each read sees committed data only.
- `DatabaseOptions.InMemoryName` opens a shared in-memory database for tests. Reads then also take the write lock, because in-memory databases have no WAL.

Repositories own all SQL. Nothing outside Persistence should need `ReadAsync`/`WriteAsync` directly, except for health checks.

## Migrations

`Migrations/MigrationRunner.cs` lists numbered migrations (`M0001Initial`, ...). Each runs in its own transaction and is recorded in `schema_version (version, name, applied_date)`. Opening twice applies nothing twice. A database whose version is newer than the code refuses to open: a downgrade would corrupt it.

Until the first release the schema is a single migration, `M0001Initial`, edited in place (the server was not deployed anywhere; a development database from before has to be deleted: an old one with version 2 or 3 refuses to open). **From the first release on, never edit an applied migration**: add `M0002...` and append it to `MigrationRunner.All`.

## Schema notes

- Ids are TSIDs: 13 Crockford base32 characters, time-ordered, made by `Tsid.New()`.
- Timestamps are stored as `yyyy-MM-ddTHH:mm:ss.fffZ` text (UTC, sortable) and dates as `yyyy-MM-dd`. DTOs expose them as UTC `DateTime` truncated to milliseconds. The JSON converters write whole seconds, as Komga does.
- Soft delete: series and books get `deleted_date` when their files disappear. Komga shows them with `deleted: true` until the trash is emptied (`ScanRepository.EmptyTrashAsync`). Hard deletes fire triggers that remove thumbnail rows and search documents and log the deletion for sync.
- Accent- and case-insensitive matching uses `*_key` columns filled with `TextKey.Fold` (lowercase plus a Latin diacritic table). The server runs with invariant globalization, where Unicode normalization does not decompose. Title sorts use the folded keys, too.
- The book metadata aggregation (Komga's `book_metadata_aggregation`) lives in `series_metadata.books_*` plus `series_books_author` / `series_books_tag`. Every scanner or patch write refreshes it.
- `read_progress_series` keeps per-user read and in-progress counts per series. Every progress change updates it, so series lists, read-status filters and on-deck never aggregate `read_progress` at query time. No row means unread.
- Notable entities are not stored. DTOs return `[]`, the `notableEntity` condition matches nothing for `is` and is neutral for `isNot`, and patch values are accepted and ignored.
- ComicInfo values beyond Komga's (`docs/comicinfo.md`): `book_comicinfo` (one row per book whose file has a ComicInfo.xml; no row means `metadata.comicInfo = null`), `book_character`, `book_team`, `book_location` (ordered, case-insensitive names; filterable), and `media_page.page_type` (canonical ComicInfo page types separated by single spaces), `double_page`, `bookmark`. They are read-only (no lock columns): `ScanRepository.SaveComicInfoAsync` replaces the whole block, `SaveAnalysisAsync` and `ApplyPageMetadataAsync` the page data.
- Folder structure (`docs/folder-structure.md`): `library.folder_rules` holds an admin's description as JSON; the scan writes `series.folder`
  (the folder around the series' own) and `series.folder_author`. Read the people of a book through `BookCreditSql`, never from
  `book_author` alone, or the writer an author folder names is missing. `library.folder_target` is the structure new series follow;
  `folder_arrangement`, `folder_arrangement_series` and `folder_arrangement_file` hold the runs that moved files into it, for the undo (10 per library).
- Panels: `page_panel` (`docs/panels.md`), one row per page with panels, normalized text (`PanelCodec`), with the page's file name,
  CRC-32 and size so a person's panels survive a new analysis; `media.panels_read` marks books whose ACBF panels were read.
- Conversion history: `conversion_history` (`ConversionHistoryRepository`), one row per converted or failed book with copies of its id,
  name, library, source format, reason, destination (and for library conversions the CBZ's path relative to the write folder; `target_library_id` and `target_book_id` stay `NULL`), pages, bytes
  and seconds; no foreign keys, the newest 2,000 rows are kept. Added to `M0001Initial` before the first release as
  `CREATE TABLE IF NOT EXISTS`, which `MigrationRunner` also runs on every start so pre-release databases get it.
- Access log: `access_attempt` (`AccessAttemptRepository`, `docs/access-log.md`), one row per client address and UTC day of the requests
  without a signed-in user, written once a minute, deleted after `AccessLog:RetentionDays`, at most 20,000 rows.
- Scan history: `scan_history` (`ScanHistoryRepository`, `docs/scan-speed.md`), one row per finished scan, analysis or scan test
  run of a library with its duration, books, bytes, processor time and the settings it ran with (`workers`, `disk_reads`,
  `read_kilobytes`); deleted with its library, the newest 100 per library are kept. Like `conversion_history` added to
  `M0001Initial` as `CREATE TABLE IF NOT EXISTS`; the library columns `scan_workers` and `scan_read_kilobytes` are added to older
  pre-release databases by `PatchPreRelease`.
- Writable libraries, write folders and uploads: `library.writable` (the root may be written), `library.write_path` (the write folder that extends a library: converted CBZs go there, and uploads and imports while the root is read-only; its series join the root's by relative path); `book.uploaded_by` / `uploaded_date` (who stored the file through the API; `NULL` for files found by the scanner, `uploaded_by` set to `NULL` when that user is deleted); `book.supersedes_book_id` (an upload that replaces a book of any library: the original is hidden, its file never touched; `UploadRepository.CarryOver` gives the replacement the original's number, edited metadata, read progress and read list memberships, and `ScanRepository.SortBooks` leaves an original out of the numbering of its replacement's series). `Sql/SupersedeSql.cs` builds the predicates: `HiddenFor(access)` hides an original from a caller who can see a live replacement (lists, search, on-deck, siblings, sync), `Counted` (global) keeps superseded and ignored books out of the series aggregates (`booksCount`, read counts). `RefreshOriginalsOf` re-aggregates the originals' series and logs them for sync whenever a replacement is added, soft-deleted, restored or deleted. The `upload` table holds resumable upload sessions (`UploadRepository`); the bytes live in `DataPath/uploads/{id}.part`.
- PDF and EPUB: `media.content_kind` (`COMIC`/`TEXT`/`UNKNOWN`, `NULL` for archives). Solid RAR/7z archives: `media.solid` (1 when
  the analysis found a solid archive; converted to CBZ like PDFs), `library.convert_solid_archives` (default 1); `library.convert_archives` (default 0): the other archives too. Library conversions (`convertToCbz`):
  `convert_text_books`; the book itself has `converted_file` (the absolute path of its CBZ in the write folder) and
  `converted_source_stamp` (its `file_size:file_last_modified` when it was converted); the CBZ counts only while the stamp
  matches the current file. `converted_smaller` is 1 when that CBZ is the smaller copy of an oversized archive
  (`docs/architecture.md`, "Smaller copies"), `converted_replaces` is 1 from just before the server deletes the original until the CBZ has
  its place ("Replacing the originals"). No second book and no supersede link. `M0001Initial.PatchPreRelease` adds `write_path` and
  `converted_file` to pre-release databases on every start and turns the CBZ books of the old conversion target libraries into
  ordinary books.
- Text books and ignored files: `library.include_text_books`, `library.last_scan_date` (end of the last completed scan, the
  "last seen" of the ignored files list), `book.ignored_reason` (`TEXT_BOOK`, `IGNORED_BY_ADMIN` or `NULL`; partial index
  `ix_book_ignored`), `series.ignored` (1 when the series has books and all of them are ignored), `file_override` (`library_id`,
  `path` relative to the library root, `action` `INCLUDE`/`IGNORE`, creator, date; `WITHOUT ROWID`, cascades with the library).
  `Sql/IgnoreSql.cs` recomputes `ignored_reason` (`Refresh(session, where, bind)`) after `SaveAnalysisAsync`, new books in
  `ScanSeriesAsync`, an override and a change of `include_text_books`, logs changed books for sync and refreshes the series
  aggregates (`RefreshSeriesAggregates` → `RefreshSeriesFlag`). Ignored books never count in aggregates (`SupersedeSql.Counted`).
- ISBNs: `book_metadata.isbn_source` (`COMICINFO` from ComicInfo or EPUB metadata, `BARCODE`, `USER` from a patch that changed the ISBN, `''` without an ISBN; a carried-over locked ISBN keeps its source), partial index `ix_book_metadata_isbn (isbn) WHERE isbn <> ''` (search and duplicates). `book_barcode` (one row per searched book, `WITHOUT ROWID`, cascades with the book): `file_size`/`file_last_modified` at the search, `reader_version`, `result` (`FOUND`/`NONE`/`FAILED`), `code` (also a non-ISBN EAN-13), `page`, `scanned_date`. `book_gtin` (`book_id`, `source` `COMICINFO`/`BARCODE`, `gtin`; `WITHOUT ROWID`, cascades with the book, index `ix_book_gtin_gtin (gtin, book_id)`): the non-ISBN barcode numbers as duplicate keys (`Gtin.DuplicateKey`), written by `Writes.SetGtin` from `SaveComicInfoAsync` and the barcode `SaveAsync`. The file hash index is `ix_book_file_hash (file_hash, deleted_date) WHERE file_hash <> ''` (upload checks and duplicates).
- `book.file_title`, `file_number`, `file_number_sort` and `series.file_title` hold what the scanner read from the file and folder
  names (`StripWolf.Formats/Naming`, `docs/file-names.md`). A scan whose names (or naming rules: `library.naming_languages`) give other values
  updates them, and the metadata title follows while it is unlocked and still the scanner's (the old name or old `file_title`).
  `SortBooks` orders by number (ComicInfo's when imported, else `file_number_sort`) when every book has one.
- `book_metadata.number_source` records whether `number`/`numberSort` came from the position in the series (renumbered on every scan, as Komga's `sortBooks`) or from ComicInfo or a manual patch (kept).

## Checksums of a book

All are XXH3-128 (lowercase hex, `FileHashes`). They recognise a comic that comes back: an upload, an import, a book on another server.

- `book.file_hash` (`fileHash` in both APIs): the book's checksum. It stays when the server itself changes the file (details, panels, a
  converted or smaller copy in the original's place), so clients see no replaced book.
- `book_file_write.written_hash`: the checksum of the file as it is now, when it is not `book.file_hash`. Whoever receives the file itself
  must compare with this one (`KnownHashSql.OfFile`).
- `book_known_hash` (many per book): the other checksums it is known by. They are the upload or import as it arrived; every
  version the server wrote (a PDF converted, replaced, made smaller and replaced again keeps all three files' checksums); every whole download that
  was not the file itself (the CBZ beside an original, a CBZ with the book's details in its ComicInfo.xml), computed while it is sent
  (`HashedDownload`); and what another server knew the book by. A CBZ nobody ever received is not in it, and neither is a download that was
  resumed in parts.

`KnownHashSql.BookIds` finds the books by any of them. The scan keeps a changed file's checksums until the file is hashed again: a known one keeps
the book as it was (a copy of the files with new times), any other means another file, and all of them go.

## Access control

Every read and every user-facing write takes a `LibraryAccess`:

```csharp
LibraryAccess access = UserRepository.ToAccess(userDto);   // shared libraries + content restrictions (admins too, as Komga)
// or: await users.GetAccessAsync(userId)                 (null when the user is gone)
// LibraryAccess.Only(libraryIds, restrictions), LibraryAccess.AllRestricted(restrictions)
// access.Narrow(requestedLibraryIds)               intersect with a ?library_id= filter; never widens
```

The access predicate (shared libraries plus Komga's content restrictions: `(ageAllowed OR labelAllowed) AND ageDenied AND labelDenied`) is part of every SQL statement, including `GetAsync(id)`. A hidden series or book behaves exactly like a missing one: `null`, `false` or `NotFound`. The host maps that to 404 and needs no separate check. Admin-only writes (libraries, users, scanner, thumbnails, collection and read list management) take no access. The host checks the role.

Ignored files (text books and files an admin ignored) are filtered by the same predicate: `AccessSql.Series` adds
`s.ignored = 0`, `AccessSql.Books` and `SupersedeSql.ListedFor` add `b.ignored_reason IS NULL`, unless the access says
`IncludeIgnored` (`access.WithIgnored()` for admins' by-id lookups, `LibraryAccess.System` for the scanner and conversions). A new
query that uses `AccessSql` gets the filter for free; one that does not must add it.

Collections and read lists list only the members the caller can see. `filtered = true` tells the client some were hidden, as in Komga. A list with no visible member is hidden entirely.

## Paging and sorting

`PageRequest.FromQuery(page, size, sortValues, unpaged)` parses Spring's query parameters. An invalid or negative page becomes 0, an invalid size or one below 1 becomes 20, and sizes above 2000 are capped. `sort=prop,desc` may repeat. Sort properties map to whitelisted SQL expressions (`Sql/SortSql.cs`). Unknown properties are ignored, and the page then reports `sort.unsorted = true`, as Komga. Results come back as `ResultPage<T>` (`Domain/Common/ResultPage.cs`) with Spring's `Page` math; the API adapters write it in Spring's `Page` JSON shape. An `unpaged=true` request returns everything in one page whose size is max(count, 20), as Komga.

Defaults the endpoints pass with `WithDefaultSort` when the client sends no sort (Komga's controllers): series by `metadata.titleSort`, books of a series and of a book search by `metadata.numberSort`, collections and read lists by `name`. The repositories add a stable tie-breaker (`id`). With a full-text query and no sort, results are ordered by relevance (bm25).

## Search

`SearchRequestParser.Parse(body, SearchTarget.Series|Book, komgaOnly)` (`StripWolf.Server.Web/Search`) turns the JSON of `POST .../series/list` and `.../books/list` into the AST (`komgaOnly` for the Komga API, which refuses the StripWolf conditions with 400). It is strict and bounded: depth 12, 1000 nodes, strings up to 1024 characters. It throws `SearchRequestException` → 400. `SeriesRepository.SearchAsync` and `BookRepository.SearchAsync` translate the AST into SQL (`Sql/ConditionSql.cs`). Only whitelisted column names are written, and every value is a parameter. A field that exists in the AST but not for that target (for example `numberSort` on series) throws `NotSupportedException` → 400. StripWolf extensions for books: `character`, `team`, `location` (memberships of `book_character`/`book_team`/`book_location`, like `tag`) and `pageType` (books with a `media_page` whose `page_type` list contains the value; `ix_media_page_typed` covers the typed pages only).

`fullTextSearch` uses FTS5. `FullText.ToMatchQuery` keeps letters and digits only, quotes each word and adds a prefix star (`"aster"* "omni"*`, at most 12 terms), so FTS syntax (`"`, `*`, `:`, `NEAR`, `AND`, `-`, parentheses) in user input is plain text. Input with nothing searchable matches nothing.

GET list endpoints with query filters (`.../series?library_id=&genre=...`) are built by the API adapters (`Web/Search/QueryConditions.cs`) as an `AllOfCondition` of the same AST and passed to `SearchAsync`. Komga does this too.

## Repositories (summary)

| Repository | Main methods |
|---|---|
| `LibraryRepository` | `ListAsync(access)`, `GetAsync`, `CreateAsync(LibraryCreation)`, `UpdateAsync(id, LibraryUpdate)`, `DeleteAsync(id)` → thumbnail files to delete, `SetUnavailableAsync` |
| `ScanRepository` | `ListSeriesFilesAsync`, `ListBookFilesAsync`, `ScanSeriesAsync(libraryId, ScannedSeries, books)` → `SeriesScanResult`, `SoftDeleteMissingSeriesAsync`, `SoftDeleteSeriesAsync`, `SoftDeleteBooksAsync`, `EmptyTrashAsync` → files, `RemoveEmptySeriesAsync` → files, `ListBooksToAnalyzeAsync`, `SaveAnalysisAsync` (pages with ComicInfo type, double page, bookmark), `ApplyFileHashAsync`, `TakeOverTrashedTwinAsync` → `HashTakeOver`, `ApplyBookMetadataAsync`, `SaveComicInfoAsync`, `ApplyPageMetadataAsync` → cover page before/after, `ApplySeriesMetadataAsync`, `SortBooksAsync`, `RefreshSeriesAggregatesAsync` |
| `SeriesRepository` | `SearchAsync`, `LatestAsync`, `NewAsync`, `UpdatedAsync`, `GetAsync`, `GetManyAsync`, `GetLibraryIdAsync`, `AlphabeticalGroupsAsync` |
| `BookRepository` | `SearchAsync`, `LatestAsync`, `InProgressAsync`, `OnDeckAsync`, `OfSeriesAsync`, `OfReadListAsync`, `GetAsync`, `GetManyAsync`, `SiblingInSeriesAsync`, `SiblingInReadListAsync`, `GetFileInfoAsync`, `GetPagesAsync`, `GetPageInfosAsync` |
| `ReadProgressRepository` | `GetAsync`, `UpdateAsync` → `ReadProgressResult(Applied/Stale/NotFound/Invalid)`, `DeleteAsync`, `MarkSeriesReadAsync`, `MarkSeriesUnreadAsync`, `ApplyBatchAsync` |
| `PageBookmarkRepository` | a user's own page bookmarks: `ListAsync`, `ListBooksAsync` (books, the one bookmarked last first), `ApplyAsync` (last writer wins per page → `Applied/Stale/NotFound/Invalid`) |
| `ReadingMarkRepository` | what a user wants to read and the series they set aside: `ListAsync`, `WantToReadAsync` (books and series, the one marked last first), `ApplyAsync` (last writer wins per mark). A mark that reading ended is not rewritten: `ReadingMarkSql` compares its `set_date` with the read dates, so an unread or new book brings it back |
| `ReadingHistoryRepository` | what a user read and when: `ListAsync`, `DeleteAsync`; `ReadProgressRepository` writes the entries with the progress (`Record`) |
| `MetadataRepository` | `PatchSeriesAsync`, `PatchBookAsync` (throw `ArgumentException` → 400 for invalid values) |
| `ReferentialRepository` | genres, tags (series/book/both), sharing labels, publishers, languages, age ratings, release years, authors (search/role/scope), author names and roles |
| `UserRepository` | `CountAsync`, `CreateAsync(dto, passwordHash)`, `GetAsync`, `GetRecordAsync`, `FindByEmailAsync`, `ListAsync`, `UpdateAsync`, `UpdatePasswordAsync`, `DeleteAsync`, `GetAccessAsync`, `ToAccess`, API keys: `CreateApiKeyAsync(userId, keyHash, comment)`, `ListApiKeysAsync`, `DeleteApiKeyAsync`, `FindByApiKeyHashAsync`, `TouchApiKeyAsync` |
| `CollectionRepository` / `ReadListRepository` | `ListAsync(access, page, search, libraryIds)`, `GetAsync`, `ListForSeriesAsync` / `ListForBookAsync`, `CreateAsync`, `UpdateAsync`, `DeleteAsync`, `AddSeriesByNameAsync` / `AddBookByNameAsync` (ComicInfo import) |
| `ShelfRepository` | shelves (`shelf`, `shelf_label` with kind ANY/NONE, `shelf_term` for genres and tags, `shelf_library`, `user_shelf`; read by `ShelvesSql`): `ListAsync`, `GetAsync`, `CreateAsync`, `UpdateAsync`, `DeleteAsync` (refused while a user has the shelf), `AddSeriesAsync` / `RemoveSeriesAsync` (add or remove the shelf's labels in `series_sharing_label`), `ListForSeriesAsync`, `ListForUserAsync`, `SetForUserAsync`; a user's shelves are loaded with the user (`User.Shelves`) and `AccessSql.ShelfPredicate` enforces each by its own rule in place of Komga's labels; their `user_sharing` rows are still derived (allowed = the shelves' labels, excluded = their left-out labels) for Komga clients to show; `ListGoneAsync` / `DismissGoneAsync` for the "gone from disk" records (`gone_series`, `gone_series_label`, `gone_series_book`, written by `GoneSeriesSql.Remember` when labelled series are deleted for good, read back by `GoneSeriesSql.Restore` when `ApplyFileHashAsync` stores a known hash) |
| `ThumbnailRepository` | `AddAsync(owner, ownerId, NewThumbnail, select, replaceSameType)` → removed files, `ListAsync`, `GetAsync`, `GetSelectedAsync`, `SelectAsync`, `DeleteAsync` → file, local artwork: `ListSidecarsAsync(libraryId)`, `PutSidecarAsync(owner, ownerId, NewThumbnail, SidecarSource, selectIfNoneOrGenerated)` → removed files, `RemoveSidecarsAsync(rows)` → files, `GetBookCoverAsync`, `GetSeriesCoverAsync`, `GetCoversAsync` (batch) |
| `UploadRepository` | sessions: `CreateAsync` (per-user and total limits checked in the same transaction), `GetAsync`, `SetReceivedAsync`, `DeleteAsync`, `DeleteExpiredAsync`, `ListIdsAsync`; `ListSeriesFoldersAsync`, `GetFileStateAsync(bookId, access)`, `FindLiveReplacementAsync`, `RecordUploadAsync` (uploader, supersede link, read progress carried over from the original), `DeleteBookAsync` → thumbnail files |
| `ConversionRepository` | `ListCandidatesAsync(libraryId, includeText)` (READY PDFs and comic EPUBs without a CBZ of their current file state and not superseded by an upload), `GetStampAsync`, `GetStoredAsync`, `RecordAsync(bookId, file, stamp)`, `ClearAsync` |
| `IgnoredFileRepository` | `ListAsync(access, page, libraryId, reason, search)`, `SummaryAsync(access)`, `SetOverrideAsync(bookId, action, userId, access)` (`INCLUDE`, `IGNORE` or `null` to undo; re-evaluates the book) |
| `PairingRepository` | `CreateAsync` (bound to the user's security stamp; replaces the oldest unused ones beyond the limit; deletes old rows), `GetAsync`, `DeleteAsync`, `RedeemAsync` (one transaction: unused, unexpired, stamp unchanged → API key with a unique "StripWolf on <device>" comment, pairing marked used), `DeletePending` (called by `UpdatePasswordAsync` and `RotateSecurityStampAsync`), `DeviceName` (sanitizer) |
| `BarcodeRepository` | `ListPendingAsync(libraryId, readerVersion)` (books that need a barcode search, see `docs/architecture.md`, "Barcodes"), `Current(version)` (SQL shared with `OcrRepository`: a stored search is as good as the current reader's, also one by version 3 for a book without a page version 4 reads larger), `CountPendingAsync(readerVersion)` per library, `SaveAsync` (stores the result only if the file still has the searched size and time; sets the ISBN only when the book still has none and it is not locked; `isbn_source` `BARCODE`) |
| `DuplicateRepository` | `ListAsync(access, userId, page, libraryId, reason, decided)` → groups of identical files (`FILE`), one ISBN (`ISBN`) or one other barcode number (`GTIN`) with the books the caller sees and the kept book, `CountByLibraryAsync(access)`, `ChooseAsync` / `ClearAsync` (the `duplicate_choice` row of a group), `CleanupAsync(access, libraryId)` → the copies that are not kept, with full paths |
| `SyncRepository` | `CurrentCursorAsync`, `MinimumCursorAsync`, `GetChangesAsync(since, userId, access, limit)`, `GetSnapshotAsync(position, userId, access, limit)`, `MarkAccessChangedAsync`, `PruneAsync(maxAge, maxRows)` |
| `AccountSetupRepository` | one-time setup links (`account_setup`); it only ever sees the HMAC of a code (`docs/api-auth.md`, "Setup links") |
| `CatalogueMatchRepository` | series matched to catalogue volumes and their books' issues (`series_catalogue_match`, `book_catalogue_match`; `docs/isbn-lookup.md`) |
| `ChangeFeedRepository` | reads the change log as a feed for the server-sent events, with a visibility check per user |
| `DamagedPageRepository` | pages whose bytes turned out to be damaged (`damaged_page`) |
| `BookHashRepository` | the other checksums a book is known by (`book_known_hash`; "Checksums of a book") |
| `FileWriteRepository` | the server's own writes into book files (`book_file_write`; `docs/comicinfo.md`) |
| `HelperRepository` | the computers that help with the barcode and text searches (`helper`; `docs/helpers.md`) |
| `ImportRepository` | import folders, their files and the journal of file operations (`import_folder`, `import_item`, `import_operation`; `docs/imports.md`) |
| `IsbnLookupRepository` | the cache of catalogue answers, which books need a lookup, and filling a book's empty fields (`docs/isbn-lookup.md`) |
| `KnownIdentificationRepository` | barcode and OCR results by file hash, for identification files (`known_identification`; `docs/identification-file.md`) |
| `LooseBookRepository` | one-shots and books put in another series (`loose_book_join`; `docs/loose-books.md`) |
| `MissingBooksRepository` | decisions about missing numbers and what remote servers have of them (`missing_choice`, `missing_remote_check`, `missing_remote_book`; `docs/missing-books.md`) |
| `PageHashRepository` | repeated pages: candidates by CRC-32, their hashes and an admin's decisions (`page_hash`) |
| `WriteFolderRepository` | the books in the write folders and the moves of their files into the root (`write_folder_move`; `docs/architecture.md`) |
| `PanelRepository` | the panels of book pages (`page_panel`; `docs/panels.md`) |
| `PendingTaskRepository` | background tasks that had not finished when the server stopped (`pending_task`) |
| `RecentSeenRepository` | up to when each user has marked the recent lists as seen (`recent_seen`) |
| `RemoteImportRepository` | books picked on remote servers to import (`remote_import`; `docs/imports.md`) |
| `RemoteSyncRepository` | remote servers, excluded series, copied books, run reports and shared libraries (`sync_*`; `docs/remote-sync.md`) |
| `ServerSettingRepository` | settings that survive a restart (rows of `meta` under `setting:`) |
| `SyncSourceRepository` | the books this server offers to other servers' syncs (`docs/remote-sync.md`) |
| `TitleMatchRepository` | the background title search: which books wait, and their results (`book_title_match`; `docs/isbn-lookup.md`) |

Secrets: `UserRepository` stores only what it is given. The use cases (`UserAdministration`, `ApiKeyService`) hash passwords and API keys before calling it. `CreateApiKeyAsync` returns the DTO with an empty `key`; the endpoint fills in the plain key once in the response. `FindByApiKeyHashAsync` expects the same hash. Use a deterministic keyed hash such as HMAC-SHA256 with a server secret, so the hash can be looked up.

Thumbnails: rows store a file name relative to `DataPath/thumbnails/`. The repository never touches files. Methods that remove thumbnails return the file names, and the caller (`ThumbnailFiles`) deletes them after the write. A thumbnail's `id` changes whenever the image changes, so it works as the ETag.

## Scanner flow

1. `ListSeriesFilesAsync` / `ListBookFilesAsync` to diff against the file system.
2. `ScanSeriesAsync` per series folder. It adopts the series of moved books for a new folder (series follow their books), upserts the series, adds/updates/restores books by path (moved books also from other libraries), passes labels on to splits and merges, soft-deletes the folder's missing books, renumbers and refreshes aggregates (skipped, together with every write, when nothing in the folder changed). Changed files get media `OUTDATED`. It returns the ids to (re)analyze.
3. `SoftDeleteMissingSeriesAsync(libraryId, presentUrls)` after the walk; then, with `importLocalArtwork`, `ListSidecarsAsync` and only for new, changed or removed artwork files `PutSidecarAsync` / `RemoveSidecarsAsync`; then `RemoveEmptySeriesAsync`, which hard-deletes soft-deleted series that hold no book row at all (every book moved to another series, such as a one-shot moved into a series folder): the trash has nothing of them to restore, so they go on every scan, with or without "Empty trash after scan", and leave no "gone from disk" record (their labels followed the books).
4. For each id from `ListBooksToAnalyzeAsync` (several books at a time; the writes are serialized by the writer lock): `ApplyFileHashAsync`, `SaveAnalysisAsync` (with ComicInfo's page data), `ApplyBookMetadataAsync(..., refreshSeries: false)` and `SaveComicInfoAsync` (ComicInfo), thumbnail `AddAsync` (cover from the first `FrontCover` page); afterwards `RefreshSeriesAggregatesAsync` once per series. A metadata refresh reads ComicInfo only and calls `ApplyBookMetadataAsync`, `SaveComicInfoAsync` and `ApplyPageMetadataAsync` (the host regenerates the cover when the `FrontCover` page changed). Then `ApplySeriesMetadataAsync` per series. Collections and read lists from ComicInfo go through `AddSeriesByNameAsync` / `AddBookByNameAsync`.
5. `EmptyTrashAsync` when the library says so, then delete the returned thumbnail files.

Locked fields (`*Lock` set by a manual patch) are never overwritten by steps 2 to 4.

## Sync and the change log

Every write that changes what a client sees appends `(seq, kind, entity_id, user_id, deleted)` to `change_log`. `user_id` is set for per-user changes: read progress, and the series counters that progress changes. `GetChangesAsync(since, ...)` returns the entities changed after `since`, each once with its current DTO, at most `limit` of them (default 500). Deletions are listed as ids.

- `cursor`: pass it back as `since`. With `hasMore = true`, call again at once.
- `resync = true` (cursor null, older than `MinimumCursorAsync()`, newer than the log, or older than the user's last access change): the client drops its state and starts a full pass.
- `GetSnapshotAsync(position, ...)` is the full pass: series, books, the user's read progress, read lists, collections, each by id, `limit` entities per page; `SyncPosition` (text form `cursor.phase.afterId`) is the continuation. The cursor is taken when the pass starts.
- `MarkAccessChangedAsync(userId)` (the host calls it when an admin changes a user's libraries or restrictions) logs an `access` row and stores its sequence in `meta` (`access_cursor:{userId}`); older cursors of that user answer `resync`.
- Hard deletions of series and books record their `library_id` in the log, so deleted ids are listed only to users who can see that library.
- Run `PruneAsync(TimeSpan.FromDays(30))` daily. It deletes old rows and raises the minimum cursor.
- Entities the user cannot see are skipped.

## Exceptions the API adapters map

| Exception | Status |
|---|---|
| `SearchRequestException` (Web) | 400 |
| `NotSupportedException` from `SearchAsync` (field not valid for that target) | 400 |
| `ArgumentException` from patches, user roles or restrictions | 400 |
| `DataConflictException` (duplicate collection, read list or user email, or duplicate API key comment) | 400, as Komga's `DuplicateNameException` |
| `JsonException` while binding bodies | 400 |

## Performance

The repositories avoid N+1 queries. Lists load their rows with one query plus one query for all child collections (genres, tags, links, authors) through `json_each`. The test `PerformanceTests.Large_library_queries_are_fast` seeds 5,000 series and 50,000 books. Typical timings on a development machine: series page about 5 ms, complex filter about 2 ms, on-deck about 15 ms, book full text about 60 ms, whole-library rows about 25 ms, sync page of 500 about 30 ms. The test fails above 2 s per query.

Backups (docs/backup.md): `DatabaseFiles` works on database files without an open `Database`: `Snapshot` (`VACUUM INTO` on a read-only
connection, then `journal_mode=DELETE` and a full check of the copy), `Inspect` (quick or integrity check, schema version, counts) and
`PrepareRestored` (inserts an `access` change log row 10⁹ past the newest and raises `change_log_min_cursor` to it, so every older
cursor resyncs; deletes `upload` rows; writes `meta` `backup:restored_from`, `backup:restored_backup_date`, `backup:restored_date`).
`Database.OpenAsync` writes `meta.server_version` after the migrations: a different value at the next start means an upgrade, and the
host backs up before it opens the file. `Database` notes SQLite's corrupt/not-a-database errors of any read or write (`Damage`).
