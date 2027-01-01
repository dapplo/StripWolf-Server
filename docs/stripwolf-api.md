# StripWolf API

Every endpoint under `/api/stripwolf/v1/` (project `StripWolf.Server.StripWolfApi`). The StripWolf API is **complete on its own**:
the StripWolf app and the browser client need nothing else. It mirrors every endpoint of the Komga API (see "Komga endpoints
under /api/stripwolf/v1" below) with the StripWolf fields, roles and search conditions, and adds the endpoints that exist only on
StripWolf Server: sync, compact rows, batches, uploads, conversions, pairing and administration. The Komga API (`/api/v1`,
`/api/v2`, `/sse/v1/events`) stays for Komga clients and is strictly Komga (`docs/komga-compatibility.md`).

It has two parts:

- **The client API**, everything outside `admin/`: what a reader needs (libraries, series, books, pages, read progress, read
  lists, collections, shelves, sync, uploads, pairing, the account) and editing what is in the catalogue (metadata, posters,
  collections, read lists). The StripWolf app and the browser share it; its JSON contracts are the NuGet package
  `Dapplo.StripWolf.Server.Contracts` (`docs/packages.md`).
- **The admin API**, everything under `/api/stripwolf/v1/admin/`: server administration (libraries and their settings, users,
  scans and other tasks, conversions, ignored files, duplicates, repeated pages, imports, syncs from other servers, server status
  and settings, the folder picker). Only the browser's admin pages use it, never an app. Every endpoint needs the `ADMIN` role
  (403 otherwise); its JSON contracts are in the project `StripWolf.Server.Contracts.Admin`, which is not published, so they can
  change with any server version. Its reads never slow a scan down (`docs/architecture.md`, "Readers before background work").

**The StripWolf app** ([dapplo/StripWolf](https://github.com/dapplo/StripWolf)) asks `GET /api/stripwolf/v1/capabilities` first: a
server that answers 200 is a StripWolf Server, and the app then calls only `/api/stripwolf/v1`. The Komga API is for Komga clients.

Common rules:

- **Authentication** as for every API call (`docs/api-auth.md`): `X-API-Key`, Basic, or the browser cookie. Anonymous requests get
  401, except `claim`, `pairing/redeem`, `helper/pair`, `helper-mode`, `pairing/sign-in`, `account-setup/check` and `account-setup` (setup links, `docs/api-auth.md`) and `password-reset` (a lost admin password, `docs/api-auth.md`).
- **Access**: a user restricted to some libraries (or by age rating / sharing labels) never receives anything outside their access
  from these endpoints, not even ids. An item they cannot see behaves exactly like an item that does not exist.
- **JSON** uses the Komga conventions: camelCase, nulls written, timestamps `yyyy-MM-ddTHH:mm:ssZ` (UTC), Spring's `Page` shape,
  sort syntax and status codes. Requests may send timestamps with a fraction or an offset (`2026-12-10T08:15:30.250+01:00`);
  they are converted to UTC.
- **Errors** are Komga/Spring error bodies: `{"timestamp":"...","status":400,"error":"Bad Request","message":"...","path":"..."}`.
- **DTOs** (`StripWolf.Server.Contracts`, shared by the app and the browser client; the admin API's in
  `StripWolf.Server.Contracts.Admin`): `SeriesDto`, `BookDto`, `LibraryDto`, `UserDto`,
  `ReadProgressDto`, `ReadListDto`, `CollectionDto` and the rest are Komga's DTOs with the StripWolf fields added after Komga's
  (listed below); for non-admins `series.url` is `""` and `book.url` is the file name only, as in Komga.

Detect the server first: `GET /api/stripwolf/v1/capabilities` answers 200 here and 404 on Komga.

## Komga endpoints under /api/stripwolf/v1

Each Komga endpoint `/api/v1/X` or `/api/v2/X` is `/api/stripwolf/v1/X` here, with the same behaviour, query parameters and status
codes (`docs/komga-compatibility.md`, "Endpoints"). Renamed: `POST /api/logout` is `POST logout`, `GET /sse/v1/events` is
`GET events`. Komga's endpoints for administrators are only here, not in the Komga API: server administration (creating and changing
libraries and users, the library, series and book tasks, the folder picker) is in the admin API, where Komga's `/api/v1/X` is
`/api/stripwolf/v1/admin/X`, and editing (metadata, posters, collections, read lists) has Komga's paths. The deprecated v1 author lists exist only
in the Komga API; `authors` here is Komga's v2 list. All paths below are relative to `/api/stripwolf/v1/`.

| Group | Endpoints |
|---|---|
| Server and users | `GET`/`POST claim` (anonymous), `GET actuator/info` (admins), `GET users/me` (signs the browser in, `docs/api-auth.md`), `POST logout`, `POST users/logout`, `POST users/me/logout-everywhere`, `PATCH users/me/password`, `GET`/`POST users/me/api-keys`, `DELETE users/me/api-keys/{keyId}`, `GET`/`POST admin/users`, `PATCH`/`DELETE admin/users/{id}`, `PATCH admin/users/{id}/password` (admins: any user's; a user changes their own with `users/me/password`); StripWolf: `POST admin/users` without a password, `GET admin/users/setup-links`, `POST`/`DELETE admin/users/{id}/setup-link`, `POST account-setup/check` and `POST account-setup` (anonymous): setup links, with which a user chooses their own password (`docs/api-auth.md`, "Setup links") |
| Libraries | `GET libraries` (for a user with content restrictions, only the libraries holding a series they see; Komga lists all), `GET libraries/{id}`: Komga's fields plus `writable` and `acceptsUploads`. Admin API: `GET`/`POST admin/libraries`, `GET`/`PATCH`/`DELETE admin/libraries/{id}` (every library with all its settings, `AdminLibraryDto`), `POST admin/libraries/{id}/scan`, `POST admin/libraries/{id}/analyze`, `POST admin/libraries/{id}/metadata/refresh`, `POST admin/libraries/{id}/empty-trash`, `POST admin/filesystem` (the folder picker) |
| Series | `GET series`, `POST series/list` (and, as the other lists of series and books, its `/rows`: "List rows" below), `POST series/list/alphabetical-groups`, `GET series/latest`, `/new`, `/updated`, `GET series/{id}`, `GET series/{id}/books`, `GET series/{id}/collections`, `PATCH series/{id}/metadata`, `POST`/`DELETE series/{id}/read-progress`, `POST admin/series/{id}/analyze`, `POST admin/series/{id}/metadata/refresh`, `POST admin/series/{id}/file-details` |
| Books | `GET books`, `POST books/list`, `GET books/latest`, `/ondeck` (without the series set aside), StripWolf's `GET books/new` ("Recent lists" below) and `GET books/keep-reading` ("Want to read and set aside"), `GET books/{id}`, `/previous`, `/next`, `/readlists`, StripWolf's `GET books/{id}/overview` and `GET admin/books/{id}/overview`, `GET books/{id}/pages`, `/pages/{n}`, `/pages/{n}/thumbnail`, `GET books/{id}/file` (and `/file/{name}`), `PATCH`/`DELETE books/{id}/read-progress`, `PATCH books/{id}/metadata`, `POST admin/books/{id}/analyze`, `POST admin/books/{id}/metadata/refresh`, `GET`/`POST admin/books/{id}/file-details`, `GET`/`POST`/`DELETE admin/books/{id}/smaller`, `POST admin/books/{id}/smaller/keep` |
| Read lists | `GET`/`POST readlists`, `GET`/`PATCH`/`DELETE readlists/{id}`, `GET readlists/{id}/books`, `GET readlists/{id}/books/{bookId}/previous`, `/next` |
| Collections | `GET`/`POST collections`, `GET`/`PATCH`/`DELETE collections/{id}`, `GET collections/{id}/series` |
| Thumbnails | `GET .../thumbnail` of `books/{id}`, `series/{id}`, `readlists/{id}` and `collections/{id}`; their posters: `GET`/`POST books/{id}/thumbnails`, `GET`/`DELETE books/{id}/thumbnails/{thumbnailId}`, `PUT books/{id}/thumbnails/{thumbnailId}/selected`, `GET`/`POST series/{id}/thumbnails`, `GET`/`DELETE series/{id}/thumbnails/{thumbnailId}`, `PUT series/{id}/thumbnails/{thumbnailId}/selected`, `GET`/`POST readlists/{id}/thumbnails`, `GET`/`DELETE readlists/{id}/thumbnails/{thumbnailId}`, `PUT readlists/{id}/thumbnails/{thumbnailId}/selected`, `GET`/`POST collections/{id}/thumbnails`, `GET`/`DELETE collections/{id}/thumbnails/{thumbnailId}`, `PUT collections/{id}/thumbnails/{thumbnailId}/selected`. Changes are for admins: an upload is multipart (`file`, optional `selected`, default true), at most `ThumbnailUploadMaxBytes` (5 MB), decoded to verify, JPEG/PNG/WebP/GIF only (else 415) and stored unchanged; select and delete answer 202; generated covers and local artwork cannot be deleted (400, as Komga). `GET readlists/{id}/thumbnail` and `collections/{id}/thumbnail` answer 404 when no poster is selected and no member has a cover (Komga sends an all-black mosaic) |
| Referential values | `GET genres`, `tags`, `tags/series`, `tags/book`, `sharing-labels`, `publishers` (of the series), `publishers/book` (of the books, spellings that differ only in case or accents once), `languages`, `age-ratings`, `series/release-dates`, `authors`, `authors/names`, `authors/roles` |
| Events | `GET events`: Komga's server-sent events plus `StripWolfScanProgress` (`docs/komga-compatibility.md`, "Server-sent events") |

What these endpoints add to Komga's:

- **Fields** (after Komga's): `thumbnailId` of `BookDto` and `SeriesDto`; `media.contentKind` and `media.solid`;
  `metadata.comicInfo`, `metadata.isbnSource` and `metadata.otherIsbns` (the book's ISBNs beside `isbn`, read-only;
  `docs/isbn-lookup.md`, "Several ISBNs"; see "ISBN lookup" and "Uploads" below), `metadata.readingDirection` and
  `metadata.readingDirectionLock` (the book's own reading direction in Komga's names, from its file's ComicInfo `Manga` or an EPUB's
  `page-progression-direction`, or edited; "" when the series' `readingDirection` applies; `PATCH books/{id}/metadata` takes both,
  `"readingDirection": null` clears it), `metadata.publisher` and `metadata.publisherLock` (the book's own publisher; "" when the
  series' `publisher` applies; `docs/comicinfo.md`, "Publisher"; `PATCH books/{id}/metadata` takes both); the page fields
  `type`, `doublePage`, `bookmark`, `skip` (see "Repeated pages"); the library fields `writable` and `acceptsUploads` (new books
  can be stored in it: it is writable or has a write folder, so it is a choice for uploads); in the admin API's `AdminLibraryDto`,
  after `writable`, the library settings `writePath`, `convertTextBooks`, `includeTextBooks`,
  `convertSolidArchives`, `watchForChanges`, `watchSettleSeconds`, `namingLanguages`, `lookupIsbnMetadata`, `importOcrIsbn`,
  `scanDiskReads` (books a scan reads from disk at the same time, 0 to 16; 0: the server setting `ScanDiskReads`), `scanWorkers`
  (books a scan analyzes at the same time, 0 to 16; 0: the server setting `ScanWorkers`), `scanReadKilobytes` (size of each read
  of a scan's whole-file read, 0 or 64 to 16384 KiB; 0: the server setting `ScanReadKilobytes`; see "Scan speed"), `backgroundPriority` (1 high, 0 normal, -1 low: the order of
  the library's background work against other libraries, docs/architecture.md "Background priority of a library"; other values
  400), `writeDetailsToFiles` (default false: the server writes the details of the library's books into their files by itself,
  docs/comicinfo.md "Writing details into the files"), `matchIsbnByTitle` (default false: books without an ISBN or UPC after the
  barcode and OCR searches get the ISBN of a sure match of a title search in the background, docs/isbn-lookup.md "Matching by
  title"), `convertArchives` (default false: with `convertToCbz`, RAR, 7z and TAR archives that are not solid get a stored CBZ too, see
  "Library conversions"); the API key's `lastUsedDate` (recorded at most hourly, `null` when never used); `readable` of each `POST admin/filesystem` entry (`false`:
  the server is not allowed to list that folder or open that file, a permission problem such as a Synology shared folder the
  server's user may not read; such a folder cannot be opened) and `truncated` of the listing (more than 2,000 entries, the rest
  left out). Their meaning: `docs/architecture.md` and the
  sections below.
- **Roles** `UPLOAD` and `BOOK_REPLACE` in `UserDto.roles` (see "Uploads").
- **Search conditions** of `POST books/list`: `character`, `team`, `location`, `pageType` and the advanced book search
  (`docs/book-search.md`); of `POST series/list` and `POST books/list`: `shelfId` (see "Searching on a shelf");
  of `POST series/list`: `folder` (see "Folder structure").
- `shelf_id` on `GET collections` and `GET readlists` (see "Searching on a shelf").
- `GET books?superseded=true` (admins): the books hidden by a replacement (see "Replacing a file").
- `GET books/{id}/file`: the CBZ the server stored for the book when there is one, else its own file; `?rendition=original` its own
  file, `?rendition=cbz` (or `?format=cbz`) the book as CBZ; `GET books/{id}/renditions` lists them, and `BookDto.original` describes
  the own file of a book that is presented as its stored CBZ (see "Downloads and renditions").
- A library created here without `convertToCbz` gets `true` when the server option `StripWolf:ConvertOnScan` is on (default) and
  the CBZs have a place (`writePath` or `writable: true`), else `false`.

Covers and pages can be cached for good: every `SeriesDto` and `BookDto` (also in `sync`) carries `thumbnailId`, the id of the cover
`GET .../thumbnail` serves now (`null` without a cover; the `coverETag` of the compact rows below). Request the cover as
`GET /api/stripwolf/v1/books/{id}/thumbnail?v={thumbnailId}` (or `series`) and the answer is `Cache-Control: private, max-age=31536000,
immutable`; a new cover has a new id. Pages and page thumbnails work the same with `?v={lastModified}-{sizeBytes}` of the `BookDto`
(`lastModified` in Unix seconds, both in lower-case hex, e.g. `?v=6939a6c3-1f400`). A `v` that is not current is answered like no
`v`: revalidated with the strong ETag (304), as Komga. Details: `docs/architecture.md`, "Caching of covers and pages".

ComicInfo data (`docs/comicinfo.md`) needs no extra endpoint: every `BookDto` (also in `sync`) carries `metadata.comicInfo`
(`null` without ComicInfo.xml), and `GET /api/stripwolf/v1/books/{id}/pages` carries each page's `type`, `doublePage` and `bookmark`. Its `fileName` is `""`
unless the request has `?fileNames=true`: the server then reads the names from the book's file, which takes longer. The list describes the pages of the book's own file; `?rendition=cbz` describes them as
they are in the CBZ the server stored for it (a smaller copy, a converted PDF): `width`, `height`, `sizeBytes` and `mediaType` are read from
that CBZ. Without one it is the list as always; any other `rendition` is a **400**, a CBZ that cannot be read a **404**.
Pages are deliberately not part of `sync` (too large); fetch them per book when a book is opened. Books can be searched by
`character`, `team`, `location` and `pageType` with `POST /api/stripwolf/v1/books/list`, and by file name, path, author, ISBN and
its source, the barcode search, ComicInfo presence, manga, page count, page size, file size, format and flags
(`docs/book-search.md`). The Komga API refuses these conditions (400).

## GET capabilities

```http
GET /api/stripwolf/v1/capabilities
X-API-Key: 4f0c...
```
```json
{
  "server": "StripWolf",
  "version": "0.1.0",
  "api": 1,
  "features": ["sync", "seriesBooks", "thumbnailBatch", "readProgressBatch", "uploads", "pdfPages", "cbzConversion", "pairing", "libraryStats", "duplicates", "barcodeIsbn", "isbnLookup", "repeatedPages", "uploadCheck", "covers", "recentLists", "pageBookmarks", "readingMarks", "readingHistory", "listRows"],
  "limits": {
    "syncDefaultLimit": 500,
    "syncMaxLimit": 5000,
    "thumbnailBatchMaxItems": 100,
    "readProgressBatchMaxItems": 1000,
    "thumbnailUploadMaxBytes": 5242880
  },
  "uploads": {
    "libraryIds": ["0SG4XH6QNT3RJ"],
    "maxFileBytes": 2147483648,
    "chunkBytes": 8388608,
    "maxSessionsPerUser": 3
  },
  "publicUrl": "https://comics.example.org",
  "homeKeyHash": "9f2b6c1d9f2b6c1d9f2b6c1d9f2b6c1d9f2b6c1d9f2b6c1d9f2b6c1d9f2b6c1d"
}
```

`homeKeyHash` is the SHA-256 of the public key with which the server answers TLS on its plain HTTP addresses (`docs/api-auth.md`,
"Home address"); `null` when it does not, missing on older servers.

`publicUrl` is the server option `StripWolf:PublicUrl` (normalized, `null` when unset): the address the server wants apps to use.
`uploads.libraryIds` are the libraries the caller may upload to: those with a write folder or a writable root (empty without
the `UPLOAD` role or without such a library). The response is not cached (`Cache-Control: no-store`): it depends on the caller's roles.

`api` changes only with incompatible changes. A client should check `features` before using an endpoint and stay within `limits`.

`pdfPages`: PDFs (and comic EPUBs) are READY books whose pages `GET /api/stripwolf/v1/books/{id}/pages/{n}` serves as JPEG images; it is
missing when the server's PDF library could not be loaded (then PDFs stay download-only). `cbzConversion`: the endpoints of
"CBZ from PDF and EPUB" below. `libraryStats`: `GET admin/libraries/stats`. `duplicates`: `GET admin/duplicates`. `barcodeIsbn`: the library
option `importBarcodeIsbn` has an effect (ISBNs read from back-cover barcodes, `metadata.isbnSource` `BARCODE`, the barcode
fields of `GET admin/libraries/stats` and `GET admin/tasks/progress`). `isbnLookup`: the library option `lookupIsbnMetadata` has an effect
(empty book details filled from online catalogues by ISBN, `booksIsbnLookupPendingCount` in `GET admin/libraries/stats`) and
`POST books/{id}/isbn-lookup` exists (see "ISBN lookup"). `ocrIsbn`: the library option `importOcrIsbn` has an effect (ISBNs read
from imprint pages by text recognition, `metadata.isbnSource` `OCR`, the OCR fields of `GET admin/libraries/stats` and `GET admin/tasks/progress`);
only listed when this server can run OCR (`docs/ocr.md`, "Models and platforms"). `shelves`: the endpoints of "Shelves" below. `serverSync`: "Sync source" below. `imports`: "Import folders" below.
`repeatedPages`: pages carry `skip` and `page-hashes` exists (see "Repeated pages"). `uploadCheck`: `POST uploads/check` exists (see
"Checking for duplicates before an upload"). `covers`: `books/{id}/cover` and `series/{id}/cover` (see "Covers"). `pageBookmarks`: the endpoints
of "Page bookmarks" below, and `bookmarks` in `sync`. `readingMarks`: "Want to read and set aside". `readingHistory`: "Reading history".
`listRows`: "List rows".

## GET sync

Everything the user can see, then only what changed. A **cursor** is a number (a position in the server's change log).

### First run: a full pass

```http
GET /api/stripwolf/v1/sync?limit=500
```
```json
{
  "cursor": 18342,
  "hasMore": true,
  "resync": false,
  "full": true,
  "continuation": "18342.1.0SFXZ4M8W2K7T",
  "series": [ { "id": "0SFXV9...", "libraryId": "...", "name": "...", "metadata": { ... }, ... } ],
  "books": [ { "id": "0SFXZ4M8W2K7T", "seriesId": "...", "media": { ... }, "metadata": { ... }, "readProgress": null, ... } ],
  "readProgress": [],
  "readLists": [],
  "collections": [],
  "deleted": { "series": [], "books": [], "readProgress": [], "readLists": [], "collections": [] },
  "bookmarks": []
}
```

- Without `since`, the server starts a **full pass**: every series, then every book, then the user's read progress, then read
  lists, then collections, then the user's page bookmarks (each ordered by id), at most `limit` entities per page (default 500, larger values are capped at 5000,
  `limit=0` or garbage is 400).
- While `hasMore` is true, ask for the next page **at once** with the opaque `continuation` token:
  `GET /api/stripwolf/v1/sync?continuation=18342.1.0SFXZ4M8W2K7T&limit=500`. Do not parse or build the token.
- A page may hold fewer than `limit` entities (read lists and collections the user cannot see are skipped) or even none; only
  `hasMore` says whether the pass is complete.
- `cursor` is the same on every page of a pass: the change-log position when the pass started. After the last page
  (`hasMore: false`, `continuation: null`) store it and continue with `since`. Changes made while the pass ran are delivered again
  by the next `since` call, which is harmless because every entity carries its full current state.
- Series and books include soft-deleted ones (`"deleted": true`), as Komga's lists do with `deleted=true`.

### Afterwards: changes since a cursor

```http
GET /api/stripwolf/v1/sync?since=18342&limit=500
```
```json
{
  "cursor": 18398,
  "hasMore": false,
  "resync": false,
  "full": false,
  "continuation": null,
  "series": [ { "id": "0SFXV9...", ... } ],
  "books": [ { "id": "0SFXZ4M8W2K7T", ... } ],
  "readProgress": [
    { "bookId": "0SFXZ4M8W2K7T", "progress": { "page": 12, "completed": false, "readDate": "2026-12-10T08:15:30Z", "created": "2026-12-09T19:02:11Z", "lastModified": "2026-12-10T08:15:30Z", "deviceId": "tablet-1", "deviceName": "Tablet" } }
  ],
  "readLists": [],
  "collections": [],
  "deleted": { "series": [], "books": ["0SFY0A1B2C3D4"], "readProgress": ["0SFXZ9Q8R7S6T"], "readLists": [], "collections": [] },
  "bookmarks": [
    { "bookId": "0SFXZ4M8W2K7T", "bookmarks": [ { "page": 7, "note": "the storm", "created": "2026-12-10T08:12:00.25+00:00", "lastModified": "2026-12-10T08:12:00.25+00:00" } ] }
  ]
}
```

- Each changed entity appears **once** with its **current** state (several changes are merged). Apply them as upserts.
- `deleted.*` are ids to remove locally: hard-deleted series and books (after "empty trash"; soft deletions arrive as updates with
  `deleted: true`), deleted read lists and collections, and `deleted.readProgress` holds **book ids** whose progress was removed
  (marked unread). Deletions in libraries the user cannot see are never listed. For a user with content restrictions (shelves,
  labels, age), a series or book of a library they see that changed and is now hidden (taken off a shelf, a label or age rating
  changed) is listed here too.
- `readProgress` contains only the caller's own progress; another user's reading never appears.
- `bookmarks` holds the caller's own page bookmarks of each book where they changed, always the book's **whole list**: it replaces the
  one the client has, and an empty list means the last bookmark was removed (see "Page bookmarks").
- `series` changes also carry the caller's read counters (`booksReadCount`, ...), so progress changes update them.
- With `hasMore: true` call again immediately with `since` = the returned `cursor`. With `hasMore: false` store `cursor` and poll
  later (on app start, pull to refresh, or every few minutes).
- `since` must be a number this server returned; anything else is 400. `since` and `continuation` together are 400.

### Resync

```json
{ "cursor": 20511, "hasMore": false, "resync": true, "full": false, "continuation": null, "series": [], "books": [], "readProgress": [], "readLists": [], "collections": [], "deleted": { ... } }
```

`resync: true` means the server cannot tell what changed since your cursor: the cursor is older than the retained change log (the
log keeps 30 days; the daily maintenance also drops rows older than a day that a later row of the same entity supersedes, which
changes no answer), it comes from another server or a restored database, or the user's access (shared libraries, restrictions)
changed. **Drop the local state** for this server and start a full pass with `GET sync` (no `since`). A `continuation` can also
answer `resync: true` (when the log was pruned during a very long pass); start over in the same way.

### Client loop

```text
cursor = load()
if cursor is null: full pass (continuation loop), cursor = last page's cursor
loop:
    r = GET sync?since=cursor
    if r.resync: clear local data; full pass; continue
    apply r (upserts, then deletions); cursor = r.cursor; save(cursor)
    if not r.hasMore: break
```

## GET admin/libraries/stats

Totals of every library, sorted by name, for the library overview of the browser's Libraries page (admins only; reading counts
are the admin's own). `Cache-Control: no-store`.

```json
[{
  "libraryId": "0SFXV8STHA79N",
  "seriesCount": 112, "booksCount": 1834, "pagesCount": 61210, "fileSize": 48213450752,
  "booksReadCount": 640, "booksInProgressCount": 3, "booksUnreadCount": 1191,
  "booksNotAnalyzedCount": 0, "booksErrorCount": 2, "booksInTrashCount": 1,
  "fileSizeOnDisk": 49001234432, "lastScanDate": "2026-12-11T06:00:12Z",
  "booksIsbnComicInfoCount": 1502, "booksIsbnBarcodeCount": 240, "booksIsbnUserCount": 3, "booksWithoutIsbnCount": 89,
  "booksBarcodePendingCount": 12, "duplicateGroupsCount": 4, "booksIsbnLookupPendingCount": 30
}]
```

- Counted over what the caller sees, so the numbers match the Komga lists: series and books not in the trash, no ignored files,
  no books hidden by a replacement, content restrictions (age rating, sharing labels) applied. A library without books has zeros.
- `fileSize`: the sum of those books' file sizes as stored by the last scan (no file is read). `pagesCount`: their pages (0 for books
  not analyzed yet).
- `booksReadCount`, `booksInProgressCount`, `booksUnreadCount`: the caller's own reading of those books (they add up to `booksCount`);
  names as in Komga's `SeriesDto`.
- `booksNotAnalyzedCount`: waiting for (re)analysis (`media.status` `UNKNOWN`, `OUTDATED`). `booksErrorCount`: books the server
  cannot show (`ERROR`, `UNSUPPORTED`; listed with a reason under "Ignored files" until an admin decides).
- `booksInTrashCount`: books whose file is gone, kept until "Empty trash" (`POST /api/stripwolf/v1/admin/libraries/{id}/empty-trash`).
- `fileSizeOnDisk`: admins only (`null` for others): every file of the library the server knows, also ignored files, originals
  hidden by a replacement and series an admin's own restrictions would hide; books in the trash do not count.
- `lastScanDate`: when the last complete scan of the library ended (`null`: never).
- `booksIsbnComicInfoCount`, `booksIsbnBarcodeCount`, `booksIsbnUserCount`, `booksWithoutIsbnCount`: the same books by where their
  ISBN comes from (`metadata.isbnSource`: `COMICINFO`, which includes EPUB metadata; `BARCODE`; `USER`, edited; none). They add up
  to `booksCount`.
- `booksBarcodePendingCount`: admins only (`0` for others, and when the library's `importBarcodeIsbn` is off): books whose back
  cover is still to be searched for a barcode (`docs/architecture.md`, "Barcodes"), counted over the whole library.
- `booksIsbnOcrCount` (after `booksIsbnLookupPendingCount`): of the books counted, those whose ISBN was read from the imprint page
  by OCR (`metadata.isbnSource` `OCR`). Not part of `booksIsbnUserCount`; with the four counts above it adds up to `booksCount`.
- `booksOcrPendingCount`: admins only (`0` for others, when the library's `importOcrIsbn` is off, and when the server cannot run
  OCR): books without an ISBN whose imprint pages are still to be read (`docs/ocr.md`), over the whole library.
- `duplicateGroupsCount`: groups of `GET admin/duplicates` with a book in this library, as the caller sees them.
- `booksIsbnLookupPendingCount`: admins only (`0` for others, and when the library's `lookupIsbnMetadata` is off): books with an
  ISBN (or, while a Metron account is configured, without one but with an issue UPC) still to be looked up in the online
  catalogues, or due for another try (`docs/isbn-lookup.md`), over the whole library.
- `booksUpcCount` (after `booksOcrPendingCount`): of the books counted without an ISBN, those whose barcode or ComicInfo `GTIN` is
  the North American UPC of a single issue (EAN-13 starting with 0 or 1) with its 5-digit add-on (`docs/isbn-lookup.md`, "UPC
  lookup"). Part of `booksWithoutIsbnCount`.
- Cost: two grouped queries (one pass over the caller's libraries' books with their media, metadata and the caller's progress,
  joined by key; one over the series), plus the duplicate candidates (indexed) and, for admins, the pending barcode count;
  about 0.1 s for 50 000 books.

## GET admin/libraries/attention

How many things wait for an admin on each page about the libraries, in all and per library: the numbers on the tabs of a library's
page and on the cards of the browser's Libraries page (admins only, `Cache-Control: no-store`).

```json
{
  "all": { "ignored": 503, "duplicates": 4556, "repeatedPages": 3157, "looseBooks": 757, "missingBooks": 41, "conversions": 0, "imports": 2, "remoteImports": 1, "sync": 1, "files": 191 },
  "libraries": { "0SFXV8STHA79N": { "ignored": 12, "duplicates": 40, "repeatedPages": 9, "looseBooks": 3, "missingBooks": 1, "conversions": 0, "imports": 2, "remoteImports": 1, "sync": 0, "files": 191 } }
}
```

- `ignored`: `needsALook` + `failed` of `GET admin/ignored/summary`. `duplicates`: groups of `GET admin/duplicates` without a kept copy.
  `repeatedPages`: images of `GET admin/page-hashes/unknown`. `looseBooks`: the books of `GET admin/loose-books`. `missingBooks`: series
  with a book that a remote server has and that is not on its way yet. `conversions`: the failures of `GET admin/conversions`.
  `imports`: files in the import folders that need a decision. `sync`: series of remote servers that need a decision; always 0 per
  library, as they belong to none yet. `files`: books in the write folder of a writable library (`GET admin/libraries/write-folder`).
- `libraries` has every library the caller sees. A group of duplicates or a repeated page in two libraries counts for both, so the
  libraries can add up to more than `all`.
- Only counts, no suggestions (working out the series of every loose book takes far longer), and kept until something is written, like
  the other counts.

## GET admin/libraries/{id}/details

The detailed statistics of one library for its "Statistics" page (admins only, `Cache-Control: no-store`, 404 for an unknown
library). Not part of `GET admin/libraries/stats` because it reads every book and page of the library: the library overview never
asks for it.

```json
{
  "libraryId": "0SFXV8STHA79N", "seriesCount": 112,
  "fileSizes": { "count": 1834, "sum": 48213450752, "min": 412311, "max": 734003200, "average": 26288686.3, "median": 24117248 },
  "pageCounts": { "count": 1830, "sum": 61210, "min": 1, "max": 612, "average": 33.4, "median": 48 },
  "booksPerSeries": { "count": 112, "sum": 1834, "min": 1, "max": 120, "average": 16.4, "median": 9 },
  "extensions": [
    { "extension": "cbz", "fileSizes": { "count": 1500, "...": "..." }, "pageCounts": { "...": "..." },
      "contents": [{ "name": "CBZ", "count": 1500 }] },
    { "extension": "cbr", "fileSizes": { "...": "..." }, "pageCounts": { "...": "..." },
      "contents": [{ "name": "CBR", "count": 290 }, { "name": "CBZ", "count": 31 }] }
  ],
  "contents": [{ "name": "CBZ", "count": 1531 }, { "name": "CBR", "count": 290 }, { "name": "PDF", "count": 13 }],
  "statuses": [{ "name": "READY", "count": 1830 }, { "name": "UNSUPPORTED", "count": 4 }],
  "fileSizeRanges": [{ "from": 0, "to": 10485760, "count": 210 }, "..."],
  "pageCountRanges": [{ "from": 1, "to": 25, "count": 96 }, "..."],
  "pageImages": [{ "mediaType": "image/jpeg", "pages": 58003,
    "fileSizes": { "count": 58003, "sum": 45011234567, "min": 1024, "max": 9123456, "average": 776016.1, "median": null },
    "widths": { "count": 58003, "sum": 115426000, "min": 600, "max": 6400, "average": 1990, "median": null },
    "heights": { "count": 58003, "sum": 177329000, "min": 800, "max": 4800, "average": 3057.3, "median": null },
    "landscape": 812 }],
  "largestFiles": [{ "bookId": "0SFY...", "seriesId": "0SFX...", "name": "Saga 01", "seriesTitle": "Saga", "value": 734003200 }],
  "mostPages": ["..."], "fewestPages": ["..."],
  "comicInfoCount": 3, "solidCount": 12, "convertedCount": 25, "convertedSize": 1234567890, "ignoredCount": 2, "trashCount": 1,
  "seconds": 0.21,
  "identification": {
    "books": 1830, "identified": 1412,
    "ways": [
      { "kind": "ISBN", "source": "COMICINFO", "count": 3 }, { "kind": "ISBN", "source": "BARCODE", "count": 1120 },
      { "kind": "ISBN", "source": "OCR", "count": 240 }, { "kind": "ISBN", "source": "MATCHED", "count": 12 },
      { "kind": "ISBN", "source": "USER", "count": 2 }, { "kind": "UPC", "source": "COMICINFO", "count": 0 },
      { "kind": "UPC", "source": "BARCODE", "count": 35 }, { "kind": "UPC", "source": "OCR", "count": 0 }
    ],
    "otherCodes": 18, "unidentified": 418, "otherIsbns": 6,
    "lookups": [{ "name": "FOUND", "count": 1200 }, { "name": "NOT_FOUND", "count": 150 }, { "name": "FAILED", "count": 2 }, { "name": "NOT_YET", "count": 60 }],
    "lookupEnabled": true, "barcodePending": 0, "ocrPending": 140
  }
}
```

`identification` says how the books are identified. A book is **identified** when it has a number that names exactly its album or
issue: an ISBN, or for a comic without one the UPC of a single issue (a North American barcode with its 5-digit add-on,
[isbn-lookup.md](isbn-lookup.md), "UPC lookup"). Other barcode numbers (a European product code, a periodical's ISSN, a UPC
without the issue add-on) find duplicates, but no catalogue knows them, so such a book is not identified (`otherCodes`). Counted
are the books of the catalogue, as the library card counts them for an admin: not in the trash, not ignored, not hidden by a
replacement (so `books` can be lower than `fileSizes.count`). Each book counts once, under its ISBN's source (`COMICINFO`,
`BARCODE`, `OCR`, `MATCHED`, `USER`; an ISBN without a source counts as `USER`), else under its issue UPC's source (`COMICINFO`
before `BARCODE` before `OCR`); `ways` lists every way, also with 0 books. `otherIsbns`: books with more than one ISBN (print and
digital edition). `lookups`: the identified books' online lookup: `FOUND` (a catalogue knew the number, also a `PARTIAL` lookup that
filled something), `NOT_FOUND`, `FAILED` (retried later), `NOT_YET` (never looked up, or not since the number changed).
`barcodePending` and `ocrPending`: books without an ISBN whose back cover or imprint pages are still to be read, as on the library card.

- Counts every file of the library the server knows, like `fileSizeOnDisk`: also ignored files, originals hidden by a replacement
  and series a content restriction would hide. Books in the trash only count in `trashCount`. No file is read.
- A summary (`fileSizes`, `pageCounts`, ...) has `count`, `sum`, `min`, `max`, `average` (one decimal) and `median` (the mean of
  the two middle values for an even count); all `0` without values. The page image summaries have no median (`null`).
- `fileSizes`: bytes of the files as stored by the last scan; its `count` is the number of books. `pageCounts`: the pages of the
  analyzed books (media status `READY` with pages). `booksPerSeries`: over the series with a counted book.
- `extensions`: per file extension (lower case, no dot, `""` for none), most books first. `contents` (there and at the top): what
  the analysis found the files really are (`CBZ`, `CBR`, `CB7`, `CBT`, `PDF`, `EPUB`, `ACBF`; for a file not analyzed yet its
  extension in upper case): a `.cbr` that is a ZIP archive counts as `CBZ`.
- `statuses`: books per media status (`READY`, `UNKNOWN`, `OUTDATED`, `ERROR`, `UNSUPPORTED`), most first.
- `fileSizeRanges` (bytes: under 10 MiB, 10 to 25, 25 to 50, 50 to 100, 100 to 250, 250 to 500, from 500 MiB) and
  `pageCountRanges` (1 to 24, 25 to 49, 50 to 99, 100 to 199, 200 to 499, from 500): `from` included, `to` excluded (`null`: no
  end), every range listed, also empty ones.
- `pageImages`: the pages of the counted books per image type, most pages first. `fileSizes` over the pages whose size is known,
  `widths` and `heights` over the pages whose dimensions are known (libraries with `analyzeDimensions`); `landscape`: of those, the
  pages wider than high (often double pages).
- `largestFiles`, `mostPages`, `fewestPages`: 5 books each (`value`: bytes or pages); `fewestPages` often finds an incomplete file.
- `comicInfoCount`: books whose file holds a `ComicInfo.xml`. `solidCount`: solid RAR or 7z archives. `convertedCount`,
  `convertedSize`: books the server keeps a converted CBZ of, and their bytes. `ignoredCount`: files kept out of the catalogue.
- `seconds`: how long counting took. Cost: one pass over the library's books (with media, series title and ComicInfo by key) and
  one over their pages (each book's pages by primary key), both started from the library's books even without planner statistics;
  about 0.6 s for 50 000 books with 500 000 pages.

## Folder structure

What the folders of a library stand for, and browsing by them ([folder-structure.md](folder-structure.md)). Folders are paths relative
to the library folder, `/` separated.

### GET libraries/{id}/series-folders

The folders with series in them or below them, as far as the user may see those, in natural order. `path` is `""` for the library
folder itself, `seriesCount` counts the series directly in the folder (0 for one that only holds other folders), `author` is the
person an author folder is named after, else `null`. **404** for a library the user may not see.

```json
[{"path": "", "seriesCount": 12, "author": null},
 {"path": "Arleston, Christophe", "seriesCount": 2, "author": "Christophe Arleston"}]
```

The series of a folder: `POST series/list` with `{"condition": {"folder": {"operator": "is", "value": "Arleston, Christophe"}}}` (also
`isNot`; `""` for those directly in the library folder; together with `libraryId`, since two libraries can have the same folder).

### GET, PUT admin/libraries/{id}/folder-rules, POST admin/libraries/{id}/folder-rules/preview

Admins only (**403** otherwise, **404** for an unknown library). `GET` answers what is stored and the folders that hold other folders
with books: `folders` counts the folders with books below, `books` the books in it and below it, `depths` says how many levels deep those
folders lie. The outer `depths` counts the folders with books by depth; `example` is the one with the most books.

```json
{"rules": {"levels": {"2": ["AUTHOR", "SERIES"], "3": ["GROUP", "AUTHOR", "SERIES"]}, "marks": {"Garth Ennis": "AUTHOR", "Green Lantern/v2": "SERIES"}},
 "folders": [{"path": "Garth Ennis", "folders": 4, "books": 31, "depths": [2]}],
 "depths": [{"depth": 2, "folders": 120, "books": 1310, "example": "Garth Ennis/303"}]}
```

`PUT` stores a `rules` object as a whole and queues a scan (**204**). `levels` says for folders with books 2 to 8 levels
deep what each level is from the top, up to the one that is the `SERIES`; levels below it are parts of the series, and a depth left out has groups around its
series. `marks` are single folders that differ; the folders inside one are groups unless marked too. Both take `GROUP`, `AUTHOR` and `SERIES`. Levels that do not end with their only `SERIES`, a path that is no path inside the library, another kind or more than 5,000 marks is **400**.

`POST .../preview` takes the same body and stores nothing. It answers `seriesBefore`, `seriesAfter`, and `merged` (`path`, `title`, `folders`,
`books`), `retitled` (`path`, `before`, `after`) and `authors` (`path`, `name`, `series`). The lists are cut; `mergedCount`,
`retitledCount` and `authorCount` count all.

### GET, PUT, POST admin/libraries/{id}/arrangement

Arranging the files of a writable library ([folder-structure.md](folder-structure.md), "Arranging the files"). Admins only (**403** otherwise, **404**
for an unknown library). `target` is `NONE`, `SERIES` or `AUTHOR_SERIES` (**400** for another value).

`GET` answers the structure and the last 10 runs, newest first:

```json
{"target": "SERIES", "writable": true, "authorsPossible": true, "running": false,
 "runs": [{"id": 3, "target": "SERIES", "createdDate": "2026-12-31T14:02:11Z", "series": 12, "waiting": 0, "moved": 11, "undone": 0, "canUndo": true,
           "problems": [{"title": "Bone", "from": "Old/Bone", "to": "Bone", "problem": "NAME_TAKEN", "detail": "Bone/Bone 01.cbz"}]}]}
```

`waiting` series of a run while `running` is `false` were left by a stop of the server. `authorsPossible` is `false` while 2 levels are described as
`["SERIES"]`.

`PUT` with `{"target": "AUTHOR_SERIES"}` stores the structure for new series; no file moves (**204**).

`GET admin/libraries/{id}/arrangement/plan` with `?target=SERIES` works out the moves and changes nothing (**409** when the library is not writable or the structure
not possible):

```json
{"target": "SERIES", "token": "9f2c…", "seriesCount": 40,
 "moves": [{"seriesId": "0H…", "title": "Lanfeust", "from": "Arleston, Christophe/Lanfeust", "to": "Lanfeust", "books": 8, "looseFiles": [], "joins": null}],
 "problems": [{"title": "Special", "from": "X-Men/Special", "to": "X-Men - Special", "problem": "SAME_NUMBERS", "detail": null}]}
```

`joins` is the title of the series that lies in `to` already and takes the books in. `looseFiles` are files of the series outside its folder.

`POST` with `{"target": "SERIES", "token": "9f2c…", "leaveOut": ["0H…"]}` approves that plan without the series in `leaveOut`, stores the
structure and moves the files in the background (**202**). **409** when the plan is another one by now, nothing is left to move, or files are being
moved already.

`POST admin/libraries/{id}/arrangement/{run}/undo` moves back what a run moved (**202**); **409** unless its `canUndo` is `true`. The progress is the
catch-up task `ARRANGE_FILES` of the library.

| `problem` | Why the series stays |
|---|---|
| `SAME_NUMBERS` | A series of the same name with the same book numbers lies there |
| `SEVERAL_SERIES` | Several series of that name lie there |
| `NAME_TAKEN` | A file of the same name is there |
| `OCCUPIED` | Another series lies there that has to move first |
| `WRITE_FOLDER` | Some of its books lie in the write folder |
| `FOLDER_RULE` | The folder there is described as one series, or lies in one |
| `BUSY` | While moving: a book was being converted |
| `GONE` | While moving: its files were not there any more |
| `FAILED` | While moving: the disk refused it (`detail`), all of it or, for a moved series, a loose file or a cover |

## ISBN lookup

### POST books/{id}/isbn-lookup

Admins only. Looks the book's ISBN (for a comic without one: the UPC of its barcode, from Metron, `docs/isbn-lookup.md` "UPC
lookup") up in the online catalogues now (also in a library without `lookupIsbnMetadata`) and fills its
empty details, with the same rules as the background lookup (`docs/isbn-lookup.md`: values from ComicInfo.xml, EPUB metadata and
edits always win). Answers from the cache when a catalogue was asked about this ISBN before. 404 for an unknown book.

```json
{ "result": "APPLIED", "fields": ["title", "summary", "releaseDate", "authors", "links", "seriesPublisher"], "sources": ["DNB", "GOOGLEBOOKS"],
  "fieldSources": { "title": "DNB", "summary": "GOOGLEBOOKS", "releaseDate": "DNB", "authors": "DNB", "links": "DNB+GOOGLEBOOKS", "seriesPublisher": "DNB" } }
```

- `result`: `APPLIED` (a catalogue knew the ISBN; `fields` lists what was filled, empty when everything was there already),
  `PARTIAL` (filled what the catalogues that answered knew, but another could not be asked or asked to slow down; the background
  lookup tries again later and fills what is still empty), `NONE` (no catalogue knows it), `FAILED` (no catalogue answered; tried
  again later), `null` (the book has no ISBN).
- `fields`: `title`, `summary`, `number`, `releaseDate`, `authors`, `links`, `seriesPublisher`, `seriesLanguage`.
- `sources`: the catalogues that knew the ISBN (`DNB`, `BNF`, `KB`, `LOC`, `OPENLIBRARY`, `GOOGLEBOOKS`, `METRON`).
- `fieldSources`: the catalogue each filled field came from (links: every catalogue with a page, joined by `+`).
- `unavailable`: for `PARTIAL` and `FAILED`, the catalogues that could not be asked: `{ "source": "GOOGLEBOOKS", "reason":
  "RATE_LIMITED", "problem": "daily quota used up", "until": "2026-12-15T00:10:00+00:00" }`. `reason` is `RATE_LIMITED` (asked
  again after `until`) or `FAILED` (no answer, an error status or an unreadable answer; `problem` says which); `problem` and
  `until` may be null. A refused key or account is `RATE_LIMITED` with `problem` "API key refused: check the Google Books API
  key" or "sign-in refused: check the Metron API token". Empty otherwise.

### GET books/{id}/isbn-lookup

Admins only. The book's last lookup, background or by hand; 204 when it was never looked up, 404 for an unknown book. The book
page shows it as "From catalogues".

```json
{ "isbn": "9783958391017", "result": "APPLIED", "lookedUpDate": "2026-12-12T18:00:00Z",
  "fields": [ { "field": "title", "sources": ["DNB"] }, { "field": "summary", "sources": ["GOOGLEBOOKS"] } ], "unavailable": [] }
```

`unavailable` as in the POST answer, as things are now (a rate limit that has passed is no longer listed). For a comic looked up by
its UPC, `isbn` holds the code as kept for duplicates: the EAN-13, `+` and the add-on (`"0759606095582+00111"`).

### GET books/{id}/catalogue-search

Admins only. "Fetch details" (`docs/isbn-lookup.md`, "Fetch details"): the editions of the book's album that the national library
of its language knows, found by title, best first (at most 8), for a person to pick from. Changes nothing; sends only the title
words to the catalogue. Without parameters the book's own title (empty when it is only the file name: "Drachenritter 01",
"Deel 02"), series title and number are searched; with any of `title`, `series` and `number` those (empty ones count as none).
404 for a book the caller cannot see.

```json
{ "query": { "title": "De stalen bloempot", "series": "Suske en Wiske", "number": "145" },
  "catalogues": ["KB"],
  "candidates": [ { "isbn": "9789002242052", "catalogue": "KB", "title": "De stalen bloempot", "series": "Suske en Wiske", "number": "145",
                    "publisher": "Standaard", "releaseDate": "2010-01-01", "language": "nl", "authors": [ { "name": "Willy Vandersteen", "role": "writer" } ],
                    "score": 15.0 } ],
  "unavailable": [] }
```

- `catalogues`: the catalogues searched, by the series' language, else the library's file name languages (`namingLanguages`),
  else all: `DNB` (German), `BNF` (French), `KB` (Dutch: its linked data and its SRU interface together), `METRON` (English, only
  while a Metron account is configured: single issues by series and number) and `LOC` (English: collected editions by title).
  Empty when none fits the book's language; `candidates` is then empty.
- `candidates[].score`: how well the edition fits (title words, +2 the series, +3 the number, less for an omnibus, an audio book or
  another language; `docs/isbn-lookup.md`). Records without an ISBN are left out, except Metron issues; one entry per ISBN.
- `candidates[].recordId` (since Contracts 2.13.0): a Metron issue's id, for a candidate found without its ISBN and details
  (Metron's search lists series, number and cover date only; `title` is null and `isbn` empty). Its details are at
  `GET catalogue-records/METRON/{recordId}`. Absent for an ISBN.
- `unavailable`: the catalogues that could not be asked, as in `POST books/{id}/isbn-lookup`.

The pick is saved with `PATCH books/{id}/metadata` and `"isbnSource": "MATCHED"` (StripWolf addition to the body; `USER`, the
default, or `MATCHED`; any other value is refused with 400): the ISBN of an edition of the album, not necessarily the printing in
hand, so the barcode or OCR search of the book may still replace it while it is not locked. Sending the same ISBN again keeps its
source.

### GET catalogue-records/{catalogue}/{id}

Admins only. The details of a candidate known by its catalogue's own id (`candidates[].recordId`; only `METRON` issues so far), in
the shape of `GET isbn-lookup/{isbn}`: `isbn` is the issue's ISBN (a collected edition's), empty for a single issue; `links` holds
the issue's Metron page; every `fieldSources` value is `METRON`. One request to Metron, paced and rate limited with the UPC
lookups; `found` is false for an issue Metron does not know or while no Metron account is configured, and `unavailable` names
Metron when it could not be asked. 400 for another catalogue or an id that is not a number. Changes nothing.

### GET isbn-lookup/{isbn}

Admins only. What the catalogues of the ISBN's group know about it (`docs/isbn-lookup.md`, "Catalogues by ISBN group"), merged as
an ISBN lookup would fill a book, without changing any book: the browser shows it next to the book's values after a pick. Uses and
fills the same cache as the lookup. 400 for a value that is not an ISBN.

```json
{ "isbn": "9789002268502", "found": true, "title": "De gezanten van Ghana", "series": "Suske en Wiske", "number": "350",
  "publisher": "Standaard Uitgeverij", "releaseDate": "2019-01-01", "summary": "Suske en Wiske reizen naar Ghana.", "language": "nl",
  "authors": [ { "name": "Willy Vandersteen", "role": "writer" } ],
  "links": [ { "label": "KB, nationale bibliotheek", "url": "https://data.bibliotheken.nl/id/nbt/p123456789" } ],
  "fieldSources": { "title": "KB", "number": "KB", "releaseDate": "KB", "summary": "KB", "authors": "KB", "seriesPublisher": "KB", "seriesLanguage": "KB", "links": "KB" },
  "unavailable": [] }
```

`found` is false (and the values empty) when no catalogue knows it; `unavailable` as in `POST books/{id}/isbn-lookup`.

### GET admin/ocr/page-order

Admins only. Per library that searches with OCR (or has finds), where the OCR found its ISBNs and whether it tries the likely pages
first (`docs/ocr.md`, "Learned order"): `finds` (the back cover included), `learned` (`false` until
`minFinds`), and `slots` most often first, each `side` `FRONT` (page `offset`) or `BACK` (`offset` pages before the end: 1 the last
inner page, 0 the back cover) with its `count`. `times` says what the library's searches cost so far (`docs/ocr.md`, "What it
costs"), one entry per `result` (`FOUND`, `NONE`, `NO_TEXT_PAGE`, `FAILED`): the `books` searched, the `textPages` read by OCR
(the back cover is not counted) and the `seconds` the searches took in all:

```json
[ { "libraryId": "…", "libraryName": "Bandes dessinées", "finds": 212, "learned": true, "minFinds": 50,
    "slots": [ { "side": "BACK", "offset": 1, "count": 150 }, { "side": "FRONT", "offset": 2, "count": 41 }, { "side": "BACK", "offset": 0, "count": 9 } ],
    "times": [ { "result": "FOUND", "books": 212, "textPages": 260, "seconds": 410.5, "upcs": 0 }, { "result": "NO_TEXT_PAGE", "books": 340, "textPages": 0, "seconds": 520.1, "upcs": 12 } ] } ]
```

### GET admin/books/{id}/barcode

Admins only. The barcode the barcode search read in the book (`docs/architecture.md`, "Barcodes"), so one can see why a book has
a UPC or another code instead of an ISBN; when it read none, the barcode number the OCR read as text (`docs/ocr.md`, "Finding
UPCs"); 404 when neither found one or never ran (and for a book the caller cannot see).

```json
{ "code": "8712345678906 00123", "page": 1, "prefix": "EAN", "country": "NL", "source": "BARCODE" }
```

- `source`: `BARCODE` (the barcode search) or `OCR` (its numbers read as text).
- `code`: the EAN-13 (a UPC-A with a leading 0), then a space and the 2- or 5-digit add-on when the barcode has one.
- `page`: the page it was read on (1-based).
- `prefix`: what the first digits say: `ISBN` (978/979), `ISSN` (977, a periodical), `UPC` (0 or 1, North America), `IN_STORE`
  (2), `COUPON` (98/99), else `EAN` (a national product code).
- `country`: only for `EAN`, the GS1 member organisation of the prefix as a two-letter code (`NL`, `BE`, `FR`, `DE`, ...), when
  known; it says where the code was registered, not where the comic was printed.

### GET admin/books/{id}/ocr, POST admin/books/{id}/ocr

Admins only. `GET`: the stored OCR search of the book's imprint pages (`docs/ocr.md`, "A book's search"); 404 when it was never
searched and cannot be read either (and for a book the caller cannot see). A book without a stored search that can be read
(never searched yet, or its search was forgotten) answers with `result` null and `canReadAgain` true, so the book page still offers
"Read again". `reading` is `QUEUED` or `RUNNING` while a
"Read again" waits or runs (null otherwise), and without a stored search `result` and `scannedDate` are then null. `result` is `FOUND`, `NONE`, `NO_TEXT_PAGE` or `FAILED`; `current` is false when
the search was made for another state of the file or, without an ISBN, by an older search version (the book is then read again);
`textPages` the text pages read; `readPages` the pages read by OCR in the order read (text pages and the covers read whole) and
`failedPages` those that could not be read (both empty for searches stored before they were kept); with `FOUND` the `isbn`, its
`page` and `line`. `canReadAgain`: whether `POST` would read the book again.

```json
{ "result": "NONE", "scannedDate": "2026-12-18T19:12:03Z", "readerVersion": 5, "current": true, "textPages": 1, "seconds": 2.1,
  "readPages": [52, 4], "failedPages": [], "isbn": null, "page": null, "line": null, "canReadAgain": true,
  "reading": null }
```

`POST`: forgets the stored search and reads the book again at once (ahead of background work, also while it is paused); 202. 400 when the library does
not search with OCR, the OCR cannot run on this server, or the book has an ISBN of its own (anything but none or `MATCHED`, or a
locked one), which a search would not replace.

### GET admin/isbn-lookup/catalogues

Admins only. How each catalogue in use has answered since the server started (memory only), for the Server page:

```json
[ { "source": "DNB", "prefixes": ["978-3"], "status": "OK", "asked": 185, "found": 160, "notFound": 25, "failed": 0, "unreadable": 0,
    "rateLimited": 0, "problemsInARow": 0, "lastAskedDate": "…", "lastFoundDate": "…", "lastProblemDate": null, "lastProblem": null,
    "blockedUntil": null } ]
```

`prefixes`: the ISBN prefixes whose lists ask it (`*`: every other ISBN). `status`: `OK`, `NOT_ASKED`, `RATE_LIMITED` (until
`blockedUntil`), `FAILING` (3 or more failures in a row), `UNREADABLE` (the last answer could not be read: an SRU diagnostic, a
changed JSON or XML shape, an HTML error page; the interface may have changed), `NOTHING_FOUND` (asked 20 times or more without
finding anything).

The changed book and series come through `GET sync` and the event stream like any edit.

## GET admin/duplicates

Groups of books that are in the collection more than once. Admins only, `Cache-Control: no-store`. The server does nothing with duplicates by
itself; admins can record the copy to keep per group and download the other copies as a cleanup list (below). The browser's admin page "Duplicates" shows it.

```http
GET /api/stripwolf/v1/admin/duplicates?reason=FILE&library_id=0SFXV8STHA79N&page=0&size=20
```
```json
{
  "content": [{
    "reason": "FILE",
    "key": "6c1e0f6d4ad6a0a2b4c0d7b6f7e81a2c",
    "books": [{
      "id": "0SG4XH7TQ2B1C", "seriesId": "0SG4XH7S0Q9MN", "libraryId": "0SFXV8STHA79N", "libraryName": "Comics",
      "seriesTitle": "Saga", "title": "Saga 1", "number": "1", "path": "Saga/Saga 1.cbz", "size": 52428800, "format": "CBZ",
      "pagesCount": 160, "isbn": "9781607066019", "isbnSource": "BARCODE", "readPage": 12, "completed": false,
      "writable": false, "converted": false
    }, { "id": "0SG4XJ0A1B2C3", "libraryName": "Inbox", "path": "Saga 1 (copy).cbz", "...": "..." }],
    "keptBookId": "0SG4XH7TQ2B1C"
  }],
  "pageable": { "...": "..." }, "totalElements": 4, "totalPages": 1, "...": "..."
}
```

- `reason` `FILE`: identical files, the same XXH128 file hash (`key`), across libraries; books of libraries with "Hash files" off
  (Komga's `hashFiles`) have no hash and are not compared. `ISBN`: the same ISBN-13 (`key`) among books whose files are not all
  identical (a group of identical files with one ISBN is only listed as `FILE`). `GTIN`: the same barcode number that is not an
  ISBN (an EAN, UPC or EAN-8, from the ComicInfo.xml `GTIN` or read from a cover or an indicia page, `importBarcodeIsbn`) among books whose
  files are not all identical. `key` is the number as EAN-13 (UPC-A with a leading 0) or EAN-8 digits, or `main+addon` when a
  ComicInfo GTIN carries a 2- or 5-digit add-on or the barcode search read one. Codes that name a periodical rather than one issue never group (ISSN `977`, German
  press codes `414`/`419`/`434`/`439`, North American UPCs `0`/`1`, the series code of a US comic, unless written with the issue
  add-on), nor do ISBNs (`978`/`979`, the `ISBN` groups), in-store codes (`2`) and coupons (`98`, `99`). A book can be in one group
  of each reason.
- Query: `reason` (`FILE`, `ISBN` or `GTIN`; anything else is 400), `library_id` (groups with at least one book in that library; the group
  still lists its visible books in other libraries), `decided` (`true`: groups with a kept copy, `false`: undecided ones; anything
  else is 400), `page`, `size`, `unpaged` as in Komga. The result is a Komga page (Spring's `Page`
  shape), ordered by reason (`FILE`, then `ISBN`, then `GTIN`), then the smallest series sort title of the group, then the key.
- `books`: ordered by library name, series and number. `path`: relative to the library root. `format`: `CBZ`, `CBR`, `CB7`,
  `CBT`, `PDF`, `EPUB`. `pagesCount` `0` for books not analyzed. `readPage`/`completed`: the caller's own read progress (`null`/`false`
  when unread). `isbnSource` as in `BookMetadataDto` (`null` without an ISBN). `gtinSource` (`GTIN` groups only, else `null`):
  where the book's number came from, `COMICINFO` or `BARCODE` (`COMICINFO` when both). `otherIsbn` (`ISBN` groups): the book has the group's ISBN only as
  one of its other ISBNs (`metadata.otherIsbns`), its own `isbn` is another one.
  `writable`: the book's library is writable. `converted`: a CBZ the server made by a conversion (`convertToCbz`); its source is
  superseded and never a member.
- `keptBookId`: the copy an admin keeps (`PUT admin/duplicates/choice`), `null` while undecided or when that book is no longer one of the
  group's books (deleted, moved out, its hash, ISBN or GTIN changed).
- Not in any group: books in the trash, ignored files, originals hidden by a replacement. Books that only share some pages (an issue
  and the collection that contains it) are not found here; repeated single pages are "Repeated pages" below.
- Cost: the candidate keys come from indexes on `book.file_hash`, `book_metadata.isbn` and `book_gtin.gtin` (keys that occur more than once);
  only their books are checked against the caller's access, so the query grows with the number of duplicates, not the collection.

### PUT admin/duplicates/choice, DELETE admin/duplicates/choice

Admins only (others 403). Records which copy of a group is kept; nothing is hidden, moved or deleted because of it.

```http
PUT /api/stripwolf/v1/admin/duplicates/choice
{ "reason": "FILE", "key": "6c1e0f6d4ad6a0a2b4c0d7b6f7e81a2c", "keptBookId": "0SG4XH7TQ2B1C" }
```

204; 400 without a valid `reason`, `key` and `keptBookId`; 404 when there is no such group or the book is not one of its books (as
the admin sees them). A second `PUT` replaces the choice. `DELETE /api/stripwolf/v1/admin/duplicates/choice?reason=FILE&key=...` forgets
it (204, also when there was none).

### GET admin/duplicates/cleanup

Admins only. The copies to clean up: every book of a decided group that is not its kept copy, and not the kept copy of another
decided group either (a file kept as the best of its identical copies is never listed because its ISBN group kept another file).
Each book once, ordered by library name and path. `Cache-Control: no-store`, sent as a download (`Content-Disposition: attachment`).

- `format=csv` (default): `text/csv`, UTF-8 with a byte order mark (spreadsheets read the umlauts), comma separated, CRLF, every
  value quoted, a header row: `path,library,relativePath,size,format,reason,key,keptPath,libraryWritable,bookId`. `path` and
  `keptPath` are full paths as the server sees them (in a container: the mounted paths). A `library`, `relativePath` or `key` value starting with
  `=`, `+`, `-`, `@`, a tab or a carriage return gets a leading apostrophe so a spreadsheet does not run it as a formula (file names
  come from the files, untrusted); the full paths stay exactly as they are.
- `format=txt`: `text/plain`, one full path per line (LF) after `#` comment lines, for a script. A path containing a line break is
  left out (a script would read it as two paths) and counted in a comment; the CSV lists it.
- `library_id`: only copies in that library. Any other `format` is 400.

### GET admin/duplicates/series

Admins only. Series of one library whose title or folder name is the same once folded like an import compares them (case,
accents, punctuation, collection status tags like `(ic) 1-12`; the library's naming languages): usually a series folder that exists
twice, which makes imports and loose books `SEVERAL_SERIES`. `library_id` limits it to one library. Answers
`[{"libraryId", "libraryName", "name", "series": [{"id", "title", "folder", "books"}], "sharedNumbers": ["22"]}]`: `folder` relative to
the library folder (or write folder), `books` the series' numbered books, `sharedNumbers` the numbers more than one of the series
has (likely the same books twice). Read-only. `Cache-Control: no-store`.

## Repeated pages

Pages whose image recurs in many books (a scanner's credit page, a publisher's advert), for libraries with the Komga option
`hashPages` (off by default). The server finds them cheaply: ZIP, RAR and 7-Zip archives (and EPUBs) declare a CRC-32 and size
per entry, which the analysis stores with each page; a CRC and size pair in at least three different books (identical files count
once; server option `StripWolf:RepeatedPageMinBooks`) of such libraries is read and hashed (XXH3-128 of the page's bytes, as
Komga's page hashes) in the background. PDF pages are not compared. Details: `docs/architecture.md`, "Repeated pages".

An admin decides per image, with Komga's actions: `DELETE_AUTO` or `DELETE_MANUAL` skips the page, `IGNORE` keeps it and takes it
off the list. **Files are never changed.** A skipped page has `"skip": true` in `GET books/{id}/pages` (in every book of a library
with `hashPages` that has the image, also books added later); readers leave it out like a ComicInfo `Deleted` page, it keeps its
number and is still served. A book whose every page would be skipped is read whole (`skip` false everywhere). The Komga API lists
pages without `skip`.

The endpoints are Komga's (`docs/komga-compatibility.md`, "Deliberate deviations"), admins only, with StripWolf fields after
Komga's:

- `GET admin/page-hashes?action=DELETE_AUTO&action=IGNORE&page=&size=&sort=`: the decided images, `PageHashKnownDto` plus a page that
  shows it: `bookId` and `pageNumber` (for `books/{bookId}/pages/{pageNumber}/thumbnail`; `null` and 0 when no book has it any
  more), `mediaType`, `width`, `height`. `library_id` lists the images in a book of that library. `matchCount` counts the pages with the image, `deleteCount` is always 0.
- `GET admin/page-hashes/unknown`: the repeated images no one decided on, most pages first: `PageHashUnknownDto` (`hash`, `size`,
  `matchCount`) plus `bookCount`, `seriesCount`, `bookId`, `pageNumber`, `mediaType`, `width`, `height`. `library_id` as above; the
  counts stay those of every library.
- `GET admin/page-hashes/{hash}`: the pages with the image, by book path: `PageHashMatchDto` (`bookId`, `url`, `pageNumber`,
  `fileName` (always `""` here), `fileSize`, `mediaType`) plus `seriesId`, `seriesTitle`, `bookTitle`, `libraryId` and `skipped`.
- `GET admin/page-hashes/{hash}/thumbnail`, `GET admin/page-hashes/unknown/{hash}/thumbnail[?resize=]`: the image from the first book that has
  it (a page thumbnail; the unknown one without `resize` is the page itself, as Komga).
- `PUT admin/page-hashes` with `{"hash": "...", "size": 12345, "action": "DELETE_AUTO"}`: records or changes the decision (202). The hash
  is lowercased; an unknown action or a hash that is not hexadecimal is 400.
- `DELETE admin/page-hashes/{hash}`: forgets the decision (204; 404 when there was none): the image is listed as unknown again.
- `POST admin/page-hashes/{hash}/delete-all`: marks the image `DELETE_MANUAL` (202); files are never changed.

## Panels

The panels of a book's pages (`docs/panels.md`): from the comic's ACBF frames, later also drawn in the browser or detected.

### GET books/{id}/panels

```json
{"bookId": "0SG4XXGXSPHTY", "pages": [
  {"number": 2, "source": "ACBF", "reviewed": true, "panels": [
    {"x": 0, "y": 0, "width": 0.5, "height": 1, "points": null},
    {"x": 0.5, "y": 0, "width": 0.5, "height": 1, "points": [{"x": 0.5, "y": 0}, {"x": 1, "y": 0}, {"x": 1, "y": 1}, {"x": 0.6, "y": 1}]}]}]}
```

Only pages with panels are listed, by page number. Coordinates are 0..1 of the page, x to the right, y down; panels in reading
order. `points` is the outline of a panel that is no axis-aligned rectangle (else `null`); `x`, `y`, `width`, `height` are always its
bounding box. `source` is `ACBF`, `EDITED` or `DETECTED`; `reviewed` is false only for detected panels nobody checked. A book
without panels answers `"pages": []`; hidden and unknown books are **404**. A page a person checked as having no panels (a text page)
is listed with `"panels": []`. Book search: condition `panels` (`docs/book-search.md`).

### PUT books/{id}/panels/{number}

The panel editor saves one page (needs `PANEL_EDIT` or `ADMIN`, **403** otherwise):

```json
{"reviewed": true, "panels": [{"x": 0, "y": 0, "width": 1, "height": 0.5}, {"x": 0, "y": 0.5, "width": 1, "height": 0.5}]}
```

The panels, in reading order, replace whatever the page had, also its ACBF frames, as source `EDITED`; the answer is the stored
page (`PagePanelsDto`). `points` may give an outline (3 to 1,000 points, as many as the server reads from a file's frame). An empty list with `reviewed` true marks a page without
panels; an empty list with `reviewed` false removes the page's panels. Values a little outside 0..1 are clamped; more, a panel
under 1% of the page wide or high, more than 200 panels or a malformed body is **400**. A book the user cannot see or a page it
does not have is **404**. The book file is not changed.

### PUT books/{id}/pages/{number}/type

The panel editor sets a page's type (needs `PANEL_EDIT` or `ADMIN`): `{"type": "BackCover", "doublePage": false}`. `type` is one
ComicInfo page type (any case; null for none), else **400**. It wins over ComicInfo.xml's `Pages`, also after a new analysis, and
shows in `GET books/{id}/pages` (`type`, `doublePage`); a new front cover makes the book's cover again. **204**; **404** for a book
the user cannot see or a page it does not have. The file changes only with `POST books/{id}/panels/file` (into its ComicInfo.xml).

### GET and POST books/{id}/panels/file

Saving panels into the book's CBZ (`docs/panels.md`, "Saving panels into the file"; needs `PANEL_EDIT` or `ADMIN`). `GET` answers
whether it can be done, `POST` (no body) does it:

```json
{"state": "WRITABLE", "document": "book.acbf", "created": false, "pages": 12}
```

`state` is `WRITABLE` (a CBZ in a writable library or its write folder), `CONVERTED` (another format whose library keeps a CBZ of it
in the write folder: the panels go there), `CONVERT` (the same, but that CBZ is not made yet: `POST` starts the conversion, answers
**202** with `CONVERTING`, and the conversion writes the panels), `CONVERTING`, `READ_ONLY`, `FORMAT` (not a CBZ and no stored CBZ),
`MISSING` (the file is not there) or `NOTHING_REVIEWED`; `document` (null when no page had panels to write), `created` (the CBZ got
a new `book.acbf`), `pages` (pages whose panels were written) and `pageTypes` (pages whose type went into its ComicInfo.xml) come
with a `POST` that wrote the file. Only checked pages are written; the book keeps its `fileHash` (docs/comicinfo.md, "Writing details into the files"). `POST`
answers **409** for `READ_ONLY`, `FORMAT`, `MISSING`, `NOTHING_REVIEWED`, `CONVERTING` and when the file cannot be written, **422** when the CBZ (or its ACBF document)
cannot be read, **404** for a book the user cannot see.

## GET and POST admin/books/{id}/file-details

The book's details in its file (`docs/comicinfo.md`, "Writing details into the files"; admins). `GET` says whether they can be
written and which ComicInfo.xml elements the file lacks; `POST` (no body) writes them:

```json
{"state": "WRITABLE", "changes": ["Summary", "Writer", "Penciller", "Inker", "Colorist", "Letterer", "CoverArtist", "Editor", "Translator"], "writtenDate": "2026-12-18T10:12:03Z"}
```

`state` is `WRITABLE` (a CBZ in a writable library or its write folder), `CONVERTED` (another format whose library keeps a CBZ of it in
the write folder: the details go there), `CONVERT` (the same, but that CBZ is not made yet: `POST` starts the conversion, which writes
the details, and answers **202** with `CONVERTING`), `CONVERTING`, `READ_ONLY` (a read-only library without a write folder that holds
the file), `FORMAT` (not a CBZ and no CBZ kept of it), `MISSING` or `UNSUPPORTED` (a ZIP that cannot be changed safely, or a
ComicInfo.xml that cannot be read). `changes` are the elements the file lacks or (for a locked value) has otherwise; after a `POST`
the elements written, empty when the file had them all. `writtenDate` is when the server last wrote into the book's own file (null:
never). The book keeps its id and `fileHash`; `sizeBytes` and `fileLastModified` are the new file's. `POST` answers **409** for
`READ_ONLY`, `FORMAT`, `MISSING`, `UNSUPPORTED` and when the file cannot be written, **404** for a book the user cannot see.

## GET, POST and DELETE admin/books/{id}/smaller

The smaller copy of an oversized comic archive (`docs/architecture.md`, "Smaller copies"; admins): its pages written again with fewer
bytes. `GET` says what there is, `POST` (no body) has the copy made ahead of all background work, `DELETE` goes back to
the original (deletes the copy, or takes it off the queue). All three answer with:

```json
{"state": "AVAILABLE", "originalBytes": 961779119, "smallerBytes": 0, "pagesDone": 0, "pagesTotal": 186, "canDeleteOriginal": false,
 "choices": [{"resolution": "REDUCED", "bytes": 204918076, "recommended": true, "screenColours": false, "samples": […]}, {"resolution": "SAME", "bytes": 447952702, "recommended": false, "screenColours": false, "samples": […]},
             {"resolution": "SMALLEST", "bytes": 118300211, "recommended": false, "screenColours": false, "samples": […]}], "samplePage": 78}
```

`state` is `NONE` (nothing is offered: the book is not oversized, is no archive, or its library has no write folder or writable
root), `AVAILABLE`, `TRYING` (a few pages are being tried out; `pagesDone` and `pagesTotal` count the page images then), `QUEUED`, `RUNNING`, `READY` (the book is read and downloaded as the
copy; the original is still there) or `FAILED` (with the reason in `error`; it can be asked for again). `smallerBytes` is the size of
the copy, 0 until the state is `READY`. `choices` are the copies worth making with their expected size, the recommended one first: null
before the pages were tried out, empty when none is worth it. `screenColours`: pages stored in printing inks (CMYK) get screen colours in
that copy, so what a printer needs is only in the original. `samples`: the pages tried out as they would be in that copy, such as
`{"number": 78, "width": 1920, "height": 3072, "bytes": 1101004}`.

`POST admin/books/{id}/smaller/samples` tries out a few pages (**202**, the same answer; **409** when nothing is offered); ask with `GET` until
the state is not `TRYING` any more. `GET admin/books/{id}/smaller/samples/{resolution}?page=78` then sends a page of `samples` as it would
be in that copy, without `page` the one in `samplePage` (**404** for a page that was not tried out, and once the trial is forgotten: only
the last few are kept, until the server stops).

`POST admin/books/{id}/smaller?resolution=REDUCED` scales pages far larger than an ordinary scan down; `SMALLEST` scales
pages down to the height of a 4K screen (2160 pixels), ordinary scans too; `SAME` (the default) keeps the size of
every page. Any other value is a **400**.

`canDeleteOriginal` is false when the server only reads the original's folder.

`POST admin/books/{id}/smaller/keep` deletes the original for good (**204**); the copy takes its place and stays the same book. Where
the server may not delete it (**409**), delete the file by hand: the next scan does the rest.

`GET books/{id}/pages/{n}?rendition=original` sends a page of the original while there is a copy, to compare the two; without a copy it
is the page as always. Any other `rendition` of a page is a **400**. A page of a solid archive's original can take a while: the archive
is read from its start. `GET books/{id}/pages?rendition=cbz` lists the pages with the pixels and bytes they have in the copy.

**404** for a book the user cannot see; **409** for a `POST` when the state is `NONE`, a `DELETE` while the copy is being made, or a
`keep` without a readable copy.

## POST admin/series/{id}/file-details

Writes the details of every book of the series into its file, as above, in the background (**202**; **404** for a series the user
cannot see). The task survives a restart; its progress shows on the library's card (`FILE_DETAILS`).

## GET series/{seriesId}/book-rows

Every book of a series as compact rows, for a fast series screen: the books and the order of `GET series/{id}/books`
(default sort `metadata.numberSort`, then id; deleted books included, superseded books and ignored files left out, as there),
without the metadata details. For 250 books with ComicInfo the Komga list is about 550 KB of JSON, these rows about 55 KB; the
browser client parses them about ten times faster (WebAssembly parses JSON slowly: the Komga list of a long series took most
of the time its page needed to show).

```http
GET /api/stripwolf/v1/series/0SFXV9A0B1C2D/book-rows
X-API-Key: 4f0c...
```
```json
{
  "seriesId": "0SFXV9A0B1C2D",
  "books": [
    { "id": "0SFXV9B3C4D5E", "number": "1", "numberSort": 1, "title": "The Beginning", "pages": 24, "mediaStatus": "READY", "releaseDate": "2020-03-15", "readPage": 24, "completed": true, "deleted": false, "coverETag": "0SFXV9Q7W1E2S" },
    { "id": "0SFXV9B3C4D5F", "number": "2", "numberSort": 2, "title": "The Middle", "pages": 22, "mediaStatus": "READY", "releaseDate": null, "readPage": null, "completed": false, "deleted": false, "coverETag": "0SFXV9Q7W1E2T" }
  ]
}
```

- `number`, `numberSort`, `title`, `releaseDate` are the book's `metadata` fields, `pages` and `mediaStatus` its `media.pagesCount`
  and `media.status`, `deleted` its `deleted`.
- `readPage` and `completed` are the caller's `readProgress.page` and `readProgress.completed`; `readPage` is null (and
  `completed` false) without read progress.
- `coverETag` is the id of the book's selected thumbnail (null before the first cover exists), the ETag that
  `GET /api/stripwolf/v1/books/{id}/thumbnail` sends (with quotes there) and that `POST thumbnails` compares.
- 404 when the series does not exist or the caller cannot see it.

## List rows

The lists of series and books that a client shows as cards, in compact form. Feature: `listRows`. Each answers with the items of the list
beside it, in the same order and for the same parameters and body (paging, `sort`, `library_id`, `unpaged`, the search), and has the same
status codes:

| Rows | The items of |
|---|---|
| `POST books/list/rows` | `POST books/list` |
| `GET books/new/rows`, `GET books/keep-reading/rows`, `GET books/ondeck/rows` | `GET books/new`, `/keep-reading`, `/ondeck` |
| `GET readlists/{id}/books/rows` | `GET readlists/{id}/books` |
| `POST series/list/rows` | `POST series/list` |
| `GET series/new/rows`, `GET series/updated/rows` | `GET series/new`, `/updated` |
| `GET collections/{id}/series/rows` | `GET collections/{id}/series` |
| `GET shelves/{id}/series/rows` | `GET shelves/{id}/series` |
| `GET want-to-read/rows` | `GET want-to-read` |

```http
POST /api/stripwolf/v1/books/list/rows?page=0&size=60&sort=createdDate,desc
X-API-Key: 4f0c...
```
```json
{
  "rows": [
    { "id": "0SFXV9B3C4D5E", "seriesId": "0SFXV9A0B1C2D", "seriesTitle": "Alpha Saga", "number": "1", "title": "The Beginning", "pages": 24, "readPage": 24, "completed": true, "coverETag": "0SFXV9Q7W1E2S" }
  ],
  "hasMore": true,
  "total": 63090
}
```

- `hasMore` tells whether another page follows. `total` is the number of items on all pages. With `total=false` it is null: counting
  reads every item the search finds, so a list that loads more as it scrolls asks for the total with its first page only. (The short
  lists of one user, `keep-reading`, `ondeck` and `want-to-read`, always have it.)
- A book's row has the fields of `GET series/{id}/book-rows` a card shows, plus `seriesId` and `seriesTitle`.
- A series' row has `id`, `title`, `titleSort`, `books`, `read`, `inProgress` (the last two are the caller's counters),
  `lastModified`, `coverETag`, `oneshot`. `coverETag` is the id of the thumbnail the series shows (null before the first cover
  exists): the ETag that `GET series/{id}/thumbnail` sends (with quotes there) and that `POST thumbnails` compares.
- A row of `want-to-read` is `{ "book": {...}, "series": null, "added": "..." }` with either a book's or a series' row.

## GET books/{id}/overview

What a book screen shows, in one answer instead of one request for each part (the browser's book page asked up to 14 times, partly
one after another). The parts are the answers of their own endpoints, which stay for a client that needs just one.

```http
GET /api/stripwolf/v1/books/0SFXV9B3C4D5E/overview
X-API-Key: 4f0c...
```
```json
{
  "book": { "id": "0SFXV9B3C4D5E", "seriesId": "0SFXV9A0B1C2D", "metadata": { ... }, ... },
  "seriesMetadata": { "title": "Alpha Saga", "readingDirection": "LEFT_TO_RIGHT", "publisher": "...", ... },
  "previousId": null,
  "nextId": "0SFXV9B3C4D5F",
  "readLists": [ { "id": "0SFXVB1C2D3E4", "name": "Summer" } ],
  "bookmarks": [ { "page": 7, "note": "the storm", "created": "...", "lastModified": "..." } ],
  "marks": [ { "mark": "wantToRead", "seriesId": null, "bookId": "0SFXV9B3C4D5E", ... } ],
  "cover": { "page": 1, "mode": "AUTOMATIC", "crop": null, "automaticCrop": null },
  "conversion": null,
  "file": null,
  "supersedesTitle": null,
  "supersededByTitle": null
}
```

- `book` is `GET books/{id}`, `seriesMetadata` the `metadata` of `GET series/{id}`, `bookmarks` `GET books/{id}/bookmarks`.
- `previousId` and `nextId` are the neighbours in the series (null at the ends); with `?readlist_id=` those in that read list.
- `marks` are the caller's marks on this book and on its series (see "Want to read and set aside").
- `cover` is `GET books/{id}/cover` (null for a book without pages), `conversion` is `GET books/{id}/conversion` (null for a book that
  is not converted, such as a CBZ).
- `file` is `GET books/{id}/file-state` for a caller with the `UPLOAD` role, else null; `supersedesTitle` and `supersededByTitle` are the
  titles of the books its `supersedes` and `supersededBy` name.
- Never cached (`Cache-Control: no-store`). 404 when the book does not exist or the caller cannot see it.

### GET admin/books/{id}/overview

What the same screen shows only to admins: `{ "isbnLookup", "barcode", "ocr", "fileDetails" }`, the answers of `GET books/{id}/isbn-lookup`,
`GET admin/books/{id}/barcode`, `GET admin/books/{id}/ocr` and `GET admin/books/{id}/file-details`, each null when there is none. It is a
request of its own because it reads the book's file, which can take a moment on a sleeping disk: show the book first.

## Covers

Feature `covers` in `capabilities`. Reading is open to everyone who sees the book or series; changing needs an admin. Posters
(uploads, local artwork) stay with the Komga thumbnail endpoints (`GET/POST books/{id}/thumbnails`, `PUT .../selected`, also for
series); these endpoints choose what the generated cover is made from. Design: `docs/architecture.md`, "Covers".

### GET books/{id}/cover, PUT books/{id}/cover

```json
{ "page": 1, "mode": "AUTOMATIC", "crop": { "left": 0.543, "top": 0, "width": 0.457, "height": 1 }, "automaticCrop": { "left": 0.543, "top": 0, "width": 0.457, "height": 1 } }
```

- `page`: the cover page (1-based; the first page typed `FrontCover`, else the first page readers do not skip).
- `mode`: `AUTOMATIC` (a wrap-around scan shows its front cover, any other page all of it), `WHOLE_PAGE` or `CROP` (a person chose).
- `crop`: the part of the page the cover is made from now, as fractions of the page as shown (EXIF orientation applied); null: the
  whole page. Also set in `AUTOMATIC` mode when the server crops.
- `automaticCrop`: what `AUTOMATIC` would give for `?page=n` (default: the cover page), so a client can show it before choosing that page.
  404 for a page the book does not have.

`PUT` (admins) takes `{ "page": 3, "mode": "CROP", "crop": { "left": 0, "top": 0, "width": 0.5, "height": 1 } }` (`crop` only with
`CROP`: inside the page, at least 5 % wide and high, else 400) and answers the new state. The page becomes the front cover (page
type `FrontCover`, as `PUT books/{id}/pages/{number}/type`; other pages lose it), the cover is made again and selected (uploaded
posters stay offered). 404 for a book the caller cannot see or a page it does not have, 409 when the file or page cannot be read.

### GET series/{id}/cover, PUT series/{id}/cover

`{ "bookId": "0SFXV9B3C4D5F" }`: the book whose cover the series shows, chosen by a person; null when none. `PUT` (admins) with one
of the series' live books (else 400) shows that book's cover and unselects the series' own posters (they stay offered); with
`null` it goes back to the automatic choice: uploaded posters are unselected, an image next to the files (`cover.jpg`) shows if there
is one, else the book the library's `seriesCover` setting picks. Selecting or uploading a series poster drops the chosen book.
404 for a series the caller cannot see.

### POST covers/automatic

`{ "bookIds": ["0SFXZ4M8W2K7T"], "seriesIds": ["0SFXV9A0B1C2D"] }` (admins, 1 to 1000 ids together, else 400): the covers of the
books and of every book of the series go back to `AUTOMATIC` on their cover page, as `PUT books/{id}/cover` with that mode (the
generated cover is made again and selected; uploaded posters stay offered). Books and series the caller cannot see are skipped. The
covers are made in the background, at once (a task per library beside the background work, not kept over a restart); the answer is
`202` with `{ "books": 42 }`, the number of books queued. The browser's multi-select offers it as "Automatic cover".

## POST thumbnails

Several covers in one response. Request (JSON, at most 100 items, otherwise 400):

```http
POST /api/stripwolf/v1/thumbnails
X-API-Key: 4f0c...
Content-Type: application/json

{"items":[
  {"kind":"series","id":"0SFXV9A0B1C2D"},
  {"kind":"book","id":"0SFXZ4M8W2K7T","etag":"0SFXZ5K2J3H4G"},
  {"kind":"series","id":"0SFY0000NOPE0"}
]}
```

- `kind` is `series` (the cover the series shows) or `book`. `id` is the entity id (letters and digits). `etag` is optional: the
  cover id the client already has (`coverETag`, or an ETag header with or without quotes).

Response: **200**, `Content-Type: application/vnd.stripwolf.thumbnails`, `Cache-Control: no-store`, streamed. Framing:

```text
response := magic record*            (exactly one record per request item, in request order)
magic    := "SWT1"                   (4 ASCII bytes: format version 1)
record   := status kind id etag mediaType length bytes
status   := u8                       0 = ok (bytes follow), 1 = unchanged (your etag is current), 2 = missing
kind     := str                      the request's kind ("series" or "book")
id       := str                      the request's id
etag     := str                      the cover's current ETag (ok, unchanged); empty when missing
mediaType:= str                      e.g. "image/jpeg" (ok); empty otherwise
length   := u32 big-endian           number of image bytes (0 unless ok)
bytes    := length bytes             the image file, unchanged
str      := u8 n, then n ASCII bytes
```

Generated covers are JPEGs that fit 300 × 300 pixels (Komga's default size; the server's `ThumbnailWidth`/`ThumbnailHeight`); a
selected uploaded poster comes as it was uploaded (at most `thumbnailUploadMaxBytes`). A changed cover size applies to covers
generated from then on, so covers of different sizes and aspect ratios coexist: a client must not assume any dimensions.

`missing` covers unknown ids, ids the caller cannot see and entities without a cover yet; the client cannot tell them apart
(on purpose). There is no trailer: the response ends after the last record. A reader must read records until it has as many as it
sent items; a shorter stream means the connection broke (retry the missing ones).

Example: the request above with the first cover a 3 120-byte JPEG, the second unchanged, the third missing:

```text
53 57 54 31                                  "SWT1"
00                                           status ok
06 73 65 72 69 65 73                         "series"
0d 30 53 46 58 56 39 41 30 42 31 43 32 44    "0SFXV9A0B1C2D"
0d 30 53 46 58 56 39 51 37 57 31 45 32 52    etag "0SFXV9Q7W1E2R"
0a 69 6d 61 67 65 2f 6a 70 65 67             "image/jpeg"
00 00 0c 30                                  length 3120
ff d8 ff e0 ... (3120 bytes)
01                                           status unchanged
04 62 6f 6f 6b                               "book"
0d 30 53 46 58 5a 34 4d 38 57 32 4b 37 54    "0SFXZ4M8W2K7T"
0d 30 53 46 58 5a 35 4b 32 4a 33 48 34 47    etag "0SFXZ5K2J3H4G"
00                                           media type ""
00 00 00 00                                  length 0
02                                           status missing
06 73 65 72 69 65 73                         "series"
0d 30 53 46 59 30 30 30 30 4e 4f 50 45 30    "0SFY0000NOPE0"
00 00                                        etag "", media type ""
00 00 00 00                                  length 0
```

Parsing sketch (C#):

```csharp
var magic = await ReadExactly(stream, 4);           // "SWT1"
for (var i = 0; i < items.Count; i++)
{
    var status = (await ReadExactly(stream, 1))[0];
    string Str() { var n = ReadExactly(stream, 1)[0]; return Encoding.ASCII.GetString(ReadExactly(stream, n)); }
    var kind = Str(); var id = Str(); var etag = Str(); var mediaType = Str();
    var length = BinaryPrimitives.ReadUInt32BigEndian(ReadExactly(stream, 4));
    var bytes = length > 0 ? ReadExactly(stream, (int)length) : [];
}
```

Errors (whole request): 400 for more than 100 items, an unknown `kind`, an id that is not letters and digits, or a malformed body.

## PUT read-progress

A batch of progress changes made offline, each resolved with **last writer wins** on the time the client made it.

```http
PUT /api/stripwolf/v1/read-progress
X-API-Key: 4f0c...
Content-Type: application/json

{"items":[
  {"bookId":"0SFXZ4M8W2K7T","page":12,"timestamp":"2026-12-10T08:15:30.250Z","deviceId":"tablet-1","deviceName":"Tablet"},
  {"bookId":"0SFXZ9Q8R7S6T","completed":true,"timestamp":"2026-12-10T08:20:00Z"},
  {"bookId":"0SFY0A1B2C3D4","deleted":true,"timestamp":"2026-12-10T08:21:00Z"}
]}
```

- One of `page` (1-based), `completed: true` (the last page) or `deleted: true` (mark unread) per item, like Komga's
  `PATCH books/{id}/read-progress`. Reaching the last page completes the book, as in Komga.
- `timestamp` (required) is when the change was made on the device. It wins only when it is newer than (or equal to) the stored
  progress's last modification, so an old offline change never overwrites newer reading on another device. Timestamps in the future
  are treated as "now" (a fast device clock must not win every later conflict).
- `deviceId` and `deviceName` are optional and returned in `ReadProgressDto`.
- At most 1000 items (400 otherwise). Items are applied in order in one transaction.

Response **200**, one result per item in request order:

```json
{"results":[
  {"bookId":"0SFXZ4M8W2K7T","status":"applied","current":{"page":12,"completed":false,"readDate":"2026-12-10T08:15:30Z","created":"2026-12-09T19:02:11Z","lastModified":"2026-12-10T08:15:30Z","deviceId":"tablet-1","deviceName":"Tablet"}},
  {"bookId":"0SFXZ9Q8R7S6T","status":"stale","current":{"page":40,"completed":true,"readDate":"2026-12-10T09:00:00Z","created":"...","lastModified":"2026-12-10T09:00:00Z","deviceId":"phone","deviceName":"Phone"}},
  {"bookId":"0SFY0A1B2C3D4","status":"applied","current":null}
]}
```

| `status` | Meaning | `current` |
|---|---|---|
| `applied` | the change was stored | the state after it (null when unread) |
| `stale` | the server has a newer change | the winning state: adopt it locally |
| `notFound` | no such book for this user | null |
| `invalid` | page out of range or neither page nor completed | the stored state (may be null) |

The changes also appear in `GET sync` (as `readProgress` and updated series counters) for the user's other devices.

## Page bookmarks

A user's own bookmarks on pages, each with an optional note. Nobody else sees them, admins included. The bookmarks inside a file
(ComicInfo) are something else: they are the `bookmark` of a page in `GET books/{id}/pages`.

| Endpoint | |
|---|---|
| `GET /api/stripwolf/v1/books/{id}/bookmarks` | the caller's bookmarks in a book, in page order |
| `PUT /api/stripwolf/v1/books/{id}/bookmarks/{page}` | sets a bookmark or changes its note: `{"note": "the storm"}`; `{}` keeps the note it has. Answers the bookmark |
| `DELETE /api/stripwolf/v1/books/{id}/bookmarks/{page}` | removes it, **204** (also when there was none) |
| `GET /api/stripwolf/v1/bookmarks?page=&size=` | the books the caller has bookmarks in, the one bookmarked last first: a page of `{"book": BookDto, "bookmarks": [...]}` |
| `PUT /api/stripwolf/v1/bookmarks` | a batch of changes made offline |

A bookmark is `{"page": 7, "note": "the storm", "created": "...", "lastModified": "..."}`: `page` is 1-based, `note` has at most 500
characters and is `""` without one, the times have milliseconds. A page the book does not have is **400**, a book the caller does
not see **404**. When a file replaces a book ("Uploads"), the bookmarks on pages the new file has move along.

```http
PUT /api/stripwolf/v1/bookmarks
{"items":[
  {"bookId":"0SFXZ4M8W2K7T","page":7,"note":"the storm","timestamp":"2026-12-10T08:12:00.250Z"},
  {"bookId":"0SFXZ4M8W2K7T","page":3,"deleted":true,"timestamp":"2026-12-10T08:13:00Z"}
]}
```
```json
{"results":[
  {"bookId":"0SFXZ4M8W2K7T","page":7,"status":"applied","current":{"page":7,"note":"the storm","created":"2026-12-10T08:12:00.25+00:00","lastModified":"2026-12-10T08:12:00.25+00:00"}},
  {"bookId":"0SFXZ4M8W2K7T","page":3,"status":"applied","current":null}
]}
```

The batch works like `PUT read-progress` (at most 1000 items, the same `status` values, the newest change of a page wins, future
timestamps count as now). The server remembers removals too, so an older bookmark another device made offline does not come back:
it is `stale` with `current: null`. An absent `note` keeps the note.

## Want to read and set aside

Two marks of a user's own. `wantToRead` on a book or a series: what they still want to read. `setAside` on a series: they do not go on
with it now, so it stays out of `GET books/keep-reading` and this API's `GET books/ondeck`. Nobody else sees them, admins included, and the
Komga API knows nothing of them (its `ondeck` stays Komga's). Feature: `readingMarks`.

| Endpoint | |
|---|---|
| `GET /api/stripwolf/v1/reading-marks` | the caller's marks: a list of `{"mark": "wantToRead", "seriesId": null, "bookId": "...", "created": "..."}` |
| `PUT /api/stripwolf/v1/reading-marks` | sets and takes away marks, one or a batch made offline |
| `GET /api/stripwolf/v1/want-to-read?library_id=&page=&size=` | the books and series the caller wants to read, the one marked last first: a page of `{"book": BookDto or null, "series": SeriesDto or null, "added": "..."}` |
| `GET /api/stripwolf/v1/books/keep-reading?library_id=&page=&size=` | the books in progress, the one read last first, without the series set aside |

Reading ends a mark by itself, nobody has to clean up:

- a book leaves "want to read" when it is read to the end after it was marked; marking a finished book means reading it again
- a series leaves it when all its books are read; it is back when a new book arrives or one is marked unread
- a series is no longer set aside once the caller reads in it again

```http
PUT /api/stripwolf/v1/reading-marks
{"items":[
  {"mark":"wantToRead","set":true,"bookId":"0SFXZ4M8W2K7T"},
  {"mark":"setAside","set":true,"seriesId":"0SFXZ9Q8R7S6T","timestamp":"2026-12-28T21:12:00Z"}
]}
```
```json
{"results":["applied","stale"]}
```

At most 500 items, each with exactly one of `seriesId` and `bookId` (`setAside` only with a series; otherwise 400). The newest change
of a mark wins, removals included; `timestamp` is for changes made offline (absent or in the future: now). `stale`: the server has a
newer change; `notFound`: no such book or series for this user. Marks are not part of `GET sync`: a client reads `GET reading-marks`
after sending its own changes.

## Reading history

What the caller read and when. Feature: `readingHistory`.

| Endpoint | |
|---|---|
| `GET /api/stripwolf/v1/reading-history?page=&size=` | a page of entries, newest first |
| `DELETE /api/stripwolf/v1/reading-history/{id}` | removes one, **204**; **404** when the caller has no such entry |
| `DELETE /api/stripwolf/v1/reading-history` | removes all of the caller's |

An entry is `{"id", "book": BookDto, "started", "ended", "fromPage", "toPage", "completed"}`. The server writes it from the reading
progress it gets, from any client: progress in the same book within 3 hours belongs to the same entry, after that a new one begins.
Marking books or series as read by hand is no reading and leaves no entry. Removing entries changes no reading progress.
Reading from before the server had a history is not in it.

## Bulk actions

What the browser's selection mode (`docs/client.md`, "Selecting many") sends: one request for many series or books instead of one
request each. Every request takes 1 to 1000 ids (400 otherwise); larger selections are sent in parts. Ids the caller cannot see
are skipped, never an error. Books are marked read or unread with `PUT read-progress` above (`completed: true` or `deleted: true`
per book); collections, read lists and shelves already take lists (`PATCH collections/{id}`, `PATCH readlists/{id}`,
`POST admin/shelves/{id}/series`).

### PUT series/read-progress

```http
PUT /api/stripwolf/v1/series/read-progress
{"seriesIds":["0SFXZ4M8W2K7T","0SFXZ9Q8R7S6T"],"completed":true}
```

Marks every book of each series read (`completed: true`) or unread (`false`) for the caller, in one transaction; as Komga's
`POST`/`DELETE series/{id}/read-progress` per series. Response **204**.

### POST series/metadata/bulk (admin)

```http
POST /api/stripwolf/v1/series/metadata/bulk
{"seriesIds":["0SFXZ4M8W2K7T","0SFXZ9Q8R7S6T"],"addTags":["franco-belgian"],"removeTags":["todo"],"addSharingLabels":["kids"],"status":"ENDED"}
```

- `addTags`/`removeTags`, `addGenres`/`removeGenres`, `addSharingLabels`/`removeSharingLabels`: add or take away single values;
  every other value of the series stays. Values are trimmed and lower case, as Komga stores them.
- `status`, `publisher`, `language`, `ageRating` (0 or more), `readingDirection`: set on every series. Null or absent: unchanged.
- Every field that changes on a series is locked, as an edit in the metadata editor locks it, so a rescan keeps it.

Response **200** `{"changed":2,"unchanged":0,"notFound":0}`: series changed, series that already had every value, ids not found.

### POST books/metadata/bulk (admin)

```http
POST /api/stripwolf/v1/books/metadata/bulk
{"bookIds":["0SFY0A1B2C3D4"],"addTags":["signed"],"addAuthors":[{"name":"Hergé","role":"writer"}],"removeAuthors":[{"name":"Unknown","role":"writer"}],"numberShift":1}
```

- `addTags`/`removeTags` and `addAuthors`/`removeAuthors` (name and role, compared without case) add or take away single values.
- `numberShift` moves each book's `number` and `numberSort` by the same amount (between -100000 and 100000): `"3"` becomes `"4"`,
  `"1.5"` becomes `"2.5"`; a number that is not a plain number (`"3a"`) keeps its text and only its sort number moves.
- Changed fields are locked. The series' aggregated book metadata (authors, tags) is refreshed once per series.

Response **200**, as for series.

## Uploads

Upload, replace and delete book files. Only **writable** libraries are ever written to (`LibraryDto.writable`, set by an admin);
the server never creates, changes or deletes anything under a read-only library root. Everything here needs the `UPLOAD` role
(admins have it implicitly), except `GET books/{id}/file-state`; an upload that replaces a book (`replacesBookId`) needs the
`BOOK_REPLACE` role too (admins have it implicitly, nobody else by default; see "Replacing a file"). Endpoint summary:

| Request | Answer |
|---|---|
| `POST uploads` (JSON `UploadCreateDto`) | **201** `UploadSessionDto`, `Location`, `Upload-Offset: 0` |
| `PATCH uploads/{id}?offset=N` (`application/octet-stream` chunk) | **200** `UploadSessionDto`, `Upload-Offset` |
| `GET` or `HEAD uploads/{id}` | **200** `UploadSessionDto`, `Upload-Offset` |
| `DELETE uploads/{id}` | **204**; the received bytes are deleted |
| `POST uploads/{id}/complete` | **201** `BookDto`: always a new book, a replacement too |
| `POST uploads/{id}/complete?background=true` | **202** `UploadSessionDto` with `state` `CHECKING`; `GET uploads/{id}` tells how it ended |
| `POST uploads/check` (JSON `UploadCheckDto`) | **200** `UploadCheckResultDto`: the books the caller sees that the file would duplicate |
| `POST libraries/{id}/books` (`multipart/form-data`) | the same as `complete`, in one request |
| `GET libraries/{id}/folders` | **200** `{"libraryId": "...", "folders": ["Series A", ...]}`: series folders, for autocompletion |
| `GET books/{id}/file-state` | **200** `BookFileStateDto`: where the file lives and what the caller may do |
| `DELETE books/{id}` | **204**: file, book and (now empty) series folder are deleted |

A session belongs to the user who created it; other users (admins included) get 404 for it, as for a session that does not exist.
Sessions are kept in the database and survive a server restart; one without a new chunk for `UploadIdleHours` (24 h) expires
and its bytes are deleted (also on startup and every 10 minutes). `UploadSessionsPerUser` (3) and `UploadSessionsTotal` (20)
limit open sessions (**429**).

### Checking for duplicates before an upload

A client that does not want to upload a comic the server has already asks first, before it sends any bytes. Nothing is stored
or refused here: the client decides (the StripWolf app shows what it found and uploads only when the user says "Upload anyway").

```http
POST /api/stripwolf/v1/uploads/check
Content-Type: application/json

{"xxh128": "5e1b4c0a3f2d9e8b7c6a5f4e3d2c1b0a", "isbn": "978-3-16-148410-0", "gtin": null}
```
```http
HTTP/1.1 200 OK
Cache-Control: no-store

{"duplicates": [{"reasons": ["FILE", "ISBN"], "book": {"id": "0SG4XXGXSPHTY", "seriesTitle": "Moonlit Blade", "name": "Moonlit Blade 007", ...}}]}
```

- `xxh128`: XXH3-128 of the whole file (32 hex characters, as in `POST uploads`); `FILE` matches books known by that hash. Only
  books of libraries that hash files (`hashFiles`, on by default) and that were hashed already have one: a book added a moment
  ago may still be missing. Besides its `fileHash` a book is known by every version its file had and every download of it: the file
  as it was uploaded (placement `AUTO` may convert it or fill in its ComicInfo.xml), the original a CBZ took the place of, the CBZ
  a smaller copy took the place of (`docs/data-layer.md`, "Checksums of a book").
- `isbn`: an ISBN-10 or ISBN-13 (hyphens and spaces allowed), e.g. the ComicInfo.xml `GTIN`; `ISBN` matches books with that ISBN,
  wherever it came from (ComicInfo.xml, EPUB metadata, barcode, OCR, an edit).
- `gtin`: another barcode number (EAN-13, UPC-A, EAN-8, with an add-on); `GTIN` matches by the same rules as the duplicates
  (`GET admin/duplicates`: periodical codes without an issue add-on never match). An ISBN in `gtin` counts as `isbn`.

Every field is optional; a value that is not valid is ignored (an empty answer, not 400). `duplicates` lists each book once with
all its reasons, identical files first, then ISBN, then barcode, at most 50; only books the caller sees, not in the trash and not
hidden by a replacement. `book` is the `BookDto` of `GET books/{id}`. Needs the `UPLOAD` role (**403**).

### Resumable upload

1. Start a session with the whole file's size. `xxh128` (32 hex characters) is optional; when given, the stored file must match it.

   ```http
   POST /api/stripwolf/v1/uploads
   Content-Type: application/json

   {"libraryId": "0SG4XH6QNT3RJ", "series": "Moonlit Blade", "fileName": "Moonlit Blade 007.cbz", "size": 31647068}
   ```
   ```http
   HTTP/1.1 201 Created
   Location: /api/stripwolf/v1/uploads/0SG4XXGKMF6FR
   Upload-Offset: 0

   {"id": "0SG4XXGKMF6FR", "libraryId": "0SG4XH6QNT3RJ", "series": "Moonlit Blade", "fileName": "Moonlit Blade 007",
    "size": 31647068, "offset": 0, "chunkSize": 8388608, "expires": "2026-12-11T16:52:10Z", "replacesBookId": null,
    "placement": "SERIES"}
   ```

   `series` and `fileName` come back sanitized (see "Names" below); `fileName` loses its extension, which the server takes from
   the detected content. `placement` says where the book goes; nothing lands directly in the write folder's root:

   - `AUTO` (the default without `series`): the steps of a file of an import folder (`docs/imports.md`) when the file is
     stored: converted to CBZ first when the library converts it (a comic PDF, comic EPUB, solid RAR/7z or ACBF; then only the
     CBZ is stored), then identified by its ComicInfo.xml, EPUB metadata, file name, barcode, imprint-page OCR and the online
     catalogues (as far as the library allows them; barcode and OCR read the CBZ). An existing series it clearly belongs to takes
     it, also when its number is taken or unknown; a new series only when two clues agree. The file is then named after the series
     (`Saga 03 - The Return`, a taken name gets ` (2)`), and a CBZ's ComicInfo.xml gets the series, number, title, ISBN and page
     count where it has none. Otherwise it is a one-shot, as with `ONESHOT`. This can take a while (a conversion, the OCR):
     complete such an upload with `?background=true` (step 4).
   - `SERIES` (the default with `series`): into `series` (an existing series of that folder name is joined, also in a
     sub-folder), with the file's own name. **400** without `series`.
   - `ONESHOT`: into the library's one-shots folder, with the file's own name; a library without one gives each book a folder
     named after it.

   A replacement (`replacesBookId`) ignores `placement`: it goes where its original's series is. Another value is **400**. The
   multipart form of `POST libraries/{id}/books` takes the same `placement` field. The checks that need no bytes run here already: **413** too large, **404** unknown or invisible
   library, **409** read-only or unavailable library, **507** not enough free disk space (`UploadReserveBytes`, 1 GiB, always stays
   free), **429** too many sessions.

2. Send the bytes in order, each chunk at most `chunkSize` bytes, with the offset it starts at:

   ```http
   PATCH /api/stripwolf/v1/uploads/0SG4XXGKMF6FR?offset=0
   Content-Type: application/octet-stream
   Content-Length: 8388608

   <8388608 bytes>
   ```
   ```http
   HTTP/1.1 200 OK
   Upload-Offset: 8388608

   {"id": "0SG4XXGKMF6FR", ..., "offset": 8388608, ...}
   ```

   The bytes are written straight to a temporary file (mode 600, outside every library) and flushed to disk before the answer:
   an acknowledged offset survives a crash. A wrong `offset` answers **409** with the server's `Upload-Offset`; continue from
   there. Another request writing to the same session at the same time: **409**. A chunk larger than `chunkSize`, or more bytes
   than the declared size: **413**. Not `application/octet-stream`: **415**. Disk full: **507**, the bytes before the chunk are kept.
   If the connection drops in the middle of a chunk, the bytes that arrived are kept: ask for the offset and go on.

3. After an interruption, ask where to continue (`HEAD` gives only the header):

   ```http
   HEAD /api/stripwolf/v1/uploads/0SG4XXGKMF6FR

   HTTP/1.1 200 OK
   Upload-Offset: 16777216
   ```

   **404** means the session expired or was cancelled: start a new one.

4. Complete it. The server checks and stores the file and answers with the book:

   ```http
   POST /api/stripwolf/v1/uploads/0SG4XXGKMF6FR/complete

   HTTP/1.1 201 Created
   Location: /api/stripwolf/v1/books/0SG4XXGXSPHTY

   {"id": "0SG4XXGXSPHTY", "seriesId": "...", "libraryId": "0SG4XH6QNT3RJ", "name": "Moonlit Blade 007", ...}
   ```

   The book is analyzed (pages, ComicInfo, cover, hash) in the background right after: `media.status` may still be `UNKNOWN`.
   Answers:

   | Status | Meaning | Session |
   |---|---|---|
   | 201 | stored as a new book | ended |
   | 409 with `Upload-Offset` | incomplete (send the rest) or busy | kept |
   | 409 without `Upload-Offset` | a file with this name already exists in the series (not for a replacement, which takes a free name); the library became read-only; the book to replace was replaced meanwhile | ended |
   | 415 | not a supported book (content sniffed: CBZ, CBR, CB7, CBT, PDF, EPUB, ACBF), or a format the library does not scan | ended |
   | 422 | size or `xxh128` mismatch; damaged archive; encrypted archive; no pages; a decompression bomb (unpacks to far more than its size) | ended |
   | 403 / 404 | the role or the access to the library or the replaced book was lost meanwhile | ended |
   | 429, 5xx | try again later | kept |

   With `?background=true` the server answers at once with **202** and the session in `state` `CHECKING` (after the checks
   that need no work: **404**, **409** with `Upload-Offset` while incomplete), and checks and stores the file in the background.
   `GET uploads/{id}` then answers the session with `state` `CHECKING`, `STORED` (with `bookId`) or `FAILED` (with `error`, the
   message the table above would give), for an hour after it ended. Completing again while it runs answers the same; after
   `FAILED` a kept session (see the table) can be completed again. Sessions that wait for bytes have `state` `UPLOADING`. A
   server restart while checking forgets the background state: the session is `UPLOADING` again and can be completed again. The
   browser client completes `AUTO` uploads this way.

### Direct upload (one request)

For small files and simple clients, `multipart/form-data` with a `file` part and optional `series`, `placement`, `replacesBookId` and `xxh128`
fields. The request body may be up to `maxFileBytes`; `Content-Length` is required (**411**). It is streamed to a temporary file,
never buffered, and then checked and stored exactly like `complete`. At most `UploadSessionsPerUser` direct uploads per user
run at the same time (counted apart from sessions, **429**).

```sh
curl -u me@example.com -H 'X-Requested-With: XMLHttpRequest' \
  -F series='Moonlit Blade' -F 'file=@Moonlit Blade 007.cbz' \
  https://comics.example.com/api/stripwolf/v1/libraries/0SG4XH6QNT3RJ/books
```

### Replacing a file

**Replacing never overwrites or deletes a file: the upload becomes a new book and the original is only hidden.** This holds in
every library, read-only or writable. A replacement is always asked for explicitly with the id of the book it replaces
(`replacesBookId` in `POST uploads`, or the multipart field); a file name never makes an upload a replacement: an upload with the
name of an existing file in the same series folder is refused (**409**), and the same name in another folder or library is simply
another book.

`replacesBookId` needs the `BOOK_REPLACE` role on top of `UPLOAD` (admins always may); without it the answer is **403** with the
message `Replacing a book needs the BOOK_REPLACE role`, before the book is even looked up (an unknown id is 403 too). It is checked
at `POST uploads` and again at `complete` (a session whose role was taken away meanwhile ends with **403**); the multipart upload
checks it once its fields are read, and keeps nothing. The caller must see the book (**404**) and the library it goes to. Who
uploaded the original does not matter: its file is not touched. Then:

- The upload is stored as a new book in the library `libraryId`, in its root when it is writable, else in its write folder
  (`writePath`). Without `libraryId` that is the original's library when it has such a place; otherwise `libraryId` is required
  (**400**). The folder is `series`, by default the
  original's series folder name (so a replacement in the original's own library lands in the original's series). When the file
  name is taken there (for instance by the original itself), the new file gets a free name: `Issue 1 (2).cbz`, `Issue 1 (3).cbz` ...
- The original **is superseded** (`book.supersedes_book_id` of the new book): hidden from every list, search, read list,
  on-deck, previous/next, the series' book count and `sync` (as a deletion) for every user who can see the replacement, while
  `GET books/{id}` still answers for it. Admins list superseded books with `GET /api/stripwolf/v1/books?superseded=true` (others
  **403**).
- The replacement takes the original's place: its number and sort number (locked, so the new file's ComicInfo or a renumbering
  does not move it; in the same series the books after it keep their numbers), every metadata field a user edited on the original
  (the locked fields: title, summary, release date, ISBN, authors, tags, links), each user's read progress (the page clamped to the
  new page count; "completed" stays completed) and the original's read list memberships at the same position. Not carried over:
  collections (they hold series: a replacement in the original's series is in them already, one in another series is not added),
  a custom book thumbnail, and the series metadata of a replacement in another series.
- A book can be replaced once (**409** `already replaced by {id}: replace that one instead`): replacing a replacement builds a
  chain. A replaced by B, B replaced by C: A and B are hidden, C is listed.
- Deleting the replacement (`DELETE books/{id}`), or the scanner no longer finding its file, brings back the book it replaced
  (C deleted: B is listed again, A stays hidden). When an admin deletes a hidden book in the middle of a chain (B), its replacement
  (C) now replaces the book before it (A), which stays hidden. Deleting is the only way a file is ever removed, and only in a
  writable library. (Not handled: a hidden middle book whose file disappears from disk lets the first book of the chain show
  up again next to the newest one until the file is back or the chain is cleaned up.)

`GET books/{id}/file-state` tells a client what it may offer (`canReplace`: the caller has `BOOK_REPLACE` and `UPLOAD`, and the book
is not already replaced; `canDelete`: the file lies in a writable place (the write folder, or a writable root), and the caller is
an admin or the uploader):

```json
{"bookId": "0SG4XXGXSPHTY", "libraryId": "0SG4XH6QNT3RJ", "writable": true, "canReplace": true, "canDelete": true,
 "uploadedBy": "0SG4XJXH5T6JW", "uploadedDate": "2026-12-10T16:52:10Z", "supersedes": "0SG4XH8C4D1QA", "supersededBy": null,
 "converted": false}
```

`supersedes`/`supersededBy` are only filled when the caller can see the other book. `converted` is true for a book whose
current CBZ the library option `convertToCbz` stored in the library's write folder (see below); it is the same book, not a copy.
`GET books/{id}/file` downloads the book (its stored CBZ when there is one), see "Downloads and renditions".

### Deleting a file

`DELETE /api/stripwolf/v1/books/{id}`: admins, or the user who uploaded the book, for a file in a writable place (the library's
write folder, or its root when that is writable). The file is deleted from disk (with a CBZ the server stored for it), the book
with its read progress and thumbnails from the database, an empty series folder and series too. Other files answer **409**
(Komga's `DELETE /api/v1/books/{id}/file` is not implemented).

### Names

Series and file names are untrusted. The server keeps only the final path component, composes Unicode (NFC, for Latin, Greek and
Cyrillic), removes control, format (e.g. right-to-left override, zero-width), surrogate and private-use characters, collapses
whitespace, replaces `< > : " | ? *` and path separators, trims leading and trailing dots and spaces, prefixes Windows device
names (`CON`, `aux.cbz`, `COM1` ...) with `_`, and limits a name to 150 characters and 200 UTF-8 bytes. A name that is empty
afterwards becomes `Book` (file) or `Uploads` (series). Series folders must be plain folders directly in the library root (a
symbolic link is refused, **409**). Files are written under a hidden temporary name in the target folder and renamed into place,
never overwriting an existing file.

## Downloads and renditions

A book can be downloaded as its own file (the `original` rendition: the PDF, EPUB, CBR, ... the scanner found) and, for PDFs, comic
EPUBs, solid archives and ACBF files, as a CBZ the server makes from it (the `cbz` rendition, see the next section). **The CBZ is
the default whenever the server stored one** (a library conversion, `convertToCbz`): such a book is presented as that CBZ in every
`BookDto`, in both APIs and in `sync`, so a client that names the downloaded file after `media.mediaType` gets it right:

- `media.mediaType` is `application/zip`, `mediaProfile` `DIVINA`, `solid` `false`; `sizeBytes` and `size` are the CBZ's. `url`,
  `fileHash`, `fileLastModified`, `contentKind` and the pages stay those of the book (the pages are the same).
- `original` (a StripWolf addition after `thumbnailId`, `null` for every other book) describes the book's own file:

  ```json
  "original": {"mediaType": "application/pdf", "sizeBytes": 48211980, "solid": false}
  ```

A CBZ in the conversion cache only (one made on demand or ahead of time) does not change the default: it can be evicted at any time,
so the book stays its own file and the CBZ is asked for explicitly. Search conditions (`mediaProfile`, `fileFormat`, `solid`) match the
book's own file. The Komga API (`GET /api/v1/books/{id}/file`) sends the default download and has no way to ask for another one.

### GET books/{id}/file

`?rendition=`: none sends the default download, `original` the book's own file (with its own media type and file name), `cbz` the
book as CBZ (see `GET books/{id}/file?rendition=cbz` below: a CBZ not made yet answers **202** while it is made). Another value is
**400**. `GET books/{id}/file/{name}` takes the same parameter. Needs `FILE_DOWNLOAD` (**403**). Every answer has `ETag`,
`Last-Modified`, `Range` support and `Content-Disposition` with the file name (`<book name>.cbz` for a CBZ). A stored CBZ that has
gone missing is not sent: the default download is then the book's own file until the next conversion pass makes it again.

A CBZ sent here (the default download of a CBZ book or of a book with a stored CBZ, and `?rendition=cbz`) carries the book's details
in its ComicInfo.xml: what a catalogue found or a person edited after the file was made is written into the sent copy, see
`docs/comicinfo.md`, "ComicInfo.xml in downloads". The file on disk is not changed, so such a download can be a few kilobytes larger
than `sizeBytes`, and its `ETag` and `Last-Modified` change with the details. `?rendition=original` and the Komga API send the
file byte for byte.

### GET books/{id}/renditions

The ways to download a book, the default first (`Cache-Control: no-store`; nothing is converted or read):

```json
{"bookId": "0SG4XXGXSPHTY", "renditions": [
  {"rendition": "cbz", "mediaType": "application/zip", "fileName": "Saga 1.cbz", "sizeBytes": 51234816, "state": "ready", "default": true,
   "url": "api/stripwolf/v1/books/0SG4XXGXSPHTY/file?rendition=cbz"},
  {"rendition": "original", "mediaType": "application/pdf", "fileName": "Saga 1.pdf", "sizeBytes": 48211980, "state": "ready", "default": false,
   "url": "api/stripwolf/v1/books/0SG4XXGXSPHTY/file?rendition=original"}]}
```

A CBZ book, a text EPUB and a non-solid CBR/CB7/CBT have only `original` (the last one also `cbz` once its library stored one, `convertArchives`). For a book that can be converted, `cbz` is listed with
the conversion's `state` (`none`, `queued`, `running`, `ready` or `failed`, see `GET books/{id}/conversion`); `sizeBytes` is `null`
until it is `ready`. `url` is relative to the server's base address. Hidden books are **404** like every book request.

## CBZ from PDF and EPUB (and solid archives)

The server reads PDFs (with PDFium) and EPUBs itself. At scan time it classifies each one without rendering it, in
`media.contentKind` of `BookDto` (a StripWolf addition; `null` for comic archives):

| Book | `media.status` | `contentKind` | Pages |
|---|---|---|---|
| PDF of page-sized images (scans, comics) | READY | `COMIC` | `GET books/{id}/pages/{n}`: the page's own JPEG, byte for byte, when the page is exactly one JPEG; else rendered |
| PDF of text | READY | `TEXT` | rendered page images (readable, but a text reader is better) |
| other PDF | READY | `UNKNOWN` | rendered |
| fixed-layout EPUB, or one image per spine document | READY | `COMIC` | the images in spine order, as stored |
| reflowable text EPUB | UNSUPPORTED | `TEXT` | none: download only (never converted) |

`mediaProfile` stays Komga's `PDF`/`EPUB`. `GET books/{id}/pages` lists the pages; for a PDF the `width`/`height` are the
page box scaled to the server's render size (a passed-through JPEG has the same aspect, possibly another size), `fileName` is `""`.
A book with a CBZ that a library conversion stored is presented and downloaded as that CBZ, every other book as its own file (see
"Downloads and renditions").

**Solid archives.** In a solid RAR (CBR, RAR4 or RAR5) or 7z archive (CB7; 7-Zip makes archives solid by default) all files are
compressed as one stream, so reading page *n* decompresses every page before it: slow and CPU-heavy on a NAS, worse the later the
page. The analysis detects them from the archive header and sets `media.solid` (a StripWolf addition of `BookDto`, after
`contentKind`; `false` for every other book). Such books are READY comic archives as before (`mediaProfile` `DIVINA`) and are
**converted to CBZ** through the same pipeline as PDFs and EPUBs: in one sequential pass over the archive (never random access), the
page images are copied byte for byte in page order as `0001.jpg` … (stored, not deflated), followed by the archive's own
`ComicInfo.xml` unchanged (one made from the book's metadata when it has none, like for PDFs) and its other small text metadata
files (`.xml .txt .nfo .json .acbf`, at most 1 MiB each, under their sanitized file name; no folders, no junk such as `__MACOSX` or
`Thumbs.db`). Pages are byte-identical, so their media types, sizes, ETags and the ComicInfo page indices stay the same. The
conversion is bounded like the analysis (entry count, 200 MB per entry) and in total by 20 times the file size plus 64 MiB; a
damaged archive fails with the reason (see "Conversions") and keeps being read from the original. Encrypted archives are
`UNSUPPORTED` already at analysis and are never converted. Until the CBZ exists, pages come from the solid archive as before; once
it is in the conversion cache, `GET books/{id}/pages/{n}` (and page thumbnails, in both APIs) read the page from the CBZ. Reading a page of
a not yet converted solid archive queues its conversion (like opening a PDF), unless the library's `convertSolidArchives` is off.
The library field `convertSolidArchives` (StripWolf addition, default `true`) decides whether solid archives are converted after
scans at all; explicit requests (`?rendition=cbz`, `POST .../conversion`, "convert now") convert them regardless.

### GET books/{id}/file?rendition=cbz

`?format=cbz` is the older name and does the same. The book as a CBZ: page images in order, stored uncompressed (`0001.jpg` …), plus a `ComicInfo.xml` made from the book's metadata
(for PDFs: the PDF's title, author, subject and keywords where the book has none, and the outline as page `Bookmark`s; for solid
archives the archive's own one, see above). Needs `FILE_DOWNLOAD` (**403**).

- **200** `application/zip`, `Content-Disposition: attachment; filename="<book name>.cbz"`, with `ETag`, `Last-Modified` and
  `Range` support. A CBZ book is sent as it is. A PDF, comic EPUB or solid archive sends the CBZ a library conversion stored for
  it (see below), else the one in the conversion cache.
- **202** while the CBZ is being made (the request starts the conversion or moves it to the front), with `Retry-After: 2`,
  `Location: /api/stripwolf/v1/books/{id}/conversion`, `Cache-Control: no-store` and the state:

  ```json
  {"bookId": "0SG4XXGXSPHTY", "state": "running", "pagesDone": 37, "pagesTotal": 120, "size": null, "error": null}
  ```
- **409** for a book that cannot be converted (a text EPUB, a non-solid CBR/CB7/CBT without a stored CBZ, an unreadable book), **422** when the conversion failed (the message
  says why; asking again retries), **503** when too many conversions are waiting, **400** for another `format` or `rendition`.

### GET / POST books/{id}/conversion

`GET` answers the state above (always 200, `Cache-Control: no-store`): `state` is `none`, `queued`, `running`, `ready` (`size` is
the CBZ's size in bytes), `failed` (`error`) or `unsupported`. `POST` (needs `FILE_DOWNLOAD`) starts the conversion and answers
**202** with the state, or **200** when the CBZ is ready; **409** when the book cannot be converted.

Conversions run in the background, one at a time; a reader turning pages always goes first. Opening a PDF (or a solid archive) in a
reader starts its conversion too, so the CBZ is often ready by the time someone asks. Converted files live in a bounded cache on the server
(`ConvertedCacheMaxBytes`, least recently used go first); a changed source file is converted again.

### For the StripWolf app

The app currently converts PDFs to CBZ on the device. Against this server (feature `cbzConversion`) it can let the server do it:

1. `GET /api/stripwolf/v1/books/{id}` and look at `media`: `READY` with `mediaProfile` `PDF` or `EPUB` can be read page by page with
   `GET /api/stripwolf/v1/books/{id}/pages/{n}` like any comic, with no conversion at all. `UNSUPPORTED` with `contentKind` `TEXT` is a text
   book: offer the original download (`GET /api/stripwolf/v1/books/{id}/file`) and hand it to an EPUB reader.
2. A book with `original` set already is a CBZ to the app (`media.mediaType` `application/zip`): `GET .../file` sends it. For an
   offline copy of any other PDF, EPUB or solid archive, request `GET /api/stripwolf/v1/books/{id}/file?rendition=cbz`. On **202** wait `Retry-After` seconds
   (or poll `GET .../conversion` to show `pagesDone`/`pagesTotal`) and request it again; on **200** store the CBZ like any other.
   The result is a plain CBZ with a ComicInfo.xml, so the app's existing CBZ code reads it; no PDF code is needed on the device.
3. Keep the device conversion as the fallback for servers without the feature (Komga, an older StripWolf Server).

### Library conversions (`convertToCbz`)

Komga's library field `convertToCbz` (default here: `true` for a new library with a place for the CBZs when the server option
`StripWolf:ConvertOnScan` is on and the creation request does not send the field; else `false`) means here: after each scan, the
server converts the library's READY PDFs, comic EPUBs and solid archives (text PDFs only with the StripWolf field
`convertTextBooks`; text EPUBs never; solid archives unless `convertSolidArchives` is off; other RAR, 7z and TAR archives only with
`convertArchives`, after everything else) in the background, at the lowest
priority, and stores each CBZ **for the same book**:

- The place is the library's write folder, the StripWolf field `writePath` (an absolute folder outside the root and outside every
  other library; the server must be able to write there), or, without one, the root itself when the library is `writable`. The
  CBZ goes to `<place>/.stripwolf-converted/<folder of the original>/<original file name without its extension>.cbz`, or
  `<original file name>.cbz` when another book's CBZ has that name (`Saga 1.epub` beside `Saga 1.pdf`); CBZs older versions stored
  under the longer name are renamed after a scan (`docs/architecture.md`). The dot folder is never scanned
  as books. Creating or updating a library with `convertToCbz` and no such place is **400**, as is a `writePath` inside a library
  or that cannot be written. A `PATCH` checks this only when it sends `convertToCbz`, `writable`, `writePath` or `root`.
- No book is created and nothing is superseded: the book keeps its id, series, metadata, read progress, collections and read
  lists. Its pages, thumbnails and downloads come from the stored CBZ, and its `BookDto` (in both APIs) presents it as that CBZ
  (see "Downloads and renditions"); `GET books/{id}/file?rendition=original` sends the original. `GET books/{id}/file-state` says
  `converted: true`.
- The source's file state (size and modification time) is recorded: rescans never convert a book twice, and a changed source is
  converted again, replacing the earlier CBZ. A source that an upload already supersedes is not converted. A CBZ whose original
  is gone is deleted after the next scan (never while the root or the write folder is missing). A database that lost its
  records takes an existing CBZ that is newer than its source as it is.
- A place that stops working (the write folder missing or not writable, the root made read-only without a write folder) stores
  nothing: the library's books are converted into the conversion cache instead, exactly as for a library without `convertToCbz`
  (ahead of time with `ConvertOnScan`, else on first use), library jobs already queued move there too, the server logs the reason
  once, and `GET admin/conversions` lists the library in `targetProblems` until the place works again.

## Pairing

Connecting the StripWolf app without typing a password or an API key: a signed-in user asks for a one-time pairing, the browser
shows it as a QR code (and a short code to type), and the app redeems it for an ordinary API key of that user. The app side
(handling the link, storing the key) is up to the app; this section is its contract.

### The QR code and the app link

The QR code holds a web link to the server, because camera apps (Android's camera and Google Lens in particular) offer to open
web links but show a `stripwolf:` link only as text:

```
<base url>/pair.html#<code>
```

`pair.html` is a static, public page of the client (`wwwroot/pair.html`, `js/pair.js`). It reads the code from the fragment (so
the code never reaches the server or its logs), removes it from the address bar, and opens the **app link** below at once (iOS
asks "Open in StripWolf?"), with an "Open in StripWolf" button for browsers that need a tap and a pointer to the app's download
page. The base URL in the app link is the address the page was served from, which is the pairing's `baseUrl`. A fragment that is
not a long code shows an error instead. An app with its own scanner may accept this form as well and skip the page.

The app link, which the StripWolf app registers (Android intent filter, `CFBundleURLTypes` on iOS and macOS, the protocol handler on
Windows and Linux):

```
stripwolf://pair?url=<base url>&code=<code>
```

- `url`: the server's base URL, percent-encoded (RFC 3986 `encodeURIComponent` rules), e.g.
  `stripwolf://pair?url=https%3A%2F%2Fcomics.example.org%2Fsw&code=q2Zr8x0...`. Absolute `http` or `https`, no user name or
  password, no query or fragment, no trailing slash, at most 512 characters; it may have a path (a server behind a reverse proxy
  under `/sw`). The app sends every request to `<url>/api/...`.
- `code`: the long code, 43 characters of base64url (`A-Z a-z 0-9 - _`, 256 random bits). It is valid for 5 minutes
  (`StripWolf:PairingMinutes`), works once, and is the only secret in the QR code; the API key itself never appears in it.
- **Manual entry** (no camera): the app asks for the server address (the same `url`, typed) and the **short code** shown next to
  the QR code: 8 characters of `23456789ABCDEFGHJKLMNPQRSTUVWXYZ`, shown as `XXXX-XXXX`. Case, spaces and dashes do not matter
  (`gvk8 y68r` works). It belongs to the same pairing and expires with it.

### POST pairing

Any signed-in user, for their own account, with the password or a browser session (an API key gets 403, `docs/api-auth.md`, "What an API key cannot do"). Body (optional, JSON): `{"deviceName": "Pixel 9", "baseUrl": "https://comics.example.org", "purpose": "app"}` (`purpose` `browser`: see "Browser sign-in with a code").
**201**, `Location: /api/stripwolf/v1/pairing/{id}`, `Cache-Control: no-store`, never compressed:

```json
{"id": "0SG5A1B2C3D4E", "code": "q2Zr8x0-aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789", "shortCode": "GVK8-Y68R",
 "expires": "2026-12-10T08:20:30Z", "uri": "stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=q2Zr8x0-...",
 "baseUrl": "https://comics.example.org", "deviceName": "Pixel 9", "purpose": "app"}
```

`baseUrl` is the body's `baseUrl` (validated as above, **400** otherwise), else `StripWolf:PublicUrl`, else the origin of this
request (its scheme after forwarded-headers handling, the `Host` header and the path base). The browser shows it before making a
code and warns about addresses an app elsewhere cannot use (localhost, private, link-local and Tailscale/CGNAT addresses, `.local`)
and about plain http. A user has at most 3 unused pairings; a fourth replaces the oldest.

### GET / DELETE pairing/{id}

`GET` (the owner only; **404** for anyone else, an unknown id, or a pairing that was replaced, cancelled or invalidated):
`{"id": "...", "state": "pending" | "connected" | "expired", "expires": "...", "deviceName": "Pixel 9", "apiKeyId": "...",
"connectedDate": "..."}` (`deviceName`, `apiKeyId`, `connectedDate` once connected). The browser polls it every 2 s while the
code is shown. `DELETE` cancels the pairing (**204**).

### POST pairing/redeem

The only anonymous StripWolf endpoint. `Content-Type: application/json` is required (**415** otherwise):

```http
POST /api/stripwolf/v1/pairing/redeem
Content-Type: application/json

{"code": "q2Zr8x0-aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789", "deviceName": "Pixel 9"}
```

**200** (`Cache-Control: no-store`, never compressed):

```json
{"baseUrl": "https://comics.example.org", "apiKey": "4f0c…64 hex…", "user": {"email": "kim@example.com"},
 "serverName": "StripWolf Server", "serverVersion": "0.1.0"}
```

The API key is a normal key of the user (`X-API-Key`), listed on their account page with the comment
"StripWolf on <deviceName>" (control characters removed, at most 40 characters, made unique with " (2)", " (3)"…; without a
`deviceName` the one given when the code was made) and revocable there like any key. It is returned only in this response.

Every unknown, expired, used, cancelled or invalidated code, and anything that is not a code, answers the same **400**
`"The pairing code is invalid or has expired"`, so the endpoint tells nothing about which codes or accounts exist. Codes are
looked up by their HMAC (no comparison loop over secrets). A pairing ends when it is redeemed, after 5 minutes, when the user
makes a fourth, cancels it, changes their password or uses "log out everywhere".

**Attempt limits.** Every failed redeem counts like a failed login for the client address (IPv6 per /64): five free attempts,
then an exponential delay up to 15 minutes, answered **429** with `Retry-After` without checking the code. Wrong short codes are
also counted server-wide: after 20 within 10 minutes (from any addresses) short codes are refused with **429** for the rest of the
window, while QR codes keep working. In numbers: a short code has 2^40 ≈ 1.1 × 10^12 values and lives 5 minutes; with even 100
unused codes on the server, an attacker limited to 20 guesses per 10 minutes (2 880 a day, however many addresses they use) has
a chance of about 2.6 × 10^-7 per day, 10^-4 per year. The long code (256 bits) cannot be guessed. The cost of the server-wide
limit: someone who sends 20 wrong short codes every 10 minutes keeps manual entry unavailable for everyone (the QR code still
works).

## Browser sign-in with a code

The same one-time codes can sign in a **browser** on another device (a tablet or a computer without the app), so the user does not
type their password there. The account page's "Sign in on another device" makes one with:

```http
POST /api/stripwolf/v1/pairing
Content-Type: application/json

{"purpose": "browser", "deviceName": "Living-room tablet", "baseUrl": "http://nas:25600"}
```

The answer is the `PairingDto` above with `"purpose": "browser"` and `"uri": "http://nas:25600/code#q2Zr8x0-..."`: a web link a
camera app opens in the browser. The code is in the fragment, which browsers never send to a server, so it appears in no server,
proxy or referrer log; the page `/code` takes it out of the address bar and the history at once. The short code is typed on the
same page (`<address>/code`, also linked from the sign-in page). `purpose` is `app` (the default, everything above) or `browser`;
anything else is **400**. App and browser pairings share the limit of 3 unused per user, the expiry and the invalidation rules, and
`GET`/`DELETE pairing/{id}` work the same (`state` turns `connected` once the browser signed in; `apiKeyId` stays empty).

### POST pairing/sign-in

Anonymous, like `pairing/redeem`. `Content-Type: application/json` (**415** otherwise) and `X-Requested-With: XMLHttpRequest`
(**403** otherwise: a page of another site can send neither without a CORS preflight, which the server never allows, so it cannot
sign a visitor in to an account of its choosing):

```json
{"code": "q2Zr8x0-aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789", "deviceName": "Living-room tablet", "rememberMe": true}
```

**200** with the user (`UserDto`, as `GET /api/stripwolf/v1/users/me`), `Cache-Control: no-store`, and the session cookie of a password
sign-in (`docs/api-auth.md`): persistent for `RememberMeDays` with `rememberMe`, otherwise until the browser closes. The cookie is
bound to the user's security stamp and password hash like every session, so it ends with sign-out on that device, "Sign out
everywhere" on the account page (`POST /api/stripwolf/v1/users/me/logout-everywhere`) or a password change. No API key is created.

Errors and attempt limits are those of `pairing/redeem`: the same **400** for every bad code, failures counted per address like
failed logins, wrong short codes also server-wide (one budget for both endpoints). A browser code is stored under another HMAC
label than an app code, so `pairing/redeem` never accepts a browser code and `pairing/sign-in` never an app code.

Over plain http (a NAS at home, `http://nas:25600`) the code and the cookie travel unencrypted like a password sign-in would; the
page that makes the code warns about it. The code still works only once and only for a few minutes.

## Conversions

With the server option `StripWolf:ConvertOnScan` (default on), every comic PDF, comic EPUB and solid archive (with the library's
`convertSolidArchives`, default on) is converted to CBZ right after a scan: into the library's write folder (`convertToCbz`, above), or, for a library without one, **ahead of time** into the
server's conversion cache, so `GET books/{id}/file?rendition=cbz` usually answers 200 at once. The CBZs converted ahead of time use at
most 80 % of `ConvertedCacheMaxBytes` and are never evicted for other cache files; when that share is full, the remaining books are
converted on first use instead (and counted below). A client sees no difference except that `GET`/`POST books/{id}/conversion`
answers `ready` more often.

### GET admin/conversions

Admins (**403** otherwise), `Cache-Control: no-store`. `library_id` limits it to one library: `waiting`, `current` (`null` while a book of
another library is converted), `next`, `failures`, `notPreConverted` and `targetProblems`. The cache figures are always the whole server's:

```json
{
  "convertOnScan": true,
  "waiting": 41,
  "current": {"bookId": "0SG4XXGXSPHTY", "name": "Paper Planes 01", "libraryId": "0SG4X9P7Q1AB2", "kind": "AHEAD_OF_TIME",
              "running": true, "pagesDone": 3, "pagesTotal": 8, "source": "PDF"},
  "next": [{"bookId": "...", "name": "...", "libraryId": "...", "kind": "LIBRARY", "running": false, "pagesDone": 0, "pagesTotal": 120,
            "source": "SOLID_RAR"}],
  "failures": [{"bookId": "...", "name": "Broken", "libraryId": "...", "kind": "AHEAD_OF_TIME", "reason": "A page of the EPUB is missing",
                "time": "2026-12-10T08:15:30Z", "source": "EPUB", "overLimit": false, "raisedLimits": false}],
  "notPreConverted": 0,
  "cacheBytes": 363417, "cacheMaxBytes": 5368709120, "pinnedBytes": 363417, "pinnedMaxBytes": 4294967296,
  "targetProblems": [{"libraryId": "0SG4X9P7Q1AB2", "libraryName": "Documents",
                      "reason": "No CBZ is stored: its write folder /volume1/comics-converted does not exist. Its PDFs, EPUBs and solid archives are converted into the conversion cache after each scan instead. Set a write folder in the library settings.",
                      "code": "WRITE_FOLDER_MISSING", "folder": "/volume1/comics-converted"}],
  "paused": {"folder": "/volume1/comics/Extra", "freeBytes": 524288000, "neededBytes": 1180000000, "since": "2026-12-15T06:00:00Z"},
  "backgroundPausedSince": null,
  "heat": {"level": "NORMAL", "celsius": 61.0, "sensor": "coretemp Package id 0", "slowAt": 75, "pauseAt": 85, "coolDown": 5, "since": null, "stepBackSeconds": 30, "stepsBackInSeconds": null}
}
```

`kind` is `ON_DEMAND` (a reader or `?rendition=cbz`), `AHEAD_OF_TIME` (into the cache after a scan), `LIBRARY` (`convertToCbz`)
or `SMALLER` ("Make smaller").
`source` is what is converted: `PDF`, `EPUB`, `SOLID_RAR`, `SOLID_7Z`, `RAR`, `7Z`, `TAR` (archives that are not solid), `ACBF` or `SMALLER` (an archive made smaller; `""` when the book is gone).
`waiting` counts every waiting job; `next` lists the first ten in the order they run (requested, reading, library, ahead of
time), and `current` the running one. `failures` holds the latest 200 failures, newest first (in memory: a restart forgets them,
and a failed book is tried again by the next scan after ten minutes). `overLimit` is true when a PDF page was over a limit (image
size, page objects, render time): an admin may try it anyway (`POST admin/conversions/{bookId}?raisedLimits=true`);
`raisedLimits` is true when it failed although it was tried that way. `notPreConverted` counts comic PDFs, EPUBs and solid archives that were not
converted ahead of time because the pinned share (`pinnedMaxBytes`) is full: raise `ConvertedCacheMaxBytes` or give the library a
write folder. `targetProblems` lists the libraries with `convertToCbz` that have no writable place for their CBZs any
more (see "Library conversions"), with the reason in words (English) and as a `code`: `READ_ONLY` (no write folder),
`UNAVAILABLE` (the library's folder is gone) or `WRITE_FOLDER_MISSING` (with the missing `folder`); the browser shows the code in its
language. Books, failures and libraries outside the admin's own access are left out
of `next`, `current`, `failures` and `targetProblems`.

`paused` is set (else `null`) while the conversions wait for free disk space. Before each conversion the server checks the volumes it
writes to: the converted cache (`DataPath/cache/converted`) for cache conversions, the conversion temp folder (`DataPath/cache/tmp`, where a solid archive's
pages may be put aside) and the library's write folder (where the CBZ is written) for library conversions. Each must have room for the expected CBZ (about the source file's size; for
a PDF at least 1 MiB per page) plus `ConversionReserveBytes` (1 GiB). If one has not, or a conversion runs out of space anyway
(ENOSPC, a full quota), the book stays queued, nothing is counted as failed, and `paused` names the fullest `folder`, its
`freeBytes`, the `neededBytes` and `since` when. The space is checked again every minute and the conversions go on by themselves.
A book that ran out of space is expected to need twice as much the next time; the third time it fails like any other conversion.
Barcode and OCR reading, which otherwise wait for the conversions, do not wait for paused ones.

`backgroundPausedSince` is set while an admin paused the scans, imports and conversions (`POST admin/tasks/pause`, see "Task progress"):
only conversions someone asked for (`POST admin/conversions/{bookId}`) or reads (`ON_DEMAND`) run meanwhile; the rest wait in the queue.
`heat` is the temperature guard's state, the same as in `GET admin/tasks/progress` (see "Task progress"); at `PAUSED` the conversions
wait as for an admin's pause.

### POST admin/conversions/{bookId}

"Convert now" and "retry" (admins): forgets an earlier failure and puts the book at the front of the queue, as a library conversion
when its library stores CBZs (`convertToCbz` with a write folder), else into the cache (pinned when it fits the share, otherwise as a normal cache entry).
Answers like `POST books/{id}/conversion`: **202** with the state (`Location`, `Retry-After`), **200** when the CBZ is ready, **409**
for a book that cannot be converted (a text EPUB, an unreadable file), **404** for an unknown book or one outside the admin's
access. Not counted against `ConversionQueueMax`.

`?raisedLimits=true` ("Try anyway" for a failure with `overLimit`) converts the book once with raised PDF limits: images decoded in
full may have 4 × `MaxImagePixels` (400 megapixels by default, up to about 2.4 GB while such a page renders), scans decoded in
parts 16 × `MaxImagePixels`, and a page may take 4 × `PdfConversionRenderTimeoutSeconds`. Nothing else changes: later conversions
of the book, readers and covers keep the normal limits.

### GET admin/conversions/originals

The converted books (and smaller copies) whose original is still there, per library that has some (`docs/architecture.md`, "Replacing
the originals"); `?library_id=` keeps one library:

```json
[{"libraryId": "0SG4X9P7Q1AB2", "libraryName": "Comics", "books": 212, "smallerCopies": 1, "originalBytes": 28991029248, "convertedBytes": 21474836480, "readOnlyBooks": 0, "running": false}]
```

`books` are those the server may replace (`smallerCopies` of them were made smaller), `readOnlyBooks` those it may not, because the
library is not writable; `running` while they are being replaced or that waits for a scan.

`POST admin/conversions/originals/{libraryId}/replace` deletes these originals for good and puts the converted files in their place, in
the background (**202**). **409** when there is nothing the server may replace, **404** for a library the user cannot see. Its progress is
the catch-up task `REPLACE_ORIGINALS` of the library.

### GET admin/libraries/write-folder

The books that lie in the write folder of a library, also of a read-only one, per library that has some (`docs/architecture.md`, "Moving books into the
root"); `?library_id=` keeps one library:

```json
[{"libraryId": "0SG4X9P7Q1AB2", "libraryName": "Comics", "books": 191, "bytes": 7194070220, "running": false}]
```

`running` while they are being moved or that waits for a scan. `POST admin/libraries/{id}/write-folder/move` moves them to the same folders
under the library's root, in the background (**202**); a book whose file name is taken there stays. **409** when there is nothing to move or the library is not writable, **404** for
a library the user cannot see. Its progress is the catch-up task `MOVE_INTO_LIBRARY` of the library.

### GET admin/conversions/history

Admins (**403** otherwise), `Cache-Control: no-store`. The finished conversions, newest first, of the libraries the admin can see
(the server keeps the newest 2,000 in `conversion_history`; a conversion that turned out to have nothing to do is not recorded).
Query: `size` (1 to 200, default 50), `before` (the `nextBefore` of the previous page), `library_id` (only that library's).

```json
{
  "content": [{
    "id": 412, "endedAt": "2026-12-12T16:40:03.120Z",
    "bookId": "0SG4X9P7Q1AB2", "bookName": "Saga 1", "libraryId": "0SG4X9P7Q1AB0", "libraryName": "Comics",
    "source": "SOLID_RAR", "reason": "SCAN", "destination": "LIBRARY",
    "targetFile": ".stripwolf-converted/Saga/Saga 1.cbz",
    "pages": 48, "bytes": 52428800, "seconds": 12.4, "error": null
  }],
  "nextBefore": 412
}
```

- `reason`: `SCAN` (after a scan or at startup: a library conversion or ahead of time), `READER` (a PDF or solid archive was opened in
  the reader), `REQUESTED` (a CBZ download, `POST books/{id}/conversion`, "convert now" or "retry").
- `destination`: `LIBRARY` (stored in the library's write folder for the same book, `targetFile` relative to that folder), `CACHE_PINNED` (the cache,
  kept until the book changes), `CACHE` (the cache, least recently used first out), `NONE` (failed: `error` says why).
- `libraryName`: the name now (`""` when the library is gone or the admin cannot see it).

## Server status

What the server process uses, for the admin's Server page. Admins only (403 otherwise). Cheap: no database query; the database
and cache sizes are read from the file system and the caches' own bookkeeping, the `thumbnails/` and `uploads/` folders are walked at
most once a minute (`measuredAt`). `GET admin/server` is not counted as activity (like `/health`): looking at it neither slows a scan down
nor keeps the server from giving memory back, so the numbers it shows are not changed by looking. The browser page loads it once and
on "Refresh"; it does not poll.

### GET admin/server

```json
{
  "version": "0.1.0",
  "runtime": ".NET 11.0.1",
  "os": "Ubuntu 24.04.3 LTS",
  "architecture": "X64",
  "nativeAot": true,
  "startedAt": "2026-12-12T17:02:11Z",
  "uptimeSeconds": 2741,
  "processors": 4,
  "cpu": { "totalSeconds": 312.4, "averagePercent": 2.8, "recentPercent": 0.1, "recentSeconds": 58 },
  "memory": {
    "workingSetBytes": 82313216, "peakWorkingSetBytes": 412000256,
    "managedHeapBytes": 6029312, "managedCommittedBytes": 11534336,
    "sqliteBytes": 1835008, "availableBytes": 8335478784, "threads": 23,
    "trims": 7, "lastTrimAt": "2026-12-12T17:40:02Z", "workingSetAfterTrimBytes": 74760192, "idleTrimSeconds": 60,
    "container": {
      "cgroupVersion": 1, "usageBytes": 1073741824, "limitBytes": null, "processBytes": 402653184,
      "fileCacheBytes": 650117120, "activeFileCacheBytes": 471859200, "inactiveFileCacheBytes": 178257920
    }
  },
  "storage": {
    "dataPath": "/data", "databaseFile": "/data/stripwolf.db",
    "databaseBytes": 48922624, "databaseWalBytes": 4152360,
    "thumbnailsBytes": 210763776, "thumbnailsFiles": 9312,
    "pageCacheBytes": 0, "pageCacheMaxBytes": 2147483648,
    "convertedCacheBytes": 734003200, "convertedCacheMaxBytes": 5368709120,
    "uploadsBytes": 0, "freeBytes": 1203982336000, "totalBytes": 3990593110016,
    "measuredAt": "2026-12-12T17:47:30Z"
  },
  "temperature": {
    "state": {"level": "SLOW", "celsius": 77.0, "sensor": "coretemp Package id 0", "slowAt": 75, "pauseAt": 85, "coolDown": 5, "since": "2026-12-21T09:12:40Z", "stepBackSeconds": 30, "stepsBackInSeconds": null},
    "limit": 95, "limitSource": "SYNOLOGY",
    "sensors": [
      {"id": "hwmon:coretemp/temp1", "name": "coretemp", "label": "Package id 0", "celsius": 77.0, "highCelsius": 105, "criticalCelsius": 105, "processor": true},
      {"id": "hwmon:coretemp/temp2", "name": "coretemp", "label": "Core 0", "celsius": 75.0, "highCelsius": 105, "criticalCelsius": 105, "processor": true}
    ],
    "measuredAt": "2026-12-21T09:13:20Z",
    "sensorId": "hwmon:coretemp/temp1"
  }
}
```

- `memory.workingSetBytes`: the RAM the process occupies (resident set); `workingSetAfterTrimBytes`: the same right after the server
  last gave memory back (idle trim or `POST admin/server/trim`), what it needs when idle; null before the first trim.
- `memory.managedHeapBytes`: live .NET objects; `managedCommittedBytes`: what the garbage collector holds from the system.
- `memory.sqliteBytes`: SQLite's memory (page caches of the connections). `availableBytes`: the container's memory limit, else the RAM.
- `memory.container`: the memory of the server's control group, the figure Docker and Synology's Container Manager show
  (cgroup v1 or v2; null where there is none, e.g. Windows). `usageBytes` is everything charged to it, `processBytes` the
  processes' own memory (`rss`, `anon`), `fileCacheBytes` cached file contents (of it `activeFileCacheBytes` read repeatedly and
  `inactiveFileCacheBytes` read once, which `docker stats` and Synology's Container Manager leave out: they show `usageBytes`
  minus `inactiveFileCacheBytes`), the rest is kernel memory. `databaseCachedBytes`: how much of the file cache is the database
  and its `-wal` file (Linux `mincore`, reads nothing from the disk; it stays cached when memory is given back while the setting
  `KeepDatabaseCached` is on), null where it cannot be told. `limitBytes`: the group's memory limit, null without one.
- `cpu.averagePercent`: processor time since the start in percent of all processors; `recentPercent` the same over the last
  minute (`recentSeconds`, less just after the start), however often somebody asks; both null in the first second.
- `storage.databaseWalBytes`: the `-wal` and `-shm` files next to the database. `freeBytes`, `totalBytes`: the data folder's volume
  (0 when unknown).
- `temperature`: the temperature guard (`docs/architecture.md`, "Temperature guard"). `state.level`: `NORMAL`, `SLOW` (background work
  one book at a time with rests), `PAUSED` (it waits until the server has cooled down), `OFF` (`StripWolf:HeatGuard` false) or
  `NO_SENSOR` (no processor temperature readable; `sensors` may then be empty). `state.celsius` and `state.sensor` are the sensor it goes
  by (`sensorId`), `slowAt` and `pauseAt` the thresholds in °C, `coolDown` how far below one the temperature must fall before it steps
  back and `stepBackSeconds` how long it must stay there, `stepsBackInSeconds` how much of that time was left at the last reading
  (`null` while it is not that cool), `since` when it entered its level. `limit` is the temperature it keeps away from and `limitSource` where that comes from:
  `SYNOLOGY` (the shutdown temperature in the Synology's `scemd.xml`, mounted at `StripWolf:HeatLimitsFile`), `SENSOR` (the sensor's
  critical temperature) or `DEFAULT` (95 °C). `sensors`: every sensor the server can read (Linux `/sys/class/hwmon` and
  `/sys/class/thermal`), hottest first; `id` is what `StripWolf:HeatSensor` takes, `processor` whether the guard may go by it.

### POST admin/server/trim

"Free memory now": gives memory back at once, exactly like the idle trim (`docs/architecture.md`, "Memory"), and answers the status
afterwards. Safe at any time; while a scan runs it frees less and the scan takes it back.

## Database cleanup

The daily database cleanup (`docs/architecture.md`, "Daily maintenance"), shown on Settings > Database and backups.

### GET admin/server/database

`DatabaseCleanupStatusDto`: `databaseBytes` (the file), `freeBytes` (free pages inside it that a cleanup gives back), `walBytes`
(the write-ahead log beside it), `lastCleanup` (the last run, daily or asked for, kept across restarts; null when it never ran),
`queued` and `running` (a cleanup asked for waits or runs now) and `lastRun`, the last run since the server started (null before):
`started`, `finished`, `manual`, `prunedChanges` (change log rows deleted), `compaction` (`NOT_NEEDED`, `INCREMENTAL`, `REBUILT`,
`NO_DISK_SPACE`; null when the run failed before it), `bytesBefore`, `bytesAfter`, `error`.

### POST admin/server/database/cleanup

"Clean up now": queues the cleanup on the quick lane, so it runs at once, also while the background work is paused, and gives back
every free page (the daily run only from a quarter of the file and 8 MiB on). Answers 202 with the status above (`queued` true).
Asking again while one waits does not queue a second one.

## Setup wizard

How far the browser's setup wizard of a new server is (`docs/features.md`, "Setup wizard"). The wizard saves what it asks for with the
ordinary endpoints (`admin/libraries`, `admin/settings`, `admin/users`); only this mark is its own. `Cache-Control: no-store`.

### GET admin/server/setup

`FirstSetupDto`: `state` and `step`. `state` is `NEW` (no library yet and nobody began the wizard: the browser opens it for an admin),
`STARTED` (begun and not finished: the home page offers to go on at `step`) or `DONE` (finished or skipped, or the server had a
library already without it). `step` is null unless `STARTED`.

### PUT admin/server/setup

`{ "state": "STARTED", "step": "library" }` remembers the step (1 to 40 lower case letters, the client's own name for it),
`{ "state": "DONE" }` ends the wizard. Answers the new state; 400 for anything else.

## Recent lists

The recently added books, recently added series and recently updated series, as the browser's home page shows them (feature
`recentLists`). Each user marks them as seen, then they only hold what is newer; `totalElements` of a page is the number of new
books or series, and the pages go from newest to oldest.

- `GET books/new` (StripWolf only): the books by the date they were added, newest first, as `BookDto` pages; filters `library_id`,
  `deleted`, `oneshot`. `GET books/latest` sorts by the last change instead, so a metadata lookup or a conversion brings old books up.
- `GET series/new`, `GET series/updated`: as Komga's. Once marked as seen (or cleared), `updated` leaves out the series that `new`
  holds, so a new series is not in both.

An admin can also clear the three lists for everyone, for example after the first scan; the later of the two moments counts. Only
the moments are saved, no book or series changes. `books/latest`, `series/latest` and the whole Komga
API (`/api/v1/...`) are not affected.

### GET recent

`Cache-Control: no-store`. The caller's state:

```json
{ "since": "2026-12-22T06:30:00.123+00:00", "seen": "2026-12-22T06:30:00.123+00:00", "now": "2026-12-23T18:05:12.482+00:00" }
```

- `since`: the lists only hold what is newer; null: everything. `seen`: up to when the caller marked them as seen, null when never.
- `now`: the server's time. Ask for it before loading the lists and send it as `until`: what is added in between stays new.

### PUT recent/seen

`{ "until": "2026-12-23T18:05:12.482+00:00" }`: the caller has seen what came up to then (a time in the future counts as now). An
earlier time than before is allowed (an undo). Answers the state above. Saved per user on the server, so it holds on every device.

### DELETE recent/seen

As if the caller had never marked the lists as seen (the undo of a first mark); answers the state above.

### GET admin/server/recent-lists

Admins only, `Cache-Control: no-store`. `{ "cleared": "2026-12-22T06:30:00Z" }`: when the lists were cleared, null while they hold
everything.

### POST admin/server/recent-lists/clear

Clears the lists now and answers the state above. Again later: moves the moment forward.

### POST admin/server/recent-lists/restore

The lists hold everything again; answers the state above (`cleared` null).

## Updates

Whether a newer server version was released, and the self-update of the standalone downloads (docs/install.md, "Updating"). Admins
only (403 otherwise), `Cache-Control: no-store`. The server asks GitHub's REST API for the releases of `StripWolf:Update:Repository`
(default `dapplo/StripWolf-Server`) a few minutes after its start and then every 12 hours (`StripWolf:Update:Check`, default on;
an hour after a failed check). Only the running channel counts: stable releases, plus pre-releases (every merge to main) when the
server runs one or `StripWolf:Update:PreReleases` is set. Versions are ordered by Semantic Versioning: `0.2.0-ci.380` is newer
than `0.2.0-ci.379` and older than `0.2.0`.

### GET admin/server/update

What the last check found; it asks nothing itself.

```json
{
  "currentVersion": "0.2.0-ci.379",
  "installation": "STANDALONE", "platform": "linux-x64", "folder": "/opt/stripwolf-server",
  "canInstall": true, "problem": null,
  "checkEnabled": true, "preReleases": true,
  "lastCheck": "2026-12-19T10:02:11Z", "lastCheckError": null, "checking": false,
  "updateAvailable": true,
  "latest": { "version": "0.2.0-ci.381", "name": "0.2.0-ci.381", "preRelease": true, "published": "2026-12-19T09:40:00Z",
              "notes": "Automatic build of `main` at 8524ad9 ...", "url": "https://github.com/dapplo/StripWolf-Server/releases/tag/v0.2.0-ci.381" },
  "newer": [ { "version": "0.2.0-ci.381", "...": "..." }, { "version": "0.2.0-ci.380", "...": "..." } ],
  "install": { "phase": "IDLE", "version": null, "bytes": 0, "totalBytes": 0, "error": null },
  "lastUpdate": { "fromVersion": "0.2.0-ci.377", "toVersion": "0.2.0-ci.379", "at": "2026-12-18T20:11:40Z", "error": null }
}
```

- `installation`: `STANDALONE` (a download), `CONTAINER` (the Docker image) or `DEVELOPMENT` (started from source). `canInstall`: the
  server can install an update itself; otherwise `problem` says why: `CONTAINER` (update the image instead), `DEVELOPMENT`,
  `NOT_A_RELEASE` (a branch build), `PLATFORM` (no download for this system), `READ_ONLY` (the server may not write into `folder`).
- `latest`: the newest release of the channel, also when it is the running version; `newer`: the releases newer than the running one,
  newest first, at most 20, with their notes (Markdown as written on GitHub, at most 20 000 characters each).
- `install.phase`: `IDLE`, `DOWNLOADING` (`bytes` of `totalBytes`), `PREPARING` (unpacking and the new version's `--self-check`),
  `RESTARTING` or `FAILED` (`error`; nothing was changed). `lastUpdate`: the last swap the server did, with `error` when it failed and
  the old version was put back.

### POST admin/server/update/check

Asks GitHub now and answers the same body as `GET admin/server/update` (a check that runs already is waited for). A failed check
answers 200 with `lastCheckError` (GitHub's limit for requests without an account is 60 an hour per address).

### POST admin/server/update/install

`{ "version": "0.2.0-ci.381" }`, one of `newer`. Needs the password or a browser session, not an API key (it replaces the server's
program files). 202 with the status body, `install.phase` `DOWNLOADING`; the rest runs in the background: the archive of the
server's platform is downloaded and checked against the SHA-256 the release names (its `.sha256` file and GitHub's asset digest),
unpacked into `.update/` next to the executable and started once with `--self-check`. Then the server stops as on Ctrl+C (unfinished
background work is saved and resumed), swaps the files and starts the new version. 404 for a version that is not in `newer` of the
last check, 409 when the server cannot update itself (`problem` as the message) or an install runs already.

## Access attempts

The access log (docs/access-log.md): what each address did without being signed in, one row per address and day. Admins only (403
otherwise).

### GET admin/access-attempts

`days` (1 to 365, default 7): the days covered, today (UTC) included. Writes what was counted in memory first, so the list is current.

```json
{
  "enabled": true,
  "retentionDays": 30,
  "days": 7,
  "addresses": [
    {
      "address": "203.0.113.7", "network": "INTERNET",
      "firstSeen": "2026-12-14T03:12:09Z", "lastSeen": "2026-12-15T16:39:58Z", "days": 2,
      "requests": 2882, "visits": 2880, "failedSignIns": 0, "denied": 0, "notFound": 2,
      "signedIn": false, "userAgent": "Go-http-client/1.1", "account": null,
      "paths": [
        { "method": "GET", "path": "/index.html", "status": 200, "count": 2880 },
        { "method": "GET", "path": "/.env", "status": 404, "count": 2 }
      ],
      "unlistedRequests": 0, "intervalSeconds": 60.1, "blockedSeconds": null
    }
  ]
}
```

- `address`: IPv4, or an IPv6 /64 network (`2001:db8:1:2::/64`). `network`: `LOOPBACK`, `DOCKER` (172.16.0.0/12), `LOCAL` (10/8,
  192.168/16, link-local, IPv6 unique local), `SHARED` (100.64.0.0/10: Tailscale or the provider), `INTERNET`.
- `visits`: groups of requests less than 30 s apart; `intervalSeconds`: the typical time between visits (null with one visit a day).
- `failedSignIns`: wrong passwords, unknown API keys or pairing codes, sign-ins refused after earlier failures; `account`: the latest
  account name tried. `denied`: answers 401, 403 and 429; `notFound`: 404.
- `signedIn`: the address also signed in successfully on one of these days. `blockedSeconds`: sign-ins from it are refused for this long
  now (the login throttle of docs/api-auth.md), else null.
- `paths`: the most frequent first, at most 24 over all days; `unlistedRequests`: requests to further paths.

### DELETE admin/access-attempts

Without parameters: deletes every row. `?address=203.0.113.7`: only that address. 204.

## Backups

Backups of the database (docs/backup.md). Admins only (403 otherwise), `Cache-Control: no-store` on the overview. A backup name is
always a file name of the form `stripwolf-backup-20261215-030000-scheduled.zip` (UTC time, then the reason); any other name answers 404,
so a name can never point outside the backup folder.

### GET admin/backups

```json
{
  "enabled": true, "intervalHours": 6, "folder": "/backups", "dataFolder": "/data", "sameDiskAsData": false,
  "availableBytes": 412316860416, "totalBytes": 1288490188,
  "running": null,
  "lastResult": { "time": "2026-12-15T15:00:04Z", "reason": "scheduled", "name": "stripwolf-backup-20261215-150000-scheduled.zip", "error": null },
  "lastCheck": { "time": "2026-12-15T09:05:00Z", "problem": null },
  "damage": null,
  "lastRestore": null,
  "backups": [{
    "name": "stripwolf-backup-20261215-150000-scheduled.zip", "created": "2026-12-15T15:00:00Z", "reason": "scheduled",
    "bytes": 64424509, "serverVersion": "0.42.0", "previousVersion": null,
    "counts": { "libraries": 4, "series": 1890, "books": 10701, "users": 3, "readProgress": 2210, "collections": 12, "readLists": 4 },
    "restorable": true, "suspicious": false, "protected": false
  }]
}
```

- `reason`: `scheduled`, `manual`, `upgrade` (a new server version started; `previousVersion` is the one before), `before-delete` (a
  library was deleted), `before-restore` (the database a restore replaced), `uploaded`.
- `sameDiskAsData`: the backup folder is on the same disk or volume as the data folder (null when the server cannot tell).
  `availableBytes`: free space in the backup folder, -1 when unknown.
- `running`: `{ "reason", "started" }` while a backup runs. `lastResult`: the last backup since the server started (`error` set when it
  failed). `lastCheck`: the last check of the database file (`problem` null when it passed). `damage`: `{ "since", "message" }` once
  SQLite reported the database damaged while running. `lastRestore`: `{ "backupName", "backupCreated", "restored" }` when this database
  came from a restore.
- `counts`: null for a file that is not a readable backup. `restorable`: readable and made by this server version or an older one.
  `suspicious`: it holds less than half the books of the backup before it. `protected`: kept because newer backups look emptied.

### POST admin/backups

Starts a backup now (reason `manual`) in the background: **202**, or **409** while one runs. Poll `GET admin/backups` (`running`).

### POST admin/backups/check

Checks the database file now (`PRAGMA quick_check`) and answers `{ "time", "problem" }`.

### POST admin/backups/upload

The body is a backup zip (`application/octet-stream`, up to 64 GiB). It is checked completely (unpacked, the SHA-256 of the database,
its integrity, the schema version) and stored as an `uploaded` backup, which the answer describes (one entry of `backups` above).
**400** with the reason for a file that is not a usable backup.

### GET admin/backups/{name}/download

The backup file (`application/zip`, byte ranges allowed). It holds the server secret and the password hashes: keep it safe.

### DELETE admin/backups/{name}

Deletes a backup. 204.

### POST admin/backups/{name}/restore

Checks the backup, then restarts the server on it: **202**, and the server goes away for a moment. At the start it backs up the current
database (`before-restore`), puts the backup in its place, prepares it (apps get `resync: true` from `GET sync`, unfinished uploads are
dropped) and scans the libraries for files added since. **400** for a backup that is not usable.

## Identification file

What the barcode search and the OCR found per book file, as a file to take to another server (docs/identification-file.md). Admins
only (**403** otherwise); the file holds codes and imprint text of comics, no accounts or secrets.

### GET admin/identification-file

The records stored from uploads, `Cache-Control: no-store`:

```json
{ "files": 41230, "withBarcode": 41230, "withOcr": 23810, "matchingBooks": 40987, "lastUpload": "2026-12-21T10:12:00Z" }
```

`matchingBooks`: books of the catalogue whose file has a record. `lastUpload`: null without records.

### GET admin/identification-file/download

This server's results as `stripwolf-identification-<date>.jsonl.gz` (`application/gzip`), written while it is sent.

### POST admin/identification-file

The body is an identification file (up to 1 GiB). Its records are stored (replacing older ones of the same file hash), its catalogue
answers go into the cache, and the books of every library take the results over (whether the library searches itself or not):

```json
{ "files": 41230, "lookups": 9120, "skipped": 0, "books": 40987 }
```

`skipped`: lines that were not valid. `books`: books that took results over at once (books scanned later take theirs over before
their search). **400** with the reason for a file that is not an identification file this server reads.

### DELETE admin/identification-file

Forgets the stored records (results books took over stay). 204.

## Server settings

Server-wide settings admins change in the browser, on top of the container's configuration (`docs/architecture.md`, "Settings in the
browser"). Admins only (**403** otherwise), `Cache-Control: no-store`.

### Helpers

Other computers that search for barcodes and ISBNs ([helpers.md](helpers.md)).

#### GET admin/helpers

`Cache-Control: no-store`; not counted as activity. Every helper, by name:

```json
[{
  "id": "0NM2C5GQ7BY3K", "name": "TOWER", "createdDate": "2026-12-22T09:00:00Z", "lastSeenDate": "2026-12-22T10:41:12Z",
  "state": "WORKING", "version": "0.300.0", "holding": 24, "books": 1840, "codes": 1312, "booksPerMinute": 61.5, "libraryIds": ["0NM2C5GQ7BY3M"]
}]
```

`state`: `WORKING` (it has `holding` books), `WAITING` (connected, no books), `OTHER_VERSION` (its program finds codes in another way:
it gets none; `outdated` says which of the two is older and needs the update, `HELPER` or `SERVER`, else it is null) or `AWAY`. `waitingFor` is `CONVERSIONS` while a `WAITING` helper gets no books because the server converts books to CBZ first, else null. `version` is null until it connected to this run of the server, `booksPerMinute` (over the last ten minutes)
unless it is working. `libraryIds` are the libraries of the books it has now, the one with the most first (empty unless it is working). `books` and `codes` count what it searched and where it found an ISBN or issue UPC.

#### POST admin/helpers/code

**200** `{ "code": "7KQM-3XPA", "expiresDate": "2026-12-22T10:56:00Z" }`: a code for one new helper, good for 15 minutes; it replaces
the one before. **403** for an API key: only a signed-in admin gives another computer access.

#### DELETE admin/helpers/{id}

**204**: its key stops working and its books go to others. **404** for an unknown id.

#### The helpers' own endpoints

`POST helper/pair`, `DELETE helper` (it stops for good), `GET helper/folders`, `POST helper/work` and `GET helper/books/{id}/pages/{number}` are the conversation between
a server and a helper: this program in its helper mode or the StripWolf desktop app, both through the package `Dapplo.StripWolf.Helpers`
([packages.md](packages.md)), which holds the messages (`HelperProtocol`). They are **no contract for other clients**: each request names the versions of
its searches, and one that differs from the server's gets no books. `helper/pair` is
anonymous and limited like `pairing/redeem`; the others take `Authorization: Bearer <helper key>` only (**401** otherwise).

#### GET helper-mode

Anonymous, `Cache-Control: no-store`: what this program is.

```json
{ "active": false, "canChoose": true, "helper": null }
```

`canChoose`: a new server (no user yet, not in Docker) asked by a browser on its own computer; it may still become a helper of
another one ([helpers.md](helpers.md)). `active` is true, and `helper` says what it does, only when a helper answers: that is a
program without this API but with `helper-mode/pair`, `/folders`, `/speed`, `/pause`, `/resume` and `DELETE helper-mode` for its own
page, on its own computer only. They are no contract for other clients.

#### POST helper-mode

Makes a new server a helper: **202**, and it starts again as one. Needs `X-Requested-With: XMLHttpRequest`; **403** when `canChoose` is
false.

### GET admin/settings

```json
{
  "settings": [{
    "key": "ScanWorkers", "group": "scanning", "kind": "integer", "apply": "restart", "min": 1, "max": 16,
    "value": "3", "source": "override", "containerValue": "0", "containerSet": false,
    "runningValue": "0", "valueSet": true, "restartNeeded": true, "off": "0", "suggested": "2"
  }, {
    "key": "IsbnLookup:GoogleBooksApiKey", "group": "isbnLookup", "kind": "secret", "apply": "live", "min": 0, "max": 200,
    "value": "", "source": "container", "containerValue": "", "containerSet": true,
    "runningValue": "", "valueSet": true, "restartNeeded": false
  }],
  "restartNeeded": true,
  "serverTime": "21:40", "serverTimeZone": "+01:00"
}
```

- `key`: the configuration key below `StripWolf:` (environment variable `StripWolf__` + the key with `:` as `__`).
- `group`: `scanning`, `conversions`, `reading`, `uploads`, `accounts`, `apps`, `memory`, `isbnLookup`, `ocr`.
- `kind`: `integer` and `bytes` (whole numbers from `min` to `max`), `boolean` (`true`/`false`), `text`, `url` (absolute http(s),
  no user, query or fragment), `secret` (never sent back), `sourceList` (comma separated catalogues: `DNB`, `BNF`, `KB`, `LOC`,
  `OPENLIBRARY`, `GOOGLEBOOKS`), `sourceMap` (lines `978-90: KB, OPENLIBRARY`; `NONE` asks nobody), `choice` (one of the setting's `choices`, any case;
  `choices` is left out for every other kind), `timeRange` (a stretch of every day, `HH:mm-HH:mm` in the server's time zone, over
  midnight when it ends before it starts; empty: none). `max` is the longest text for texts.
- `off`: the value that switches the setting off or leaves it to the server (`0`, `100` for `CpuLimitPercent`, empty for a time slot),
  allowed besides `min` to `max`, with `suggested`, the value to propose when it is switched on. `needs`: the key of the setting that must
  be on for this one to count. `notAbove`: the key of the setting whose number this one must not exceed while both are on. Each is null
  when there is none.
- `apply`: `live` (in effect at once) or `restart` (at the next start).
- `value`: the value now, as text; `source`: `default` (built in), `container` (the container's configuration) or `override`
  (saved here); `containerValue`: the value without an override.
- `runningValue`: what the running server uses; `restartNeeded`: it differs from `value` until a restart.
- `serverTime`, `serverTimeZone`: the server's time of day now and its offset from UTC, the clock a `timeRange` follows.
- For a secret, `value`, `containerValue` and `runningValue` are always empty; `valueSet` and `containerSet` tell whether there is one.

### PUT admin/settings

```json
{ "values": { "ScanWorkers": "3", "UploadMaxBytes": "4294967296", "IsbnLookup:GoogleBooksApiKey": "AIza..." }, "reset": ["SessionHours"] }
```

Saves `values` (they win over the container's) and removes the saved values of `reset` (the container's apply again); keys are
matched ignoring case. All or nothing: an unknown key, an invalid value or a key in both lists changes nothing and answers **400**
with the reason. An empty text clears a `text`, `url` or `secret` setting (a saved empty value, so a key the container sets is not
used either; reset to use it again). A value equal to the container's is saved too. Answers like `GET admin/settings`.

## Task progress

How far a library scan or analysis is, for admins (who start them). The scanner counts as it goes (no cost per book beyond a few
counters); speed and ETA are computed when someone asks.

### GET admin/tasks/progress

Admins (**403** otherwise), `Cache-Control: no-store`:

```json
{
  "scans": [{
    "libraryId": "0SG4X9P7Q1AB2", "kind": "SCAN", "phase": "ANALYZING", "running": true,
    "filesFound": 12408, "filesCompared": 12408, "booksTotal": 640, "booksDone": 212,
    "booksAdded": 590, "booksChanged": 50, "booksDeleted": 3, "seriesDeleted": 0, "errors": 1,
    "bytesDone": 7340032000, "startedAt": "2026-12-11T18:02:11Z", "endedAt": null, "elapsedSeconds": 95.4,
    "booksPerSecond": 3.4, "bytesPerSecond": 118489088, "etaSeconds": 126, "throttled": false, "workers": 4,
    "booksIgnored": 2, "conversionsWaiting": 0, "conversionsRunning": 0, "conversionsDone": 0, "conversionsFailed": 0,
    "barcodesTotal": null, "barcodesDone": 0, "barcodesFound": 0,
    "conversionBook": null, "conversionPagesDone": 0, "conversionPagesTotal": 0,
    "conversionsElapsedSeconds": null, "conversionSecondsPerBook": null, "conversionsEtaSeconds": null
  }],
  "tasksPending": 3,
  "conversionsWaiting": 12,
  "conversionRunning": true,
  "libraries": null,
  "backgroundPausedSince": null,
  "heat": {"level": "NORMAL", "celsius": 61.0, "sensor": "coretemp Package id 0", "slowAt": 75, "pauseAt": 85, "coolDown": 5, "since": null, "stepBackSeconds": 30, "stepsBackInSeconds": null},
  "tasks": null
}
```

Query: `libraries=true` adds `libraries`, one entry per library the admin can see (else `null`), and `tasks`:

```json
"libraries": [{
  "libraryId": "0SG4X9P7Q1AB2",
  "conversionsWaiting": 11, "conversionsRunning": 1, "conversionsFailed": 1,
  "convertible": 240, "converted": 227, "notPreConverted": 0,
  "ignored": 14, "needsALook": 2, "failed": 1,
  "conversionsStartAfter": null
}]
```

`tasks` (with `libraries=true`, else `null`) lists what `tasksPending` counts: the running tasks first, then the waiting ones in the
order their worker lane takes them (by tier, library priority and, in the lowest tier, the search order), so an admin can see what
the server is busy with. Tasks of libraries the admin cannot see are left out.

```json
"tasks": [
  { "type": "LookupIsbn", "libraryId": "0SG4X9P7Q1AB2", "running": true, "paused": false, "waitingFor": null },
  { "type": "ReadBarcodes", "libraryId": "0SG4X9P7Q1AB3", "running": true, "paused": false, "waitingFor": "CONVERSIONS" },
  { "type": "Maintenance", "libraryId": null, "running": false, "paused": false, "waitingFor": null }
]
```

- `type`: the task's type, the names of the `TaskQueueStatus` event: `ScanLibrary`, `ScanChanges`, `ScanTest`, `AnalyzeLibrary`,
  `AnalyzePending`, `AnalyzeSeries`, `RefreshMetadata`, `RefreshSeriesMetadata`, `EmptyTrash`, `HashLibrary`, `ConvertLibrary`,
  `ReadBarcodes`, `HashPages`, `ReadPanels`, `ReadIsbnText`, `LookupIsbn`, `Maintenance` (more may come: show an unknown one as a task).
- `libraryId`: the library it works on, `null` for a task of the whole server.
- `running`: taken by a worker lane (while the background work is paused a taken task waits for the resume).
- `paused`: taken by a worker lane (`running` is `true`) but held by the admin's pause: nothing of it runs until the resume. A task
  that was running when the admin paused stays `paused: false` until its current book is done, and a task that ignores the pause
  (emptying the trash) never becomes `paused`; the browser lists the held ones under "Paused" instead of "Running now".
- `waitingFor`: `CONVERSIONS` for a barcode or text search that was taken by a worker lane (`running` is `true`) but does nothing until the
  conversions to CBZ are done, as both read the same disks; else `null`. The browser lists it under "Waiting".

`scans` holds the running scan or analysis of each library and otherwise its last finished one (for a day, in memory: a restart
forgets them), running first, only libraries the admin can see. Tracked are scans (`kind` `SCAN`, `DEEP_SCAN`), scans of the folders the file
watcher saw change (`CHANGES`, `docs/architecture.md`, "Watching libraries"), "Analyze" of a whole library (`ANALYZE`) and the barcode
search, the OCR search and the catch-up tasks (repeated pages, ACBF panels) when no other task of the library is tracked (`BARCODES`,
`OCR`, `MAINTENANCE`); analyses of single series or books, metadata refreshes and hashing are not (they count in
`tasksPending`, the number of `TaskQueueStatus`).

- `phase`, in order: `DISCOVERING` (walking the folder: `filesFound` grows, `booksTotal` is `null` because the work ahead is not
  known yet), `COMPARING` (`filesCompared` of `filesFound` compared with the database; this finds `booksAdded`, `booksChanged`
  (also books that came back), `booksDeleted` and, at its end, `seriesDeleted`), `ANALYZING` (`booksDone` of `booksTotal`: the
  new and changed books, every book on a deep scan or an analysis; each one's cover is made as part of its analysis),
  `FINISHING` (series metadata, collections, aggregates, the trash), then `DONE`, `FAILED` (for example the library folder is
  missing) or `CANCELLED` (server shutdown); `running` is `false` from then on. An analysis starts at `ANALYZING`.
- `errors`: folders or files the walk could not read, and books whose analysis ended in `ERROR` or `UNSUPPORTED` (a text EPUB is
  not an error).
- `booksPerSecond`, `bytesPerSecond` (the analyzed files' sizes): over the last 30 seconds while analyzing (`null` until two
  seconds were measured, `0` when nothing finished in the window); after the end, the average of the whole analysis.
  `etaSeconds`: the books left at the current speed, `null` when the total or the speed is not known or the task is not analyzing.
- `throttled`: someone reads right now, so the analysis takes one book at a time instead of `workers` (`StripWolf:ScanWorkers`;
  `docs/architecture.md`, "Readers before background work"); a client can say why it is slower.
- `startedAt`, `endedAt` (`null` while running) and `elapsedSeconds` (until the end once ended).
- `booksIgnored`: books this task analyzed that are out of the catalogue now (text books, files an admin ignored; see "Ignored
  files"). Unreadable and unsupported files count in `errors`.
- `conversionsWaiting`, `conversionsRunning` (0 or 1), `conversionsDone`, `conversionsFailed`: the conversions to CBZ queued for the
  library after this task (into the write folder or ahead of time into the cache, `docs/architecture.md`, "PDF and EPUB").
  Conversions of the library that still wait from an earlier pass count for the newest task, and a job that turns out to have
  nothing to do (converted meanwhile, superseded, the cache share full) leaves the counts. A finished task keeps counting while
  its conversions run, so `running` `false` with `conversionsWaiting` > 0 is normal. Conversions requested by readers or "convert
  now" are not counted here (they are in the library's `conversionsWaiting` below).
- `conversionBook`, `conversionPagesDone`, `conversionPagesTotal`: the book being converted now (counted for this task; `null`, 0, 0
  when none is; the pages total is 0 until the conversion read them). Each page written changes the progress, so it is pushed at
  most once a second like a running scan. `conversionsElapsedSeconds`: from the first conversion counted here until the last one
  ended (or now while some wait or run; `null` before one started). `conversionSecondsPerBook`: the average time of a converted
  book (failed ones do not count; `null` before the first). `conversionsEtaSeconds`: the waiting books at that average plus what
  is left of the running one by its pages (`null` when there is no average yet or nothing is left).
- `barcodesTotal`, `barcodesDone`, `barcodesFound`: the search for ISBN barcodes on the covers (library option
  `importBarcodeIsbn`, `docs/architecture.md`, "Barcodes") for the whole library, from the stored results: books searched already
  (by earlier tasks too) plus books still to search, books searched, books whose ISBN came from a barcode. A rescan or a moved
  file does not start the counts again (a result belongs to the book, which a move keeps); a deleted book leaves them, a new one
  adds to the books to search. A new task of the library takes them over from its last one, and every run of the search (also
  one with nothing to read, queued after each scan) counts them again from the database. `barcodesTotal` is `null` until then
  (for example after a restart). Like conversions, a finished task keeps counting. When the library has no tracked task, the
  search is a task of its own with `kind` `BARCODES` and `phase` `ANALYZING` until it is `DONE`. The search gives way to every
  other task, so it can stop and be continued later.
- `ocrTotal`, `ocrDone`, `ocrFound` (after `conversionsEtaSeconds`): the same for the OCR search of imprint pages (library option
  `importOcrIsbn`, `docs/ocr.md`), which runs after the barcode search; a task of its own has `kind` `OCR`.
- `barcodesUpcs`, `ocrUpcs` (after `throttledByAddress`): of the books searched by the barcode search and by the OCR, those without an ISBN that got an
  issue UPC with its add-on (`docs/ocr.md`, "Finding UPCs"), counted like the ISBNs.
- `maintenanceEtaSeconds` (last): seconds until the running catch-up task (`maintenance`) is done, at its average speed since it
  started or last resumed (it gives way to other work and resumes later, counting from there); `null` while none runs and during
  its first 10 seconds or 3 books.
- `maintenance`, `maintenanceDone`, `maintenanceTotal` (after `ocrFound`): the catch-up task of the library that runs now,
  `PAGE_CHECKSUMS` (page checksums from the archives' entry lists, for the repeated pages), `PAGE_HASHES` (hashing the repeated
  pages, counted in books), `PANELS` (ACBF panels) `FILE_DETAILS` (writing details into the files), `WIDE_COVERS` (cropping wide covers), `OUTDATED_COVERS` (making covers again whose first page is skipped now, or no longer), `PLAIN_NAMES` (renaming stored CBZs of older versions to `Book.cbz`), `REPLACE_ORIGINALS` (replacing the originals of converted books), `MOVE_INTO_LIBRARY` (moving books from the write folder into the root), `ARRANGE_FILES` (arranging files into folders) or `CHECK_AGAIN` (the files of
  `POST admin/ignored/check-again`; an admin asked for these, so not at the lowest priority), with the books it has to go through and has done; `null`, 0, `null` when
  none runs. They read books analyzed before the server stored this (a scan stores it for new books) and can take hours on a
  large library, so they are shown. A task of its own has `kind` `MAINTENANCE`. They run after the barcode search and before the
  OCR (`docs/architecture.md`, "Barcodes").
- `throttledByClient`, `throttledByUser`, `throttledByAgent`, `throttledByRequest`, `throttledByAddress` (after `maintenanceTotal`): while
  `throttled`, the latest request that slows the analysis down: how it signed in (`browser`, `apiKey`, `basic` or `anonymous`), the
  user's e-mail (`null` when not signed in), the first product of its `User-Agent` (`null` for browsers) and its method and path
  without the query (at most 160 characters) and its IP address; all `null` when not throttled. The libraries page shows them under the "slowed down"
  chip.
- Top level `conversionsWaiting`, `conversionRunning`: the whole conversion queue (details: `GET admin/conversions`).
- `libraries` (only with `libraries=true`; a few queries per library, so the library list asks for it when it opens and every few
  seconds while conversions go on, and nothing else does):
  - `conversionsWaiting`, `conversionsRunning`, `conversionsFailed`: the library's jobs of every kind in the queue (in memory) and
    its recent failures (the list of `GET admin/conversions`; a retry or a restart clears them).
  - `convertible`: the books the server converts after a scan with the library's options: into the write folder
    (`convertToCbz` with a working write folder or writable root) the comic and unclassified PDFs, comic EPUBs, solid archives with
    `convertSolidArchives` and text PDFs with `convertTextBooks`; otherwise, with `StripWolf:ConvertOnScan`, ahead of time the comic
    PDFs and EPUBs, solid archives and text PDFs with `convertTextBooks` and `includeTextBooks` (unclassified PDFs wait for a
    reader); none when neither applies. Books superseded by an upload are not counted.
    `converted`: of those, the books with a CBZ of their current file (a library conversion, or a CBZ in the converted cache). One
    indexed query over the library's convertible books and an in-memory lookup per book; no file is touched.
  - `notPreConverted`: books not converted ahead of time because the pinned share of the converted cache is full.
  - `ignored`, `needsALook`, `failed`: the library's entries on the ignored files list, as `GET admin/ignored/summary` counts them.
  - `conversionsStartAfter`: the conversions after a scan are queued by a low-priority task that runs only after the scan's other
    work, so for a while `convertible` > `converted` with nothing waiting. Meanwhile this says what comes first: `HASHING` while
    the library's files are hashed or wait to be (`hashFiles`; it reads every file in full, so on a large library it takes the
    longest), `TASKS` for any other task ahead; `null` when no such task waits.

- `backgroundPausedSince` (after `libraries`): when an admin paused the background work (`POST admin/tasks/pause` below), `null` while it
  runs.
- `heat`: what the temperature guard does (the `temperature.state` of `GET admin/server`): at `SLOW` the background work runs one book
  at a time with rests, at `PAUSED` it waits like for an admin's pause, without `backgroundPausedSince` (there is nothing to resume: it
  goes on by itself once the server has cooled down). `null` without a guard.

The same `ScanProgressDto` is pushed on the event stream as **`StripWolfScanProgress`** (`GET /api/stripwolf/v1/events`), to admins who can
see the library: when an admin connects (running scans), about once a second while a scan runs (at most once per flush of the
event hub), once when it ends, and again whenever the conversion counts of a finished task change. Nothing is computed while no admin listens. Komga clients ignore the event (see
`docs/komga-compatibility.md`, "Server-sent events").

### POST admin/tasks/pause, POST admin/tasks/resume

Admins (**403** otherwise); **204** with no body, also when nothing changes (pausing twice keeps the first time). Pausing stops the
server's own background work without cancelling or forgetting any of it, for whatever reason an admin has (the NAS is busy with a
backup, the disks should sleep, a big copy into a library is not finished yet):

- the task worker takes no new background task: scans (also the scheduled ones, those at startup and those of the file watcher),
  analyses, metadata refreshes, hashing, the barcode and OCR searches and the ISBN lookup wait in the queue (`tasksPending`). What
  an admin asks for on one library, series or comic still runs at once: emptying the trash, "Read again" of a book's OCR, Analyze
  and Refresh metadata of one series or book (also "Check again" of one ignored file) and writing one series' details into its
  files (`docs/architecture.md`, "Admin quick actions do not queue behind background work");
- a running scan or analysis stops before its next book (the books being analyzed finish), hashing before its next file; the barcode
  and OCR searches and the ISBN lookup stop before their next book and queue themselves again, as when other work comes first;
- the conversion worker starts no library or ahead-of-time conversion (the running one finishes); conversions someone asked for or
  reads still run.

Reading, browsing, downloads, uploads (stored and listed at once, analyzed after the resume) and the StripWolf app's sync are not paused. The
pause is saved in the database and survives a restart: the startup work is queued but waits. `POST admin/tasks/resume`
lets everything go on where it stopped. `GET admin/tasks/progress` and `GET admin/conversions` say since when the work is paused
(`backgroundPausedSince`); the browser shows it on the Libraries page and on a library's Overview and Conversions tabs, with the buttons to pause and resume.

## Scan speed

Admins only. How fast scans of a library read and analyze books, and a test that measures which settings are fastest for its
disks (the browser's "Scan speed" page per library; how the test works: `docs/scan-speed.md`).

| Request | Answer |
|---|---|
| `GET admin/libraries/{id}/scan-settings` | **200** `{"workers": 4, "diskReads": 4, "readKilobytes": 1024}`: what the library's scans use now, each from the library field (`scanWorkers`, `scanDiskReads`, `scanReadKilobytes`) or else the server setting; `diskReads` is spelled out (no limit = as many as `workers`) |
| `GET admin/libraries/{id}/scan-history?size=50` | **200** `[ScanHistoryEntryDto]`, newest first (at most 100 are kept per library): every finished scan, deep scan, analysis (not the one of the books that uploads and imports stored), scan of watched changes that analyzed books, and every measured run of a scan test (`kind` `TEST`, with `testId` and `testStep`) |
| `GET admin/libraries/{id}/scan-test` | **200** `ScanTestDto`: the library's latest test (queued, running or ended); **204** when none ran since the server started |
| `POST admin/libraries/{id}/scan-test` (optional JSON `{"sampleSize": 100}`, 5 to 1000) | **202** `ScanTestDto` (state `QUEUED`); **409** when a test of any library is queued or running (two would share the disks) |
| `DELETE admin/libraries/{id}/scan-test` | **204**: the queued or running test is cancelled; **404** when there is none |
| `GET admin/libraries/{id}/identification-test` | **200** `IdentificationTestDto`: the library's latest barcode and OCR test (queued, running or ended; scan-speed.md "Barcode and OCR test"); **204** when none ran since the server started. `state` and `problem` as for a scan test, plus the problem `INTERRUPTED` (other work came first or an admin paused); `runs` hold one entry per measured speed (`speed`, `workers`, `ocrWorkers`, `readAhead`, `books`, `barcodeSeconds`, `ocrSeconds`, `seconds`, `booksPerMinute`, `cpuSeconds`, `peakMemoryBytes`, `found`, `slowed`); while it runs `runningSpeed`, `runningReadAhead`, `runningPhase` (`BARCODES` or `OCR`) and `runningDone`; once done `recommendedSpeed`, `recommendedReadAhead` and `gainPercent` against `currentSpeed` and `currentReadAhead`; `ocr` false when the runs have no OCR pass (the library does not read imprint pages, or the OCR cannot run), `readAheadSupported` false where read-ahead is not measured (not Linux) |
| `POST admin/libraries/{id}/identification-test` (optional JSON `{"sampleSize": 40}`, 5 to 500) | **202** `IdentificationTestDto` (state `QUEUED`); **400** for a bad sample size; **409** when an identification test of any library is queued or running. Nothing is stored and no setting changes: apply the recommendation with `PUT admin/settings` (`IdentificationSpeed`, `IdentificationReadAhead`) |
| `DELETE admin/libraries/{id}/identification-test` | **204**: the queued or running test is cancelled; **404** when there is none |
| `POST admin/libraries/scan-test` (JSON `{"library": LibraryCreationDto, "sampleSize": 100}`) | A test of a library that is not created yet: `root` and `writePath` are checked like `POST admin/libraries` does (the name may be empty), the sample is every n-th book file the walk of those folders finds (with `scanDirectoryExclusions`, `scanCbx`, `scanPdf`, `scanEpub`), runs start from the body's `scanWorkers`, `scanDiskReads`, `scanReadKilobytes`. **202** `ScanTestDto` with an empty `libraryId`; **400** for a bad folder or sample size; **409** when a test is queued or running. Nothing goes into a scan history; `NO_BOOKS` means the folders hold no book files |
| `GET admin/libraries/scan-test/{testId}` | **200** `ScanTestDto` of that test; **404** when it is unknown (only the latest test of a new library is kept) |
| `DELETE admin/libraries/scan-test/{testId}` | **204**: cancelled; **404** when it is not queued or running |

`ScanHistoryEntryDto`: `kind` (`SCAN`, `DEEP_SCAN`, `ANALYZE`, `CHANGES`, `TEST`), `outcome` (`DONE`, `CANCELLED`, `FAILED`),
`startedAt`, `seconds` (the whole task), `analysisSeconds` (the part that read and analyzed books: what the settings change),
`filesFound`, `booksAnalyzed`, `bytesRead`, `errors`, `cpuSeconds` (processor time of the whole server meanwhile), `workers`,
`diskReads` (0: no limit), `readKilobytes`, `hashFiles`, `slowed` (readers used the server, a conversion ran or an admin paused
the background work meanwhile: the speed says less), `bytesPerSecond` and `booksPerSecond` of the analysis.

`ScanTestDto`: `state` (`QUEUED`, `RUNNING`, `DONE`, `CANCELLED`, `FAILED` with `problem` `NO_BOOKS`, `UNAVAILABLE`,
`LIBRARY_GONE` or `ERROR`), `sampleSize`, `books` and `sampleBytes` of the sample, `current` (the settings in use when it was
queued), `runs` (`step` `CURRENT`, `DISK_READS`, `WORKERS` or `READ_SIZE`, `settings`, `seconds`, `books`, `bytes`,
`cpuSeconds`, `slowed`, `reused`: the same settings were measured before in this test, `bytesPerSecond`, `booksPerSecond`;
`kernelSeconds`: the part of `cpuSeconds` spent in the operating system; `readSeconds`, `analysisSeconds` and `coverSeconds`: how
long the whole-file reads, the analyses and the covers took, each added up over all books, so with several workers more than `seconds`),
`running`, `runningStep` and `runningBooksDone` while a run goes, `recommended` and `gainPercent` once done (`recommended`
equals `current` when nothing was at least 5 % faster), `cacheDropped` (false where the server cannot drop files from the file
cache: not Linux). To apply a recommendation, `PATCH admin/libraries/{id}` with `scanWorkers`, `scanDiskReads` and `scanReadKilobytes`.

## Ignored files

The catalogue is for comics. Text books (`contentKind` `TEXT`) are kept out of it unless their library has `includeTextBooks`
(`docs/komga-compatibility.md`): they are absent from every list, search, count, read list, collection and from `sync` (a book
that becomes ignored arrives in `deleted.books`, a series that only holds ignored books in `deleted.series`; both come back as
changes when included). By id only admins reach them: the book, its cover, its page list, pages and page thumbnails, its panels,
its read lists and its read progress (so the browser's book page and reader open them from the list below; the Komga API keeps
them out for everyone). Admins see these files, and the ones that need a look, on a list and can
override the decision per file. All endpoints below need the `ADMIN` role (**403** otherwise) and see only the libraries the
admin's own access covers (an id outside it is **404**).

Reasons (`reason`):

| Reason | In the catalogue | Meaning |
|---|---|---|
| `TEXT_BOOK` | no | a PDF or EPUB of text, library without `includeTextBooks` |
| `IGNORED_BY_ADMIN` | no | an admin chose "Ignore" for the file |
| `NEEDS_A_LOOK` | yes | a PDF or EPUB the classification could not decide (`UNKNOWN`) |
| `UNREADABLE` | yes | analysis failed (`media.status` `ERROR`) |
| `DAMAGED_PAGES` | yes | the book can be read, but some of its pages are damaged or its archive ends too early; `detail` names the pages (`docs/architecture.md`, "Damaged pages") |
| `ENCRYPTED` | yes | a password-protected PDF |
| `UNSUPPORTED` | yes | a file the server cannot show (`media.status` `UNSUPPORTED`) |
| `INCLUDED` | yes | an admin chose "Treat as comic"; listed so it can be undone |

A failed or unclassified file disappears from the list once an admin decides (include or ignore).

### GET admin/ignored

Query: `library_id` (optional), `reason` (optional, one of the above, else **400**), `search` (part of the relative path, case
insensitive, at most 200 characters), `page`, `size` (default 20, at most 2000). Ordered by library name, then path. Answers a
Komga page (`Cache-Control: no-store`) of:

```json
{
  "id": "0SG4XXGXSPHTY", "libraryId": "0SG4X9P7Q1AB2", "libraryName": "Comics", "path": "Novels/Night Train.epub",
  "name": "Night Train", "size": 412337, "format": "EPUB", "mediaStatus": "UNSUPPORTED", "reason": "TEXT_BOOK",
  "detail": null, "contentKind": "TEXT", "override": null,
  "firstSeen": "2026-12-01T08:15:30Z", "lastSeen": "2026-12-10T03:00:12Z", "inCatalogue": false,
  "lastRead": "2026-12-01T08:15:41Z", "check": null, "pagesCount": 0, "thumbnailId": null, "samples": null
}
```

`id` is the book id (download with `GET /api/stripwolf/v1/books/{id}/file`); `detail` explains a failure in words (Komga's comment codes such
as `ERR_1002` translated), followed by what exactly went wrong where the analysis knows it: the exception and the archive entry the
reader was at, or the pages that could not be read and why (stored in `media.comment_detail`, never part of the Komga API); `override` is `INCLUDE`, `IGNORE` or `null`; `lastSeen` is the end of the library's last scan.
`lastRead` is when the file was last read (analyzed), so after a "Check again" it says when that check ran. `check` is the state of
a requested re-read (`POST admin/books/{id}/analyze`): `QUEUED` (waits; a single "Check again" runs ahead of the background work, a "Check all again"
behind it), `RUNNING`, `PAUSED` (a "Check all again" that waits because an admin paused the background work), or `null` when none waits or runs. Pressing "Check again" again while one waits or
runs queues nothing more. `pagesCount` is the number of pages the analysis found (0 for an unreadable file or a text EPUB
without pages); `thumbnailId` is the book's selected cover (`GET books/{id}/thumbnail?v=<thumbnailId>`), or `null` while it has
none. The browser keeps showing that state on the row until the check ran, then "Checked again …: still
failing" when the file is still broken, or a note that it can be read now when it left the list.

`samples` says why a PDF needs a look (or is a text book): the pages the classification looked at (up to ten, spread over the
book, see `docs/architecture.md`, "PDF and EPUB"), in page order, each
`{ "page": 1, "kind": "TEXT", "pictures": 100, "fitted": false, "letters": 1297, "wideLines": 9 }`: `kind` what the page looked
like (`COMIC`, `TEXT`, `UNKNOWN`), `pictures` how much of the page pictures cover in percent (0 to 100), `fitted` whether one
picture fills the page's height or width, `letters` the visible characters of text on it (an invisible OCR layer does not count),
`wideLines` its visible text lines across 40 % of the page or more (running text; a covered page with at most two is lettered, a
comic page). Stored in
`media.content_samples` by the analysis; `null` for other files and for PDFs analyzed before it was kept ("Check again" fills it).

### POST admin/ignored/check-again, POST admin/ignored/{id}/check-again

"Check again": reads files of the list again with today's rules, e.g. after an update improved how PDFs are classified (scans fitted to
a page with margins, invisible OCR text) or after a repair. `POST admin/ignored/check-again` takes the filters of `GET admin/ignored`
(`library_id`, `reason`, `search`; **400** for an unknown reason) and queues every listed file the server sorted by itself: reasons
`NEEDS_A_LOOK`, `TEXT_BOOK`, `UNREADABLE`, `DAMAGED_PAGES`, `ENCRYPTED`, `UNSUPPORTED` without an admin's decision (`IGNORED_BY_ADMIN` and
`INCLUDED` stay as they are). `POST admin/ignored/{id}/check-again` queues one file (**404** when the caller cannot see it); unlike
`POST admin/books/{id}/analyze` it also reaches a text book kept out of the catalogue. A list is read by
one background task per library (`CheckFilesAgain` in `admin/tasks/progress`, with the files left in the library's `maintenance`
`CHECK_AGAIN`); one file alone is read at once. A file that waits or is read already is not added again (`check` shows its state). A PDF whose CBZ the library stored (`convertToCbz`, write folder or writable
root) gets that CBZ made again after the re-read, since it was made with the rules of its time (page margins, picture crop): the
stored CBZ is marked outdated (the book is presented as its PDF until then) and the library's conversion, which runs after the
analyses, overwrites it. Answers **200** `{"queued": 12, "reconverting": 3}`. A file the new rules accept leaves the list (a PDF that
needs a look or a text book becomes a comic); the browser then notes that it is no longer listed, or "Checked again …: no change".

### GET admin/ignored/summary

`{"ignored": 2, "needsALook": 1, "failed": 0, "reasons": {"TEXT_BOOK": 2, "IGNORED_BY_ADMIN": 0, ...}}`: `ignored` counts the files
out of the catalogue, `needsALook` and `failed` the ones that still need a decision (a library's page shows the sum of these two on
its tab). `library_id` counts one library.

### POST / DELETE admin/ignored/{id}/include, POST / DELETE admin/books/{id}/ignore

`POST admin/ignored/{id}/include` treats the file as a comic: it joins the catalogue at once (its series appears, sync sends it).
`POST admin/books/{id}/ignore` takes any book out of the catalogue. `DELETE` on either removes the decision, and the automatic one
applies again. The decision is stored by library and path relative to the library root, so it survives rescans, re-analysis and a
changed or re-added file; it goes with the library. **204**, or **404** for an unknown id.


## Remote servers

One list of the remote Komga and StripWolf Servers this server reads from, with their addresses and sealed API keys
(`docs/imports.md`, "Import from a remote server"): the sync uses the servers whose `sync` is on, the page "Import from a remote server" picks books on any
of them. A remote server is the same record as a sync remote (the same id), so `admin/remotes/...` and `admin/remote-servers/...`
name the same servers; `GET admin/remotes` lists only those that sync. Every endpoint below needs the `ADMIN` role (**403**
otherwise); a remote that cannot be read is **502** with the remote error code in the message (as under "Remote sync").

### GET admin/remote-servers, POST admin/remote-servers

`GET` lists every remote server: `[{"id", "name", "kind", "url", "keyHint", "sync", "createdDate", "lastModifiedDate"}]`. `POST`
adds one: `{"name", "kind": "KOMGA" | "STRIPWOLF", "url", "apiKey", "sync": false}` (the same rules as `POST admin/remotes`; its sync
settings start empty, so nothing is synced until its libraries are mapped on the Sync page). Answers the server, **400** for
invalid fields. Use `POST admin/remotes/test` to check a server before saving.

### GET / PATCH / DELETE admin/remote-servers/{id}

`PATCH` with the body of `POST` changes the name, kind, address, key (empty: keeps the stored key) and whether it syncs; its sync
settings stay. `DELETE` removes the server like `DELETE admin/remotes/{id}`, and also forgets its picks that are not downloaded yet
(a running download stops). **404** for an unknown id.

### GET admin/remote-servers/{id}/libraries

The libraries the server offers to the stored key: `[{"id", "name"}]` (StripWolf: the shared ones the key's user sees).

### GET admin/remote-servers/{id}/series

Query: `libraryId`, `search` (part of the title, at most 200 characters), `cursor` (the previous page's `next`), all optional.
Answers `{"content": [{"id", "libraryId", "title", "books"}], "next": "…"}` (Komga: `POST /api/v1/series/list`; StripWolf:
`GET sync-source/series`).

### GET admin/remote-servers/{id}/series/{seriesId}/books

The books of one remote series (Komga: `GET /api/v1/series/{id}/books`, by number; StripWolf: `GET sync-source/books?seriesId=`, by
file name), each with what became of it here: `[{"id", "seriesId", "fileName", "size", "title", "number", "isbn", "status",
"import", "local"}]`. `title` and `number` come from Komga's book metadata ("" and `null` from a StripWolf Server); `status` is `NEW`,
`IN_LIBRARY` (this server has it: a checksum both servers know the book by, the same ISBN, or a file of the same name and size, in any library),
`SAME_NAME` (this server has it in another file: a book of the same series, number and title, `docs/imports.md`; `local` is that book,
`{"id", "libraryId", "fileName"}`, else `null`) or `PICKED` (`import` is the newest pick, `RemoteImportDto` below).

### GET admin/remote-servers/{id}/series/{seriesId}/thumbnail, GET admin/remote-servers/{id}/books/{bookId}/thumbnail

The remote's cover of a series or book, read through this server so the key never reaches the browser (Komga:
`/api/v1/series|books/{id}/thumbnail`; StripWolf: `sync-source/series|books/{id}/thumbnail`). Only images of at most 2 MiB (no
SVG); `Cache-Control: private, max-age=3600`. **404** when the remote has none or cannot be read.

## Import from a remote server

Books picked on a remote server are downloaded, one at a time and at most at the sync's download speed limit, into the import folder
of a library, into a folder named after their series, and imported from there like any file put there (`docs/imports.md`). Every
endpoint needs the `ADMIN` role.

### GET admin/imports/remote/targets

The libraries books can be imported into (those with an import folder): `[{"libraryId", "name", "problem", "problemCode",
"problemLibrary"}]`; what is wrong with the import folder now, as in `GET admin/imports/folders`, `null` when it works.

### GET admin/imports/remote, POST admin/imports/remote

`GET` (`?remoteId=` one server, `?libraryId=` one library, `?state=` some states, comma separated, **400** for an unknown one; `size`
default 100, at most 500) lists the picks: the failed ones, the running download, those that wait in the order they are downloaded,
then the downloaded ones, newest first:
`[RemoteImportDto]` = `{"id", "remoteId", "remoteBookId", "libraryId", "series", "fileName", "size", "state", "error", "path",
"bytes", "createdDate", "endedDate"}`; `state` is `QUEUED`, `DOWNLOADING` (`bytes` so far), `DOWNLOADED` (`path` relative to the
import folder; the import list shows what became of it) or `FAILED` (`error`). Picks that ended are kept 30 days.
`POST` picks books: `{"remoteId", "libraryId", "seriesId", "bookIds": ["…"]}` (1 to 500 ids). The books are read from the remote
again: ids that are not in that series are left out, names and sizes never come from the request; books that wait or download
already are not picked twice. Answers the new picks; **409** when the library has no import folder, **404** when none of the ids
is in the series.

### GET admin/imports/remote/counts

How many picks are in each state (`?libraryId=` one library): `{"failed", "downloading", "queued", "downloaded", "toDecide"}`.
`toDecide` counts the files in the import folders that need a decision (`GET admin/imports`), however they got there.

### POST admin/imports/remote/{id}/retry, DELETE admin/imports/remote/{id}

`retry` queues a failed pick again (**409** for any other state). `DELETE` forgets a pick (**204**): one that waits is not
downloaded, a running download stops and its partial file is deleted; a downloaded file stays in the import folder.

## Remote sync

Copies the books this server lacks from another server (a friend's Komga or StripWolf Server) into local libraries. Design,
matching rules and defaults: `docs/remote-sync.md`. Every endpoint below needs the `ADMIN` role (**403** otherwise). A remote that
cannot be read while answering (`libraries`, `series`) is **502** with the remote error code in the message: `UNREACHABLE`,
`UNAUTHORIZED` (the remote refused the key), `FORBIDDEN` (the key's user lacks `FILE_DOWNLOAD` on Komga or `SERVER_SYNC` on
StripWolf), `NOT_STRIPWOLF` (kind `STRIPWOLF`, but the remote is not a StripWolf Server), `IS_STRIPWOLF` (kind `KOMGA`, but the
remote is a StripWolf Server: add it as `STRIPWOLF` so its own permissions apply), `BAD_ANSWER`, `NOT_FOUND`, `HTTP_ERROR`.

### GET admin/remotes, POST admin/remotes

`GET` lists the remotes that sync (`SyncRemoteDto`, the newest run in `lastRun`, live while it runs; servers kept only for imports
are listed under "Remote servers"). `POST` adds one (it syncs; an optional `"sync": false` adds it for imports only):

```json
{ "name": "Jan's Komga", "kind": "KOMGA", "url": "https://komga.example.net", "apiKey": "…", "libraryId": null,
  "scheduleHours": 24,
  "libraries": [ { "remoteLibraryId": "0AB1", "name": "Nederlands", "localLibraryId": "0SG4X9P7Q1AB2" },
                 { "remoteLibraryId": "0AB2", "name": "Manga", "localLibraryId": null } ],
  "keepInTarget": false, "reviewAll": false, "skipLabels": ["kids"], "tagLabel": "from jan" }
```

`kind` is `KOMGA` or `STRIPWOLF`; `url` absolute http(s) without user info, query or fragment; `scheduleHours` 0 (by hand only),
1, 6, 12, 24 or 168. `libraries` maps each remote library to a local library (`null`: not synced); on a `PATCH` it replaces the
stored mapping, and `null` (absent) keeps it. `libraryId` is where remote libraries without a mapping (added later on the remote)
go, `null`: not synced until mapped. Every local library named needs a write folder or a writable root (**409** otherwise).
`keepInTarget`: books never join a series of another local library; `reviewAll`: every new series waits for a decision;
`skipLabels` (at most 50, stored trimmed and in lower case): remote series with one of these labels are not synced; `tagLabel`: put
on series a sync creates. Older clients may still send `excludedLibraryIds` without `libraries`: those remote libraries are then
mapped to "not synced". The answer (`SyncRemoteDto`) carries the same fields, `libraries` with `isNew` (not mapped by an admin yet),
`excludedLibraryIds` (the libraries mapped to none) and `waiting` (series waiting for a decision). The API key is stored sealed (AES-GCM with a key
derived from the server secret) and never shown again: answers carry only `keyHint` (its last four characters). Answers the saved
remote, **400** for invalid fields.

### POST admin/remotes/test

`{"kind", "url", "apiKey", "remoteId"}`: checks a remote before or after saving (an empty `apiKey` with `remoteId` uses the stored
key). Always **200** with `{"ok": true, "error": null, "message": null, "libraries": [RemoteLibraryDto]}` (see `libraries` below)
or `ok: false` with the remote error code and a message.

### GET / PATCH / DELETE admin/remotes/{id}

`GET` one remote, `PATCH` with the body of `POST` (all fields; an empty `apiKey` keeps the stored key; `sync` absent keeps whether
it syncs), `DELETE` removes the remote,
its exclusions and its memory of copied books (**204**; the copied books stay, run reports stay until they age out). **404** for an
unknown id.

### GET admin/remotes/{id}/libraries

The libraries the remote offers to the stored key: `[{"id", "name", "localLibraryId", "isNew", "suggestedLibraryId"}]`.
`localLibraryId` is the mapping (`null`: none), `isNew` true while no admin mapped it, `suggestedLibraryId` a local library that can
take copies and has the same name, else the same language (`null` when none or several fit).

### GET admin/remotes/{id}/series

Query: `libraryId` (optional), `search` (optional, part of the title, at most 200 characters), `cursor` (the previous page's
`next`). Answers `{"content": [{"id", "libraryId", "title", "books", "excluded"}], "next": "…"}` from the remote (Komga: `POST
/api/v1/series/list`, StripWolf: `GET sync-source/series`), with whether each series is excluded here. Pages of up to 100.

### GET / POST admin/remotes/{id}/exclusions, POST admin/remotes/{id}/exclusions/delete

Excluded remote series are never synced. `GET` lists them (`[{"seriesId", "title", "libraryId", "createdDate"}]`), `POST` adds the
series of the body `{"series": [{"seriesId", "title", "libraryId"}]}` (at most 1000), `exclusions/delete` includes the listed
`seriesId`s again. Both answer the new list. Exclusions are stored by the remote's series id, so they survive renames on the remote.

### GET / POST admin/remotes/{id}/review

The remote series whose missing books wait for a decision (`docs/remote-sync.md`, "Where books go"), as the last run of the remote
found them: `[{"seriesId", "libraryId", "title", "books", "bytes", "reason", "targetLibraryId", "suggestedSeriesId", "candidates":
[{"id", "title", "libraryId", "libraryName", "writable"}], "updatedDate"}]`. `reason` is `OTHER_LIBRARY` (a series of that name is in
another local library only), `SEVERAL` (several local series have that name) or `ASK_ALL` (`reviewAll`). `suggestedSeriesId` null
means "a new series in `targetLibraryId`" (the mapped library).

`POST` with `{"decisions": [{"seriesId", "action", "localSeriesId", "localLibraryId"}]}` (at most 1000): `APPROVE` takes the
suggestion, `IGNORE` excludes the series, `SERIES` adds its books to `localSeriesId`, `LIBRARY` makes a new series in
`localLibraryId`. The target library must take copies (**409**); a series that does not wait is **400**. Decisions are remembered as
placements; the next run copies the books. Answers the remaining list.

### GET admin/remotes/{id}/placements, POST admin/remotes/{id}/placements/delete

Where the books of a remote series go: `[{"seriesId", "title", "localSeriesId", "localLibraryId", "automatic", "localSeriesTitle",
"localLibraryName", "createdDate"}]` (`automatic`: remembered from the first copied book; an admin's decision is never replaced by
one). Placements whose target is gone are left out (the series is placed again). `placements/delete` with `{"seriesIds": [...]}`
forgets them; answers the new list.

### POST admin/remotes/{id}/run, POST admin/remotes/{id}/cancel

`run` with optional body `{"dryRun": false}` queues a run and answers **202** with the run (`Location: /api/stripwolf/v1/admin/remotes/runs/{id}`).
A remote that already has a queued or running run answers that run instead of starting a second. Runs go one at a time across the
server. `dryRun: true` ("Check only") compares, fills the waiting list and lists the books a sync would copy, without copying. `cancel` stops the queued or running
run (**204**; **409** when there is none); books copied so far stay. A server whose `sync` is off cannot run (**409**).

### GET admin/remotes/runs, GET admin/remotes/runs/{id}

The reports. `GET admin/remotes/runs?remoteId=&before=&size=` (size default 50, at most 200) answers `{"content": [SyncRunDto],
"nextBefore": 123}`, newest first. A run carries `trigger` (`MANUAL`, `SCHEDULED`), `state` (`QUEUED`, `RUNNING`, `DONE`, `PARTIAL`
(some books failed), `FAILED`, `CANCELLED`), the dates, `seconds`, `booksSeen`, `booksPresent`, `booksExcluded`, `booksMissing`,
`booksWaiting` (missing books of series that wait for a decision), `seriesWaiting`, `newLibraries` (names of remote libraries not
synced because nobody mapped them yet), `booksCopied`, `booksFailed`, `bytesCopied`, `bytesMissing`, `error`, while running `current` (`{"series", "name", "bytes",
"size"}` of the download) and, while queued, `waitingFor`: `LOCAL_WORK` (this server still scans, analyses, hashes, converts or searches pages for ISBNs) or
`PAUSED` (background work is paused); null while it only waits for another run. `GET admin/remotes/runs/{id}` adds `books`: every copied or failed book (with `localBookId` or `error`) and,
for a dry run, every missing one (`result` `COPIED`, `FAILED`, `MISSING`) and every one found here in another
file (`SAME_NAME`, `localBookId` is that book; at most 10,000 per run). The newest 500 runs are kept.

### GET / PUT admin/remotes/settings

`{"downloadBytesPerSecond": 0, "uploadBytesPerSecond": 0, "sharedLibraryIds": []}`. The speed limits (bytes per second, 16384 to
10737418240, or 0: none)
hold server-wide: downloads for all syncs of this server together, uploads for every book file this server sends through
`sync-source` to other servers. `sharedLibraryIds` are the local libraries other StripWolf Servers may copy from (none by default).

## Sync source

What another StripWolf Server reads when it syncs from this one (kind `STRIPWOLF`). The caller's API key must belong to a user with
the `SERVER_SYNC` role (admins always have it; **403** otherwise), and only libraries that are shared in `remotes/settings` **and**
visible to that user (library access, age rating and label restrictions) are offered: a book outside them is **404**. Hidden
(superseded, ignored) books are left out. Folders are names (the series folder's last component), never server paths.
`GET capabilities` lists the feature `serverSync`.

### GET sync-source

`{"server": "StripWolf", "version": "…", "libraries": [{"id", "name", "books", "bytes"}]}`.

### GET sync-source/series

Query: `libraryId` (repeatable, optional), `search` (optional, at most 200 characters), `after` (the previous page's `next`),
`size` (default 100, at most 500). Answers `{"content": [{"id", "libraryId", "title", "books", "labels"}], "next": "…"}` by id
(`labels`: the series' labels, which the other server can skip by).

### GET sync-source/books

Query: `libraryId` (repeatable, optional), `seriesId` (optional: the books of one series), `after`, `size` (default and at most
1000). Answers `{"content": [{"id", "seriesId",
"libraryId", "seriesTitle", "folder", "fileName", "size", "hash", "isbn", "oneshot", "knownHashes"}], "next": "…"}` by id; `hash` is
XXH3-128 of the file that is sent (lowercase hex, "" until hashed; not always the book's `fileHash`, which stays when the server
writes into the file or replaces the original), `knownHashes` the other checksums the book is known by (its `fileHash` when it differs, earlier
versions, downloads; `docs/data-layer.md`, "Checksums of a book"), `isbn` ISBN-13 or "".

### GET sync-source/series/{id}/thumbnail, GET sync-source/books/{id}/thumbnail

The cover of a shared series or book (as `series/{id}/thumbnail` and `books/{id}/thumbnail`), so an admin picking books to import on
the other server sees them; **404** outside the shared libraries.

### GET sync-source/books/{id}/file

The file (`application/octet-stream`, `Content-Disposition: attachment`), sent at most at the upload speed limit. `Range:
bytes=N-` resumes (**206** with `Content-Range`; **416** past the end). Other range forms are ignored (whole file).

## Import folders

A per-library inbox for new books (`docs/imports.md`): files dropped in a library's import folder are read, identified and, when
the server is sure (or the admin decides), placed into the library (its root when that is writable, else its write folder) under the series' naming. Every endpoint below
needs the `ADMIN` role (**403** otherwise). `GET capabilities` lists the feature `imports`.

### GET admin/imports/folders

`[ImportFolderDto]`: `{"libraryId", "libraryName", "path", "mode", "counts": {"WAITING": 1, …}, "originals", "originalBytes",
"keepOriginalsDays", "problem", "problemCode", "problemLibrary", "cleanUp": [".nfo", …]}`. `originals` and `originalBytes` are the kept originals of placed files and
the cleaned-up files (in the folder's `.imported`); `cleanUp` lists the endings of the files that are no comics and are cleaned up
(`docs/imports.md`, "Files that are no comics"), empty for none; `problem` says what is
wrong with the folder right now in English, `null` when fine, and `problemCode` the same as a code:

| `problemCode` | Meaning |
|---|---|
| `MISSING` | the folder does not exist, or the server may not open it |
| `OVERLAPS_LIBRARY` | it overlaps the root or the write folder of the library `problemLibrary` |
| `OVERLAPS_IMPORT_FOLDER` | it overlaps the import folder of another library |
| `NO_WRITE_FOLDER` | the library has no write folder: files are identified, but not placed |
| `LIBRARY_UNAVAILABLE` | the library's own folder is gone |

Only with `NO_WRITE_FOLDER` the files are still looked at.

### PUT / DELETE admin/imports/folders/{libraryId}

`PUT` with `{"path": "/import/comics", "mode": "WHEN_SURE"}` sets the library's import folder (`mode` `WHEN_SURE`, the default:
place automatically when sure; `ASK`: every file waits for the admin). `"cleanUp": ["nfo", ".jpg"]` sets the endings to clean up
(at most 50; `[]` for none; left out: unchanged, the default list for a new folder; **400** for a book's ending such as `.cbz`). The path must be an existing, writable folder outside every
library root, the data folder and other import folders (**400** otherwise); **404** for an unknown library. `DELETE` removes the
import folder setting (**204**); the files in it and the import history stay untouched.

### GET admin/imports, GET admin/imports/{id}

`GET admin/imports?libraryId=&state=NEEDS_DECISION,READY&size=` (`state` comma separated, size default 200, at most 1000) answers
`[ImportItemDto]`, most recently changed first. An item carries the file (`path` relative to the import folder, `fileSize`, `fileLastModified`,
`fileHash`, `format`, `pages`, `converted`: converted to CBZ before placing, `docs/imports.md`), `state` (`WAITING`, `NEEDS_DECISION`, `READY`, `DUPLICATE`, `FAILED`, `PLACED`, `DISCARDED`, `REMOVED`: no comic, cleaned up),
`reason` (`NO_SERIES`, `SEVERAL_SERIES`, `ONE_SOURCE`, `NO_NUMBER`, `NUMBER_TAKEN`, `NAME_TAKEN`, `SAME_FILE`, `SAME_ISBN`,
`SAME_NUMBER`, `NO_FOLDER`, `NO_WRITE_FOLDER`, `ASK_MODE`, `BETTER_QUALITY`, `HELD`, `NOT_A_BOOK`, `UNREADABLE`, `PLACE_FAILED`), `detail`, the `clues` found
(`{"source", "series", "number", "title", "isbn", "detail"}` with source `COMICINFO`, `EPUB`, `FILE_NAME`, `FOLDER`, `BARCODE`,
`OCR`, `CATALOGUE`, `ADMIN`), the proposed or used `target` (`{"seriesId", "series", "folder", "fileName", "number", "title"}`),
`duplicateBookId`, `held` (set aside), and after placing `bookId`, `placedPath` (the placed file on the server), `originalKept`,
`placedDate`. A duplicate in another file (`SAME_ISBN`, `SAME_NUMBER`) carries `quality`, the file compared with the library's copy
(`docs/imports.md`, "Better copies"): `{"import": q, "library": q, "verdict": "BETTER"|"SAME"|"WORSE"|"UNKNOWN", "reason"}` with
`q` = `{"pages", "width", "height", "bytesPerPage", "mediaType", "fileSize"}` (width and height of the median page, 0 when unknown;
`null` when not measured) and reason `HIGHER_RESOLUTION`, `LESS_COMPRESSED`, `LOWER_RESOLUTION`, `MORE_COMPRESSED`, `FEWER_PAGES`,
`SAME_QUALITY`, `PDF` or `NO_SIZES`. `replacesBookId`: the library's book a better copy replaces (`READY` with `BETTER_QUALITY`) or
replaced (`PLACED`). `GET admin/imports/{id}` answers one item, **404** for an unknown id.

### GET admin/imports/{id}/operations

The journal of the item's file operations (`[{"kind": "COPY"|"MOVE"|"DELETE", "source", "destination", "date",
"undoneDate"}]`), oldest first. Undo replays it backwards.

### GET admin/imports/{id}/cover

A JPEG thumbnail of the file's first page while it waits (at most 300×450). **404** when there is none (PDF, ACBF, solid
archives, placed or gone files).

### POST admin/imports/check-now

Starts a pass over the import folders now instead of at the next tick: over all of them, or with `?libraryId=` only over that
library's. **202**.

### POST admin/imports/{id}/place

Places a waiting item. Without a body it uses the proposed `target` (**400** when there is none). With a body
`{"seriesId": "…", "newSeries": null, "number": "3", "title": "…"}` the admin decides: `seriesId` joins an existing series of the
library, `newSeries` creates a series folder by that name (a name that matches an existing series joins it). `number` and `title`
are optional and override the clues (and place the file as a book of its own, also when it was offered as a better copy). With
`{"replace": true}` a duplicate in another file replaces the library's copy (`duplicateBookId`, or its live replacement): placed in
that book's series folder, it supersedes the book, which is hidden, never changed or deleted (the other fields are ignored; **409**
for `SAME_FILE`). Without a body, a `READY` better copy replaces the book in `replacesBookId`. Answers the placed item. **409** when the item does not wait for a decision, the library has no write folder or the file
could not be placed (a file of that name exists already, the disk is full, …: the message says why, and the item keeps waiting
with that reason); **400** for invalid fields, a series of another library or no proposal and no choice.

### POST admin/imports/{id}/discard, POST admin/imports/{id}/check-again

Both work only on files still in the import folder (`WAITING`, `NEEDS_DECISION`, `READY`, `DUPLICATE`, `FAILED`; **409**
otherwise). `discard` moves the file to the import folder's `.rejected` (state `DISCARDED`; the server never deletes it).
`check-again` forgets what was found and reads the file again from the start (state `WAITING`), for example after ComicInfo.xml
was added or a catalogue answers again. Both answer the item.

### POST admin/imports/{id}/delete

Deletes the file of an item for good, for example a duplicate the library has already: a file still in the import folder (the
states above) or one set aside in `.rejected` (`DISCARDED`). The item and its journal are forgotten. Only a file inside the import
folder is deleted, never through a link. **204**; **409** for a placed item (use undo) or a link; **404** for an unknown item.

### POST admin/imports/delete?state=DUPLICATE|DISCARDED[&libraryId=]

Deletes every file of one state at once, like `{id}/delete` (only `DUPLICATE` and `DISCARDED`; **400** for any other state), of one
library or of all. A file that cannot be deleted is skipped and logged; a duplicate of better quality than the library's copy
(`quality.verdict` `BETTER`) is kept. Answers `{"deleted": n}`.

### POST admin/imports/{id}/undo

Undoes a placed item: the placed file and its book are removed and the original goes back into the import folder (copied back
from the placed file when the original was already deleted); a book the placed one replaced is shown again. The item is then set
aside (`held`), so it is not placed again by itself. **409** when the item is not placed or the placed file changed since (different hash). Answers the item.

### POST admin/imports/originals/delete

`?libraryId=` (optional, all import folders without it) deletes the kept originals of placed files and the cleaned-up files (`REMOVED`) now instead of after
`StripWolf:ImportKeepOriginalsDays` (10 days). Answers `{"deleted": 3}`. Undo still works afterwards, from the placed file.

## Find in catalogue

A series matched to a catalogue (`docs/isbn-lookup.md`, "Find in catalogue"). Every endpoint needs the `ADMIN` role (**403**
otherwise); an unknown or hidden series answers **404**.

### GET admin/series/{id}/catalogue-match/volumes

`?name=` (optional; else the series title without its year) and `?catalogue=` (`METRON` or `GCD`, the Grand Comics Database;
optional, else the one that suits the series; **400** for another) answer `{"catalogue", "catalogues", "name", "year", "canSearch",
"volumes": [CatalogueVolumeDto], "suggestedId", "matched", "unavailable"}`: that catalogue's volumes of the name, best first (at most
50); `catalogues` are those that can be asked now. A volume: `{"catalogue", "id", "name", "yearBegan", "yearEnd", "issueCount",
"publisher", "type", "binding", "language", "url"}` (the last three `null` for Metron). `year` is the year in the title or folder name ("(2016)")
or in `name`; `suggestedId` the volume that fits, or `null`; `matched` (`{"catalogue", "volumeId", "volumeName", "yearBegan",
"matchedDate", "automatic"}`) the series' volume now, or `null`; `automatic`: the server found it by itself and uses only its issue
list. For Metron without an account `canSearch` is `false` and nothing is asked;
`unavailable` lists the catalogue when it could not be asked (as in "ISBN lookup").

### GET admin/series/{id}/catalogue-match/issues

`?catalogue=` (`METRON` or `GCD`) and `?volume_id=` (digits; both required, **400** otherwise) answer `{"catalogue", "volumeId", "issueCount", "books": [SeriesMatchRowDto], "missing":
[CatalogueIssueDto], "matched", "unavailable"}` and changes nothing. A row, in the series' order: `{"bookId", "name", "number",
"title", "releaseDate", "thumbnailId", "issue", "reason", "fills", "ticked", "current"}`; `issue` (`{"id", "number", "coverDate",
"imageUrl"}`) is the volume's issue with the book's number or `null`, `reason` `NO_NUMBER`, `NO_ISSUE`, `SAME_NUMBER` or `null`,
`fills` the fields a match fills (`title`, `releaseDate`, `summary`, `authors`), `ticked` whether to match it as it is, `current`
the book's match (`{"catalogue", "volumeId", "issueId", "state", "fields", "byPerson"}`, `state` `PENDING`, `APPLIED`, `FAILED`,
`NONE` or `SKIPPED`) or `null`. `missing`: the volume's issues no book has.

### POST admin/series/{id}/catalogue-match, DELETE admin/series/{id}/catalogue-match

`POST` with `{"volume": CatalogueVolumeDto, "books": [{"bookId", "issueId"}]}` (1 to 2000 books; `issueId` `null` leaves a book out:
it is then never matched by itself) matches the series and answers `{"matched", "pending", "skipped"}`; `pending` books get their
issue's details now (a few seconds each). **400** for another catalogue than `METRON` or `GCD` or a malformed id. `DELETE` forgets the series'
volume and matches (**204**, **404** when it had none); filled details stay.

### GET admin/catalogue-covers

`?url=` an issue's `imageUrl`: the cover, fetched by the server from Metron's image host only (https, no other host, at most 4 MiB)
and answered as a small JPEG (`private, max-age=86400`); **404** for any other address or an unreadable image.

### GET admin/series/{id}/catalogue-match/titles, POST admin/series/{id}/catalogue-match/titles

For a German, French or Dutch series. `GET` answers `{"languages", "catalogues", "searchesInBackground", "looksUpDetails", "books":
[SeriesTitleRowDto]}`; `catalogues` (`DNB`, `BNF`, `KB`) is empty for a series in another language (match it by volume). A row:
`{"bookId", "name", "number", "title", "thumbnailId", "isbn", "isbnSource", "result", "candidateIsbn", "score", "searchedDate"}`:
the background title search's result (`MATCHED`, `NONE`, `SKIPPED`, `FAILED`, `null` when never searched) and its best album, also
an unsure one. `POST` with `{"books": [{"bookId", "isbn"}]}` (1 to 2000) makes those ISBNs the books' ISBNs with the source
`MATCHED`, only for books of the series without an ISBN or a code from their file or barcode, and answers `{"applied"}`.

## Missing books

The numbers series lack and the remote servers' books that fill them (`docs/missing-books.md`). Every endpoint needs the `ADMIN`
role (**403** otherwise); a series that is unknown or a one-shot is **404**.

### GET admin/missing-books

`?library_id=` (all libraries when left out) answers `{"series": […], "remotes": [{"id", "name", "problem"}], "toCheck"}`: `problem`
says why a remote did not answer (`null` when it did), `toCheck` counts the series that wait for a look-up. A series:

- `seriesId`, `libraryId`, `title`, `books` (how many are here), `first` and `last` (where it begins, its highest number);
- `missing` (numbers), `ignored` (numbers an admin ignores), `complete` (marked complete; `missing` is then empty);
- `found`: books on remotes by number, the best copy of a number first: `{"remoteId", "bookId", "number", "title", "fileName",
  "size", "importState", "importError", "remoteLibrary"}` (the name of the library there, `""` while unknown); a `number` above `last` is a newer book; `importState` is that of
  `GET admin/imports/remote`, `null` when it was never retrieved;
- `checkedDate` (`null` until every remote was asked), `error` (a failed look-up), `checking` (a "Check now" waits or runs).

A series without gaps is listed only while a remote is known to have a newer book of it.

### GET admin/missing-books/{seriesId}

What is known to be missing of one series, from what is stored (no remote and no catalogue is asked): `{"complete", "ignored",
"numbers", "catalogue", "remotes"}`; a remote also has its `checkedDate` for this series (`null`: not looked at yet). `numbers` is the series as in the list above, also without gaps; `null` when its numbers do not
run on. `catalogue` is `null` unless the series has a volume ("Find in catalogue", or found by the server: `automatic`): `{"catalogue": "METRON" or "GCD", "volumeId",
"volumeName", "yearBegan", "checkedDate" (null until its issues were fetched), "issueCount", "missing", "announced", "automatic", "url" (the volume's page or
null)}`; `missing` and `announced`
as `[{"number", "coverDate"}]`: issues no book is, and those of them whose cover date is still to come.

### PUT admin/missing-books/{seriesId}

`{"complete", "ignored": [4, 9]}` replaces the decisions about a series (**204**).

### POST admin/missing-books/{seriesId}/check

Looks the series up on every remote now (**202**), one without gaps for newer books; `checking` tells when it is done. **404** also
when its numbers do not run on.

### POST admin/missing-books/{seriesId}/retrieve

`{"books": [{"remoteId", "bookId"}]}` (1 to 500, from `found`) downloads the books into the import folder of the series' library
and answers the new picks (`[RemoteImportDto]`, see `GET admin/imports/remote`). **409** when the library has no import folder,
**404** when none of the books was found for this series.

## Moving books to another series

Shows books in another series of their library without touching a file (`docs/loose-books.md`, "Joins"). `ADMIN` only (**403**
otherwise).

### POST admin/books/move/options

`{"bookIds": [...]}` (1 to 1000, **400** otherwise) answers `{"libraryIds", "series": [{"id", "title", "folder"}], "awayFromFolder"}`:
the libraries the books are in, the series of that library by title (not one-shots; empty when the books are in several libraries, as a
series only takes books of its own) and how many of the books are in another series than the one of their folder.

### POST admin/books/move

`{"bookIds": [...], "seriesId"}` moves the books to the series; `seriesId` `null` moves them back to the series of the folder their
files lie in (a file in the library's folder is a one-shot again). Answers `{"moved", "skipped"}` once it is done: skipped are books that
are unknown, whose file is gone, or that are in another library than the series. **404** when no book's library has the series (or it
is a one-shot). The books keep their ids, read progress and metadata; a series without books left is deleted.

## Loose books

Books in a library's root folder or one-shots folder (one-shots) with the series each may join, and joins that show such a book in a
series without moving its file (`docs/loose-books.md`). Every endpoint needs the `ADMIN` role (**403** otherwise) and a
`library_id` the admin can see (**400** without one, **404** for an unknown one).

### GET admin/loose-books

`?library_id=` answers `{"books": [LooseBookDto], "sure"}`, the books by name; `sure` counts those `join-sure` would join. A book:
`{"bookId", "seriesId" (its one-shot series), "name", "path" (relative to the library folder), "suggestedSeriesId",
"suggestedSeriesTitle", "number", "sure", "reason", "sources", "twin"}`. `suggestedSeriesId` is `null` when no series of the library
fits (`suggestedSeriesTitle` may still name what the file says); `sources` say where the series name came from (`COMICINFO`,
`FILE_NAME`). `reason` is `null` when sure, else `NO_SERIES`, `SEVERAL_SERIES`, `ONE_SOURCE` (no such series in the library),
`NO_NUMBER`, `NUMBER_TAKEN` (the series has this number), `SAME_FILE` or `SAME_ISBN`; for the last two `twin`
(`{"bookId", "name", "seriesId", "seriesTitle", "reason"}`) is the book of a series that is the same book: a duplicate.

### GET admin/loose-books/series

`?library_id=` answers `[{"id", "title"}]`: the series of the library a loose book can join (not one-shots), by title.

### POST admin/loose-books/join, POST admin/loose-books/join-sure

`join?library_id=` with `{"joins": [{"bookId", "seriesId"}]}` (1 to 1000) joins each book to the series; `join-sure?library_id=`
joins every book `GET admin/loose-books` marks `sure`. Both answer `{"joined", "skipped"}`: skipped are books that are not loose (any
more), whose file is gone, or whose series is not one of the library's. The book keeps its id, read progress and metadata; its file
is not touched; its one-shot series is deleted.

### GET admin/loose-books/joins, DELETE admin/loose-books/joins

`GET ?library_id=` answers `[{"path", "relativePath", "bookId", "bookName", "seriesId", "seriesTitle", "joinedDate"}]`, newest
first; `bookId` is `null` when the file is gone, `seriesId` when the series folder is gone (the book is back where its file lies then).
The list also has the books moved from another series' folder ("Moving books to another series").
`DELETE ?library_id=&path=` (the `path` from that list) takes the book out of the series again: it is back in the series of its folder, or a one-shot, with the same
id (**204**; **404** when the file has no join).

## Shelves

A shelf is a named rule over series labels (Komga's `sharingLabels`, set per series by admins, never by scans or ComicInfo),
genres and tags: a series is on it when it has at least one of `labelsAny`, `genresAny` or `tagsAny`, none of `labelsNone`,
`genresNone` and `tagsNone` (leaving out always wins), and lies in one of `libraryIds` (empty: every library). Tags are the
series' own and its books' tags, as Komga's `tag` filter. A shelf needs at least one wanted label, genre or tag; one with only
genres and tags fills itself from metadata and cannot take series by hand. A shelf holds no list of series, so a pick follows its
series wherever its folder moves (`docs/features.md`, "Series follow their books"). Labels, genres and tags are stored trimmed
and in lower case (as scans and Komga store genres and tags). Komga has no shelves; the Komga API only shows their effect.

A user can be limited to shelves: they then see only the series of those shelves, everywhere (lists, search, sync, the Komga
API), each shelf by its own rule and library limit (a left-out value of one shelf does not hide the series of another). The
age restriction and the user's shared libraries still apply on top. For Komga clients the user's `labelsAllow` shows every
`labelsAny` of their shelves and `labelsExclude` every `labelsNone`; for a user limited to shelves these are not enforced again
(the shelves are), so changes of the labels do not widen or narrow what they see.

### GET shelves, GET shelves/{id}

Every user: admins and users without shelves get every shelf, a user limited to shelves only theirs (another id is **404**).

```json
{ "id": "0SG5A1B2C3D4E", "name": "Mila", "labelsAny": ["kids", "mila"], "labelsNone": ["scary"], "libraryIds": [],
  "userIds": ["0SG4X..."], "seriesCount": 14, "createdDate": "2026-12-15T08:00:00Z", "lastModifiedDate": "2026-12-15T08:00:00Z",
  "genresAny": ["science fiction"], "genresNone": [], "tagsAny": [], "tagsNone": ["nudity"] }
```

`seriesCount` counts the series the caller can see; `userIds` (the users limited to this shelf) is empty for non-admins. The
genre and tag fields are new in Contracts 2.2.0 (always present, empty when unused).

### Searching on a shelf

`POST series/list`, `POST series/list/alphabetical-groups` and `POST books/list` take the condition
`{"shelfId": {"operator": "is", "value": "<shelf id>"}}` (also `isNot`, anywhere in `allOf`/`anyOf`): the series on that shelf by its
rule, or the books of those series. Only the shelves the caller can list count (`GET shelves`): an unknown shelf, or one a user
limited to shelves was not given, holds nothing (`is` finds nothing, `isNot` leaves everything), as an unknown `libraryId` does, so
nothing about other shelves is revealed. As every search, it stays within what the caller may see. The Komga API refuses it (400).

`GET collections` and `GET readlists` take `shelf_id` beside Komga's `library_id`: the lists with a series (a book) on that shelf.
They still show all their series (books) the caller may see. An unknown or hidden shelf is **404**. The browser's search uses both
for its "Search in" choice (`docs/client.md`).

### GET shelves/{id}/series

The shelf's series the caller can see, as a Komga page of `SeriesDto`, with the filters and paging of `GET series` (sorted by
title unless `sort` is given).

### POST admin/shelves, PATCH admin/shelves/{id}, DELETE admin/shelves/{id}

`POST` body `{"name": "Science fiction", "genresAny": ["science fiction"], "labelsNone": ["nudity"]}` (also `labelsAny`,
`genresNone`, `tagsAny`, `tagsNone`, `libraryIds`, each optional) answers **201** with the shelf. `PATCH` takes the same fields,
each optional; a changed rule or library limit applies at once to the users limited to the shelf (their clients get a resync). A
shelf needs a name (1 to 255 characters, unique ignoring case) and at least one of `labelsAny`, `genresAny`, `tagsAny`; a value
cannot be both wanted and left out (**400** otherwise). `DELETE` answers **204**, or **400** while users are limited to the shelf (taking it away could show them
everything).

### POST admin/shelves/{id}/series, DELETE admin/shelves/{id}/series

Body `{"seriesIds": ["..."], "label": "mila"}`. `POST` puts the series on the shelf by adding `label` (one of its `labelsAny`, the
first when absent, else **400**; a shelf without `labelsAny` is **400**) to each; `DELETE` takes them off by removing all of its
`labelsAny` (a series that also matches by genre or tag stays on). Unknown series ids are ignored. **204**. A series with a
left-out label, genre or tag stays off the shelf.

### GET admin/shelves/{id}/gone, DELETE admin/gone-series/{id}

"Gone from disk": a series with labels that is deleted for good (its trash emptied, its library removed, its last uploaded book
deleted) leaves a record of its title, library name, labels and the file hashes of its books. `GET admin/shelves/{id}/gone` lists the
records that were on the shelf (by its `labelsAny`/`labelsNone` only, records keep no genres or tags; the library limit is
ignored), newest first:

```json
[{ "id": "0SG6...", "title": "Paper Kites", "libraryName": "Comics", "labels": ["bedtime"], "bookCount": 6,
   "goneDate": "2026-12-15T10:00:00Z" }]
```

When a book whose file hash is in a record is hashed again (the same file back on disk, anywhere), its series gets the record's
labels back and the record goes. `bookCount` 0 means no book had a hash yet, so the series cannot come back by itself.
`DELETE admin/gone-series/{id}` forgets a record (**204**, **404** when unknown).

### GET admin/series/{id}/shelves

The shelves a series is on, sorted by name.

### GET admin/users/{id}/shelves, PUT admin/users/{id}/shelves

`{"shelfIds": ["..."]}`: the only shelves the user sees; empty: everything. `PUT` replaces them (an unknown shelf id is **400**),
derives the user's shown labels again (an empty list clears them) and makes the user's clients resync. **204**.
