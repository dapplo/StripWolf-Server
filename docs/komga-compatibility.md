# Komga compatibility

What StripWolf Server implements of Komga's REST API, and how far each part is done. The Komga API (`/api/v1/...`,
`/api/v2/...`, `/sse/v1/events`, `/api/logout`; project `StripWolf.Server.KomgaApi`) is for Komga clients and is strictly Komga:
Komga's JSON field names and nothing more, the Spring `Page` shape, the sort syntax and the status codes must stay exact.
`tests/StripWolf.Server.Tests/Server/KomgaApiTests.cs` checks that no StripWolf field, role, search condition or route leaks into it.

Everything StripWolf adds (fields, roles, search conditions, events, endpoints) lives only in the StripWolf API under
`/api/stripwolf/v1/...` (`docs/stripwolf-api.md`), which mirrors every Komga endpoint below with the StripWolf fields. The
StripWolf app and the browser client use that API. (The StripWolf app still calls `/api/v1` today and needs a follow-up change
for the extras, see `docs/architecture.md`, "The two APIs".)

State columns:

- **DTOs/Repository**: the Komga DTOs (`StripWolf.Server.KomgaApi/Dtos`, mapped from the domain by `Endpoints/KomgaMapper.cs`)
  and the repository port (`StripWolf.Server.Application/Persistence`, implemented in `StripWolf.Server.Persistence`) exist and are tested.
- **Endpoint**: the Minimal API endpoint in `StripWolf.Server.KomgaApi/Endpoints`: `done` (mapped and covered by
  `tests/StripWolf.Server.Tests/Server/`), `partial` or `todo`.

## Conventions

| Topic | Behaviour |
|---|---|
| Timestamps | `yyyy-MM-dd'T'HH:mm:ss'Z'` (UTC, whole seconds); dates (`releaseDate`) `yyyy-MM-dd` |
| Nulls | written (`"readProgress": null`, `"ageRating": null`), as Komga; `UserDto.ageRestriction` is omitted when null |
| Paging | Spring `Page`: `content`, `pageable{sort, offset, pageNumber, pageSize, paged, unpaged}`, `last`, `totalElements`, `totalPages`, `size`, `number`, `sort{empty, sorted, unsorted}`, `first`, `numberOfElements`, `empty`; `PageImpl` math (a short last page fixes the total); `unpaged=true` gives one page of size max(count, 20) |
| Query paging | `page` (invalid/negative → 0), `size` (invalid/< 1 → 20, max 2000), `sort=prop[,prop][,asc|desc]` repeatable; unknown sort properties are ignored and the page reports unsorted |
| Enums | upper snake case (`EVERY_6H`, `FIRST_UNREAD_OR_LAST`, `RIGHT_TO_LEFT`), read case-insensitively; numbers are rejected |
| PATCH bodies | an absent field keeps the value, explicit `null` clears it where Komga allows (`Optional<T>` with a source-generated converter, see `StripWolf.Server.KomgaApi/Json/Optional.cs`) |
| Errors | Spring error body `{timestamp, status, error, message, path}` (`KomgaErrorDto`); hidden resources answer 404 like missing ones |
| Search | `POST .../list` with `condition` (allOf, anyOf and every leaf of Komga's `SearchCondition`) and `fullTextSearch`; `greaterThan`/`lessThan` are inclusive as in Komga; an empty `allOf`/`anyOf` is neutral |
| Page sizes | `PageDto.width`, `height` and `sizeBytes` are `null` when unknown, as in Komga |

## Deliberate deviations

Behaviour that differs from Komga although the Komga API sends no field Komga does not have:

- An API key cannot change a password, create an API key, make a pairing code or (an admin's key) create, change or delete
  users (403); Basic credentials and the browser session can (`docs/api-auth.md`, "What an API key cannot do").
- ComicInfo values are bounded, as untrusted input (Komga stores them whole): texts are cut at 500 characters (the summary at
  10 000), lists keep 200 entries, and one book names at most 50 collections and 50 read lists (`docs/comicinfo.md`, "Bounds").
- A password change from a browser session (cookie) needs the caller's current password in `X-Current-Password` (403 without);
  Basic requests, which Komga clients send, are unchanged (`docs/api-auth.md`, "Password change").
- Notable entities are not stored: always `[]`, `notableEntity is` matches nothing, and patched values are ignored.
- Full-text search uses SQLite FTS5 with prefix matching on every word, not Lucene. Results are similar but not identical. Books
  are also found by ComicInfo characters, teams, locations and story arcs, and an ISBN (`978-3-551-...`, with hyphens or spaces,
  or an ISBN-10) finds the book by its ISBN-13.
- `search_regex` is not run as a regex: only the prefix forms clients send (`^text.*` with `\` escapes, `^[0-9].*`) on `TITLE`/`TITLE_SORT` are translated to `beginsWith`; any other pattern is a 400 (no ReDoS).
- Search conditions StripWolf added (`character`, `team`, `location`, `pageType`, `fileName`, `filePath`, `authorName`, `isbn`
  (also `isNull`), `upc`, `isbnSource`, `barcode`, `isbnLookup`, `comicInfo`, `manga`, `blackAndWhite`, `pageCount`, `pageWidth`, `pageHeight`,
  `fileSize`, `fileFormat`, `createdDate`, `solid`, `converted`, `uploaded`, `doublePage`, and `shelfId` on series and books) and `publisher`/`language` on books are refused with
  400, as Komga refuses any condition it does not know. They work on `POST /api/stripwolf/v1/books/list` (`docs/book-search.md`; `shelfId` also on
  `POST /api/stripwolf/v1/series/list`, `docs/stripwolf-api.md` "Searching on a shelf").
- Local artwork (`importLocalArtwork`, `SIDECAR` thumbnails): Komga stores the image's URL and serves the original file, reporting
  its size and dimensions; this server stores a JPEG cover made from it at the cover box (300 × 300) and serves and reports that,
  so a multi-megabyte poster is not sent to list views. The file rules and selection are Komga's; a removed file is noticed by the
  next scan (Komga: when the cover is next requested). Details: `docs/architecture.md`, "Local artwork".
- The book cover is generated from the first page typed `FrontCover` in ComicInfo.xml (else the first image, as Komga, but not a page readers skip: a repeated page marked to skip, or one typed `Deleted` or `Advertisement`).
- A wrap-around scan (back cover, spine and front cover on one wide first page of an otherwise upright book) gets a cover of its
  front cover only (Komga: the whole page), and a series can show the cover of a book an admin chose before the library's
  `seriesCover` rule (Komga: only uploaded posters). Both come through the Komga API as the usual thumbnails; choosing them is
  StripWolf API only. Details: `docs/architecture.md`, "Covers".
- `fileHash` of a book whose CBZ the server wrote into itself (its details or panels, `docs/comicinfo.md`, "Writing details into the
  files") stays the hash of the file before that write, not the hash of the file as it is now (Komga hashes the file again): the pages
  did not change, so clients that compare it must not see a replaced book. `sizeBytes` and `fileLastModified` are the file's own.
- `PATCH .../read-progress` with `completed: true` accepts `page: 0` (the StripWolf app sends it); Komga rejects only a missing page with `completed: false`, and so does this server.
- `GET .../thumbnail?v={thumbnailId}`, `.../thumbnails/{tid}?v={tid}` and `.../pages/{n}?v=...` (and page thumbnails) answer
  `Cache-Control: private, max-age=31536000, immutable` when `v` is the current version, instead of Komga's `private, max-age=0,
  must-revalidate`. Komga clients never send `v`, so for them nothing changes; the versions come from the StripWolf API
  (`docs/architecture.md`, "Caching of covers and pages").
- Anonymous requests to unknown `/api/...` paths answer 401 (authentication comes first); authenticated ones get a 404 error body. Other unknown paths serve the browser client's `index.html`.
- Archives are read as ZIP/CBZ, RAR/CBR (RAR4 and RAR5), 7z/CB7 and TAR/CBT. PDF pages are served as JPEG images (rendered with PDFium, or the page's own JPEG);
  comic EPUBs (fixed layout or one image per page) are READY with their images as pages, so Komga's DIVINA reading works for them;
  text EPUBs are UNSUPPORTED (Komga reads them as EPUB books; this server offers only the download). The EPUB web-publication
  endpoints (`/api/v1/books/{id}/manifest`, `.../resource/...`, positions) are not implemented. For a PDF, `PageDto.width`/`height`
  are the page box scaled to the render size and `fileName` is `""`. Solid RAR and 7z archives have to be decompressed from the
  start up to the requested page, so the server converts them to CBZ once and serves their pages from the CBZ (the page
  endpoints do not change); until then random page access in them is slow.
- `convertToCbz` keeps Komga's name but means: store a CBZ of every PDF and comic EPUB (and, with the StripWolf library option
  `convertSolidArchives`, every solid RAR/7z archive) of the library in its write folder, for the same book (Komga converts other
  archive formats to CBZ in place). The original is never replaced or deleted; the book keeps its id, series, metadata and read
  progress, its pages come from the CBZ, and the book is then presented as that CBZ: `media.mediaType` `application/zip`,
  `mediaProfile` `DIVINA` and `sizeBytes`/`size` of the CBZ, which `GET /api/v1/books/{id}/file` sends (as `<name>.cbz`), so
  clients that open a `PDF` profile book's file with a PDF reader never get a CBZ under a PDF label. The original stays reachable
  through the StripWolf API only (`?rendition=original`, `docs/stripwolf-api.md`, "Downloads and renditions"); search conditions
  such as `mediaProfile` still match the original. The write folder is set
  through the StripWolf API (`writePath`, `writable`), so `convertToCbz: true` for a library without a write folder or writable
  root is a 400. A `PATCH` checks this only when it sends `convertToCbz`, so a write folder that went missing later does not block
  other changes (the library then converts into the cache, `docs/stripwolf-api.md`, "Library conversions").
- Text books (PDFs and EPUBs of kind `TEXT`) are not part of the catalogue unless an admin sets `includeTextBooks` on the library
  through the StripWolf API: the Komga API does not list, count, search or serve them (404 by id, except for admins), and a
  series of only text books does not exist for it. Komga lists them. Unreadable and unsupported files stay listed with their
  `media.status`, as in Komga.
- Books superseded by an uploaded replacement (`docs/stripwolf-api.md`, "Replacing a file") are always hidden from book lists,
  search, on-deck, siblings and the series' `booksCount`; `GET /api/v1/books/{id}` still answers for them. Listing them
  (`superseded=true`) is a StripWolf API feature.
- The StripWolf roles `UPLOAD`, `BOOK_REPLACE`, `SERVER_SYNC` and `PANEL_EDIT` are not shown in `UserDto.roles` and cannot be set through the Komga API; a
  `PATCH /api/v2/users/{id}` that sends `roles` keeps the StripWolf roles the user already has.
- Komga's `DELETE /api/v1/books/{id}/file` stays unimplemented; deleting a file is `DELETE /api/stripwolf/v1/books/{id}`.
- Page hashes (`/api/v1/page-hashes`): the server never changes a file. Komga deletes pages with the actions DELETE_AUTO (during
  scans) and DELETE_MANUAL (on `delete-all`); here both make readers of the StripWolf API and the browser skip the page (`skip` in
  `GET /api/stripwolf/v1/books/{id}/pages`), the page keeps its number and `GET /api/v1/books/{id}/pages` lists it as before.
  `delete-all` marks the image DELETE_MANUAL (an existing DELETE action stays), `delete-match` answers 202 and does nothing,
  `deleteCount` is always 0. `GET /{hash}` reads each `fileName` from the book's file and does not sort by it. Only CBZ, CBR, CB7 and comic EPUB pages are compared (not PDF pages), every page and not only the first
  and last three, and only pages in at least three different books (`StripWolf:RepeatedPageMinBooks`; identical files count once)
  are hashed and listed as unknown (Komga: two pages anywhere). `GET .../{hash}/thumbnail` is the page thumbnail of the first book
  with the image (Komga stores one when the hash is marked); 404 when no book has it any more.

What the Komga API leaves out and the StripWolf API has (fields after Komga's, see `docs/stripwolf-api.md`): `thumbnailId` of books
and series, `media.contentKind` and `media.solid`, `metadata.comicInfo` and `metadata.isbnSource`, the page fields `type`,
`doublePage` and `bookmark`, the library fields `writable`, `writePath`, `convertTextBooks`, `includeTextBooks`,
`convertSolidArchives`, `watchForChanges`, `watchSettleSeconds`, `namingLanguages`, `lookupIsbnMetadata`, `importOcrIsbn`, `scanDiskReads`,
`scanWorkers`, `scanReadKilobytes` and `backgroundPriority`, the
API key's `lastUsedDate`, the StripWolf roles and search conditions, `logout-everywhere`, and the event `StripWolfScanProgress`.

## Library options

Every field of Komga's `LibraryDto` is accepted, stored and returned (creation defaults are Komga's), so Komga clients can send and
read them; the browser's library editor offers only the ones that do something.

| Option (`LibraryDto`) | State | Notes |
|---|---|---|
| `importComicInfoBook`, `importComicInfoSeries`, `importComicInfoCollection`, `importComicInfoReadList`, `importComicInfoSeriesAppendVolume` | implemented | `docs/comicinfo.md` |
| `importEpubBook`, `importEpubSeries` | implemented | OPF metadata, applied like ComicInfo |
| `importLocalArtwork` | implemented | `SIDECAR` thumbnails, see "Deliberate deviations" and `docs/architecture.md`, "Local artwork" |
| `importMylarSeries` | not implemented | Mylar's `series.json` is not read |
| `importBarcodeIsbn` | implemented (default `true`, as Komga) | books without an ISBN get the EAN-13 ISBN barcode of their back cover, else of the front cover or pages 2 and 3 (Komga may look at other pages). A ComicInfo or EPUB ISBN wins, a locked or edited ISBN is untouched; runs as the lowest-priority background task after scans and conversions, once per unchanged book; the source `BARCODE` shows as `metadata.isbnSource` in the StripWolf API; `docs/architecture.md`, "Barcodes" |
| `scanForceModifiedTime` | implemented | a series' `fileLastModified` is the latest of its folder and its books, as Komga; the scanner compares every file's size and time anyway, so changed books are found with or without it |
| `scanInterval`, `scanOnStartup` | implemented | `scanOnStartup` adds to the server's `StripWolf:ScanOnStartup` |
| `scanCbx`, `scanPdf`, `scanEpub` | implemented | `scanCbx` also takes standalone ACBF documents (`.acbf`, media type `application/x-acbf+xml`, profile `DIVINA`; Komga has no ACBF), see `docs/acbf.md` |
| `scanDirectoryExclusions` | implemented | matched against folder names (whole name, ignoring case), added to the built-in exclusions (`@eaDir`, `#recycle`, ...); Komga excludes every folder whose path contains the text |
| `oneshotsDirectory` | implemented | a folder of that name (ignoring case) holds one-shots; Komga matches any path that contains the text |
| `emptyTrashAfterScan` | implemented | after full scans; not after the scans of changed folders that `watchForChanges` runs (a book moved in two steps must still be in the trash) |
| `seriesCover` | implemented | |
| `hashFiles` | implemented | XXH128, as Komga |
| `hashPages` | implemented, StripWolf meaning | repeated pages (scanner credit pages, adverts) are found from the CRC-32 the archives declare and only those pages are hashed (XXH3-128, as Komga); Komga hashes the first and last three pages of every CBZ. A page an admin marks DELETE_AUTO or DELETE_MANUAL is **skipped by readers**, never deleted from the file (see "Deliberate deviations" and `docs/architecture.md`, "Repeated pages") |
| `hashKoreader` | not implemented | no KOReader sync |
| `analyzeDimensions` | implemented | |
| `repairExtensions` | not implemented | the server never renames files (most libraries are read-only) |
| `convertToCbz` | implemented, StripWolf meaning | see "Deliberate deviations"; default `false` as in Komga (the StripWolf API defaults it to on when the library has a write folder) |
The StripWolf library options (`writable`, `writePath`, `convertTextBooks`, `includeTextBooks`, `convertSolidArchives`,
`watchForChanges`, `watchSettleSeconds`, `namingLanguages`, `lookupIsbnMetadata`, `importOcrIsbn`, `scanDiskReads`, `scanWorkers`,
`scanReadKilobytes`, `backgroundPriority`, `writeDetailsToFiles`, `matchIsbnByTitle`) are not part of the Komga
`LibraryDto`; they are set and read through the admin API, `/api/stripwolf/v1/admin/libraries` (`docs/stripwolf-api.md`). A library created through
the Komga API gets their defaults (`watchForChanges` on with 60 s, `convertSolidArchives` on, the others off or empty), and a
Komga `PATCH` keeps their stored values.

### Names from file names

Komga names books and series after their files and folders and numbers books by their position in natural order of the file
names. StripWolf keeps `name` (series and book) as the folder and file name, but the default `metadata.title` is read from the
name (`docs/file-names.md`): the book's title after its number, the series' readable name. `number` stays the position, but the
position follows the numbers in the file names (or ComicInfo) when every book has one, and `metadata.number`/`numberSort` are
the number in the file name instead of the position. Locked fields and ComicInfo values win as in Komga.

## Endpoints

| Endpoint | DTOs/Repository | Endpoint | Notes |
|---|---|---|---|
| `GET /api/v1/actuator/info` | `ActuatorInfoDto` | done | `build.version` |
| `GET /api/v1/claim`, `POST /api/v1/claim` | `ClaimStatusDto`, `UserRepository.CountAsync/CreateAsync` | done | |
| `GET /api/v2/users/me` | `UserDto`, `UserRepository.GetAsync` | done | issues the browser session cookie (`docs/api-auth.md`) |
| `POST /api/v1/users/logout`, `POST /api/logout` | - | done | ends the cookie session |
| `GET/POST /api/v2/users`, `PATCH/DELETE /api/v2/users/{id}` | `UserCreationDto`, `UserUpdateDto`, `UserRepository` | done | admin |
| `PATCH /api/v2/users/me/password`, `PATCH /api/v2/users/{id}/password` | `PasswordUpdateDto`, `UpdatePasswordAsync` | done | hashed by `UserAdministration` |
| `GET/POST /api/v2/users/me/api-keys`, `DELETE .../{keyId}` | `ApiKeyDto`, `ApiKeyRequestDto`, `UserRepository` API key methods | done | only the hash is stored; key shown once |
| `GET /api/v1/libraries`, `GET /api/v1/libraries/{id}` | `LibraryDto`, `LibraryRepository.ListAsync/GetAsync` | done | |
| `POST /api/v1/libraries`, `PATCH/DELETE /api/v1/libraries/{id}` | `LibraryCreationDto`, `LibraryUpdateDto`, `LibraryRepository` | done | admin; the root is validated (`LibraryRoots`) |
| `POST /api/v1/libraries/{id}/scan`, `/analyze`, `/metadata/refresh` (and `/refresh-metadata`), `/empty-trash` | `ScanRepository` | done | background tasks |
| `GET /api/v1/series` (query filters) | `SeriesRepository.SearchAsync` | done | an `allOf` is built from the query (`Web/Search/QueryConditions.cs`) |
| `POST /api/v1/series/list` | `SearchRequestParser`, `SeriesRepository.SearchAsync` | done | |
| `POST /api/v1/series/list/alphabetical-groups` | `AlphabeticalGroupsAsync` | done | |
| `GET /api/v1/series/latest`, `/new`, `/updated` | `LatestAsync`, `NewAsync`, `UpdatedAsync` | done | |
| `GET /api/v1/series/{id}` | `SeriesRepository.GetAsync` | done | |
| `GET /api/v1/series/{id}/books` | `BookRepository.OfSeriesAsync` | done | |
| `PATCH /api/v1/series/{id}/metadata` | `SeriesMetadataUpdateDto`, `MetadataRepository.PatchSeriesAsync` | done | admin |
| `POST/DELETE /api/v1/series/{id}/read-progress` | `MarkSeriesReadAsync`, `MarkSeriesUnreadAsync` | done | |
| `GET /api/v1/series/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../thumbnails/{tid}/selected` | `ThumbnailRepository` | done | generated covers fit 300 × 300 like Komga's default thumbnail size (`StripWolf:ThumbnailWidth`/`ThumbnailHeight`; Komga's size setting is not offered through `/api/v1/settings`); strong ETag, 304, `Cache-Control: private, max-age=0, must-revalidate` (immutable with `?v=` the current thumbnail id, see "Deliberate deviations"); uploads admin only (multipart `file`, `selected`), max `ThumbnailUploadMaxBytes` (5 MB), decoded to verify, JPEG/PNG/WebP/GIF only (else 415), stored unchanged; select/delete answer 202; generated covers and local artwork cannot be deleted (400, as Komga); local artwork (`SIDECAR`) is listed and served like the others, as a cover made at the cover box (see "Deliberate deviations") |
| `POST /api/v1/series/{id}/analyze`, `/metadata/refresh` | `AnalyzeSeriesTask`, `RefreshSeriesMetadataTask` | done | admin, 202 |
| `GET /api/v1/series/{id}/collections` | `CollectionRepository.ListForSeriesAsync` | done | |
| `GET /api/v1/books` (query filters), `POST /api/v1/books/list` | `BookRepository.SearchAsync` | done | Komga's conditions only (StripWolf conditions: 400); superseded books always hidden |
| `GET /api/v1/books/latest`, `/ondeck` | `LatestAsync`, `OnDeckAsync` | done | on-deck as Komga |
| `GET /api/v1/books/{id}` | `BookRepository.GetAsync` | done | |
| `GET /api/v1/books/{id}/previous`, `/next` | `SiblingInSeriesAsync` | done | |
| `GET /api/v1/books/{id}/pages` | `PageDto`, `GetPagesAsync` | done | `width`, `height`, `sizeBytes` `null` when unknown; `fileName` is read from the book's file (`""` when that cannot be read) |
| `GET /api/v1/books/{id}/pages/{n}`, `/thumbnail` | `GetPageInfosAsync`, `GetFileInfoAsync` | done | `PageService` (Web) reads the archive through `IComicFiles`; page thumbnails are JPEGs with a 300-pixel longest edge, as Komga's; `Cache-Control: private, max-age=0, must-revalidate` with a strong ETag (304), immutable with the current `?v=` (see "Deliberate deviations") |
| `GET /api/v1/books/{id}/file`, `GET /api/v1/books/{id}/file/{name}` | `GetFileInfoAsync` | done | streamed with Range; the trailing name is ignored (Komga's download URL with a file name); a book with a CBZ stored by `convertToCbz` sends that CBZ (see "Deliberate deviations") |
| `GET /api/v1/books/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../thumbnails/{tid}/selected` | `ThumbnailRepository` | done | as for series |
| `POST /api/v1/books/{id}/analyze`, `/metadata/refresh` | `AnalyzeSeriesTask`, `RefreshSeriesMetadataTask` | done | admin, 202 |
| `DELETE /api/v1/books/{id}/file`, `DELETE /api/v1/series/{id}/file` | - | not planned | destructive file deletion is deliberately not offered |
| `PATCH /api/v1/books/{id}/metadata` | `BookMetadataUpdateDto`, `PatchBookAsync` | done | admin |
| `PATCH/DELETE /api/v1/books/{id}/read-progress` | `ReadProgressUpdateDto`, `ReadProgressRepository.UpdateAsync/DeleteAsync` | done | `Invalid` → 400; `page: 0` with `completed: true` accepted |
| `GET /api/v1/books/{id}/readlists` | `ReadListRepository.ListForBookAsync` | done | |
| `GET/POST /api/v1/collections`, `GET/PATCH/DELETE /api/v1/collections/{id}` | `CollectionDto`, `CollectionRepository` | done | writes admin; `search`, `library_id`, `unpaged` |
| `GET /api/v1/collections/{id}/series` | `SeriesRepository.SearchAsync` with `collectionId` | done | Komga's series filters; sort fixed as Komga (`collection.number` when ordered, else title) |
| `GET /api/v1/collections/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../selected` | `ThumbnailRepository` | done | selected poster or a mosaic of the first four series covers; Komga has no previous/next for collections |
| `GET/POST /api/v1/readlists`, `GET/PATCH/DELETE /api/v1/readlists/{id}` | `ReadListDto`, `ReadListRepository` | done | writes admin |
| `GET /api/v1/readlists/{id}/books`, `.../books/{bookId}/previous|next` | `OfReadListAsync`, `SiblingInReadListAsync` | done | |
| `GET /api/v1/readlists/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../selected` | `ThumbnailRepository` | done | selected poster or a mosaic of the first four book covers |
| `GET /api/v1/genres`, `/tags`, `/tags/series`, `/tags/book`, `/sharing-labels`, `/publishers`, `/languages`, `/age-ratings`, `/series/release-dates` | `ReferentialRepository` | done | `library_id` (repeatable, narrows the access), `collection_id`, `series_id` and `readlist_id` (`tags/book`); one id each for the latter three |
| `GET /api/v1/authors`, `/api/v1/authors/names`, `/api/v1/authors/roles` | `AuthorsAsync`, `AuthorNamesAsync`, `AuthorRolesAsync` | done | deprecated v1 lists; not mirrored in the StripWolf API |
| `GET /api/v2/authors`, `/api/v2/authors/names`, `/api/v2/authors/roles` | `AuthorsAsync` | done | paged in the endpoint (at most 10 000 authors), `search` (contains), `role`, `library_id`, `collection_id`, `series_id`, `readlist_id`; the other v2 referential lists (`/api/v2/genres` ...) are todo |
| `POST /api/v1/filesystem` | `DirectoryRequestDto`, `DirectoryListingDto`, `FolderBrowser` | done | admin; folder picker of the library editor. No body or `path: ""`: the file-system root (`/`), or the folders of `StripWolf:LibraryRoots` when set; nothing outside them can be listed then (links resolved first, a link leading outside is left out); the data folder is never listed nor shown; hidden entries (dot names, Synology's `@eaDir`) left out; at most 2,000 entries; a folder the server may not read answers 400 with a message that says so instead of "Path does not exist" |
| `GET /api/v1/page-hashes`, `/unknown`, `/{hash}`, `/{hash}/thumbnail`, `/unknown/{hash}/thumbnail`, `PUT /api/v1/page-hashes`, `POST .../{hash}/delete-all`, `/delete-match` | `PageHashRepository`, `PageHashService` | done | admin; files are never changed (see "Deliberate deviations"); sorts as Komga's (`matchCount`, `hash`, `fileSize`, `totalSize`, `deleteCount`, ...), default most matches first |
| OPDS | - | later | |

## Server-sent events

`GET /sse/v1/events` (`text/event-stream`), authenticated like every endpoint, implemented in
`StripWolf.Server.KomgaApi/Endpoints/SseEndpoints.cs` and `StripWolf.Server.Web/Events/EventHub.cs` (design and limits:
`docs/architecture.md`, "Live updates"). Event names and JSON payloads are Komga's (`SseController`, `interfaces/sse/dto`),
payloads in `StripWolf.Server.Web/Events/SseEvents.cs`. The StripWolf API streams the same events at `GET /api/stripwolf/v1/events`,
plus the StripWolf events:

| Event | Data | State |
|---|---|---|
| `LibraryAdded`, `LibraryChanged`, `LibraryDeleted` | `{libraryId}` | done (create, update, delete through the API) |
| `SeriesAdded`, `SeriesChanged`, `SeriesDeleted` | `{seriesId, libraryId}` | done |
| `BookAdded`, `BookChanged`, `BookDeleted` | `{bookId, seriesId, libraryId}` | done (`seriesId` is `""` for a book whose row is gone) |
| `ReadProgressChanged`, `ReadProgressDeleted` | `{bookId, userId}` | done, only to that user |
| `ReadProgressSeriesChanged` | `{seriesId, userId}` | done, only to that user |
| `ReadProgressSeriesDeleted` | `{seriesId, userId}` | not sent: a series whose progress was removed gets `ReadProgressSeriesChanged` |
| `CollectionAdded`, `CollectionChanged`, `CollectionDeleted` | `{collectionId, seriesIds}` | done |
| `ReadListAdded`, `ReadListChanged`, `ReadListDeleted` | `{readListId, bookIds}` | done |
| `TaskQueueStatus` | `{count, countByType}` | done, admins only; type names without `Task` (`ScanLibrary`, `AnalyzeSeries`, `HashLibrary`, ...) |
| `SessionExpired` | `{userId}` | done, only to that user; the stream ends after it |
| `StripWolfScanProgress` | `ScanProgressDto` (`docs/stripwolf-api.md`, "Task progress") | only on `/api/stripwolf/v1/events`, admins only (see below) |
| `BookImported` | `{bookId, sourceFile, success, message}` | not sent (Komga's book import has no counterpart; uploads produce `BookAdded`) |
| `ThumbnailBookAdded/Deleted`, `ThumbnailSeriesAdded/Deleted`, `ThumbnailSeriesCollectionAdded/Deleted`, `ThumbnailReadListAdded/Deleted` | | not sent: a cover change is a `BookChanged`/`SeriesChanged` (collections and read lists: `...Changed`) |

Deliberate differences:

- **Filtered by access.** Komga sends every library, series, book, collection and read list event to every user. Here a user
  gets only events about what they can see (libraries, content restrictions, ignored files); collection and read list events
  carry only the visible ids.
- **Coalesced.** Events are sent at most once a second per stream; when one second holds more than 50 events for a stream, book
  events become one `SeriesChanged` per series and, if still too many, series events one `LibraryChanged` per library. A client
  should treat every event as "reload this" (as Komga's web client does), not count on one event per book.
- **`TaskQueueStatus`** is sent when the count changes (at most once a second) and when an admin connects; Komga sends it every
  10 seconds. Komga counts its many small tasks; a scan here is one `ScanLibrary` task.
- **Keep-alive** is a comment every 30 seconds (Komga: every 15); a comment `:open` starts the stream. Streams end after an hour
  and when the user's credentials, roles or access change (`SessionExpired` first); a client reconnects.
- **Limits**: 4 open streams per user and 64 in total (`StripWolf:EventStreamsPerUser`, `EventStreamsTotal`); more answer 429.
- Each event is `event:<name>` and one `data:<json>` line, as Spring writes them.
- **`StripWolfScanProgress`** (StripWolf stream only; admins who can see the library, like `TaskQueueStatus`): the progress of a
  library scan or analysis, about once a second while it runs, once when it ends, and again when the conversions to CBZ queued
  after it advance (its `booksIgnored` and `conversions*` counts). Komga has no such event, so `/sse/v1/events` never sends it.

## StripWolf API

Everything above exists again under `/api/stripwolf/v1/...` (the former `/api/v1/X` and `/api/v2/X` are both
`/api/stripwolf/v1/X`, `/api/logout` is `/api/stripwolf/v1/logout`, `/sse/v1/events` is `/api/stripwolf/v1/events`; the
deprecated v1 author lists stay in the Komga API only), with the StripWolf fields, roles and search conditions, together with
the StripWolf-only endpoints (sync, compact rows, thumbnail and read-progress batches, uploads, conversions, pairing, duplicates,
ISBN lookup, ignored files, server status, task progress). The list of routes, wire formats and examples: `docs/stripwolf-api.md`.
