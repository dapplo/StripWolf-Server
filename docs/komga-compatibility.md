# Komga compatibility

What StripWolf Server implements of Komga's REST API, and how far each part is done. Komga's JSON field names, the Spring `Page` shape, the sort syntax and the status codes must stay exact. The StripWolf client parses them (`KomgaJson.cs`).

State columns:

- **Contracts/Data**: the DTOs (`StripWolf.Server.Contracts`) and the repository method (`StripWolf.Server.Persistence`) exist and are tested.
- **Endpoint**: the Minimal API endpoint in the host (`StripWolf.Server`): `done` (mapped and covered by `tests/StripWolf.Server.Tests/Server/`), `partial` or `todo`.

## Conventions

| Topic | Behaviour |
|---|---|
| Timestamps | `yyyy-MM-dd'T'HH:mm:ss'Z'` (UTC, whole seconds); dates (`releaseDate`) `yyyy-MM-dd` |
| Nulls | written (`"readProgress": null`, `"ageRating": null`), as Komga; `UserDto.ageRestriction` is omitted when null |
| Paging | Spring `Page`: `content`, `pageable{sort, offset, pageNumber, pageSize, paged, unpaged}`, `last`, `totalElements`, `totalPages`, `size`, `number`, `sort{empty, sorted, unsorted}`, `first`, `numberOfElements`, `empty`; `PageImpl` math (a short last page fixes the total); `unpaged=true` gives one page of size max(count, 20) |
| Query paging | `page` (invalid/negative → 0), `size` (invalid/< 1 → 20, max 2000), `sort=prop[,prop][,asc|desc]` repeatable; unknown sort properties are ignored and the page reports unsorted |
| Enums | upper snake case (`EVERY_6H`, `FIRST_UNREAD_OR_LAST`, `RIGHT_TO_LEFT`), read case-insensitively; numbers are rejected |
| PATCH bodies | an absent field keeps the value, explicit `null` clears it where Komga allows (`Optional<T>` with a source-generated converter, see `Contracts/Json/Optional.cs`) |
| Errors | Spring error body `{timestamp, status, error, message, path}` (`KomgaErrorDto`); hidden resources answer 404 like missing ones |
| Search | `POST .../list` with `condition` (allOf, anyOf and every leaf of Komga's `SearchCondition`) and `fullTextSearch`; `greaterThan`/`lessThan` are inclusive as in Komga; an empty `allOf`/`anyOf` is neutral |

Deliberate deviations:

- `PageDto.width`, `height` and `sizeBytes` are `0` instead of `null` when unknown, so clients that expect numbers do not break.
- Notable entities are not stored: always `[]`, `notableEntity is` matches nothing, and patched values are ignored.
- Full-text search uses SQLite FTS5 with prefix matching on every word, not Lucene. Results are similar but not identical.
- Local artwork (`importLocalArtwork`, `SIDECAR` thumbnails): Komga stores the image's URL and serves the original file, reporting
  its size and dimensions; this server stores a JPEG cover made from it at the cover box (300 × 300) and serves and reports that,
  so a multi-megabyte poster is not sent to list views. The file rules and selection are Komga's; a removed file is noticed by the
  next scan (Komga: when the cover is next requested). Details: `docs/architecture.md`, "Local artwork".
- `PATCH .../read-progress` with `completed: true` accepts `page: 0` (StripWolf sends it); Komga rejects only a missing page with `completed: false`, and so does this server.
- `search_regex` is not run as a regex: only the prefix forms clients send (`^text.*` with `\` escapes, `^[0-9].*`) on `TITLE`/`TITLE_SORT` are translated to `beginsWith`; any other pattern is a 400 (no ReDoS).
- Anonymous requests to unknown `/api/...` paths answer 401 (authentication comes first); authenticated ones get a 404 error body. Other unknown paths serve the browser client's `index.html`.
- Archives are read as ZIP/CBZ, RAR/CBR (RAR4 and RAR5), 7z/CB7 and TAR/CBT. PDF pages are served as JPEG images (rendered with PDFium, or the page's own JPEG);
  comic EPUBs (fixed layout or one image per page) are READY with their images as pages, so Komga's DIVINA reading works for them;
  text EPUBs are UNSUPPORTED (Komga reads them as EPUB books; this server offers only the download). The EPUB web-publication
  endpoints (`/api/v1/books/{id}/manifest`, `.../resource/...`, positions) are not implemented. For a PDF, `PageDto.width`/`height`
  are the page box scaled to the render size and `fileName` is `""`. Solid RAR and 7z archives have to be decompressed from the start up to the requested page, so the server converts them to CBZ once (see `MediaDto.solid` below) and serves their pages from the CBZ; until then random page access in them is slow.

Deliberate additions (from ComicInfo.xml, see `docs/comicinfo.md`). New fields come after Komga's, existing fields are unchanged;
clients that ignore unknown properties (the StripWolf client, Komga's own clients) are not affected, only a client that rejects
unknown properties would be:

- `PageDto` (`GET /api/v1/books/{id}/pages`): `type` (ComicInfo page types separated by spaces, e.g. `"FrontCover"` or
  `"Story Advertisement"`, or `null`), `doublePage` (bool), `bookmark` (string or `null`).
- `BookMetadataDto` (every `BookDto`, including the StripWolf sync): `comicInfo`, last, `null` when the book has no ComicInfo.xml,
  else an object with `series`, `volume`, `count`, `alternateSeries`, `alternateNumber`, `alternateCount`, `storyArc`,
  `storyArcNumber`, `seriesGroup`, `imprint`, `format`, `notes`, `scanInformation`, `review`, `communityRating` (0-5),
  `blackAndWhite` (`Yes`/`No`/`Unknown`), `manga` (`Yes`/`No`/`YesAndRightToLeft`/`Unknown`), `ageRating`, `languageIso`, `gtin`
  (all string or number or `null`), `characters`, `teams`, `locations` (string arrays, `[]` when absent), `mainCharacterOrTeam`,
  `pageCount`. Read-only: `PATCH /api/v1/books/{id}/metadata` ignores it; a rescan or metadata refresh replaces it.
- Book search conditions (`POST /api/v1/books/list`): `character`, `team`, `location` (`is`, `isNot`, `isNull`, `isNotNull`,
  case-insensitive, like `tag`) and `pageType` (`is`, `isNot`; the value is a page type, matched case-insensitively: books with at
  least one page of that type). They are books only (400 for series) and Komga answers 400 for them; every Komga condition behaves
  as before.
- More book search conditions for the advanced book search (`docs/book-search.md`): `fileName`, `filePath`, `authorName`, `isbn`,
  `isbnSource`, `barcode`, `comicInfo`, `manga`, `blackAndWhite`, `pageCount`, `pageWidth`, `pageHeight`, `fileSize`,
  `fileFormat`, `solid`, `converted`, `uploaded`, `doublePage` (books only, 400 for series and in Komga); `publisher` and
  `language` (series only in Komga) also filter books by their series.
- The book cover is generated from the first page typed `FrontCover` (else the first image, as Komga).
- Full-text search of books also matches ComicInfo characters, teams, locations and story arcs.
- `BookMetadataDto.isbnSource` (after `comicInfo`): where `isbn` came from, `COMICINFO` (ComicInfo `GTIN` or EPUB metadata),
  `BARCODE` (read from the back cover, library option `importBarcodeIsbn`), `OCR` (read from the imprint page by text recognition,
  library option `importOcrIsbn`), `USER` (edited), or `null` when `isbn` is empty.
  Read-only: `PATCH` sets it to `USER` when it changes `isbn`.
- A search for an ISBN (`978-3-551-...`, with hyphens or spaces, or an ISBN-10) finds the book by its ISBN-13.

Deliberate additions for caching (`docs/architecture.md`, "Caching of covers and pages"):

- `BookDto.thumbnailId` and `SeriesDto.thumbnailId` (last fields): the id of the thumbnail `GET .../thumbnail` serves now (for a
  series: its own poster, else the cover of the book the library's `seriesCover` picks for the caller), `null` when there is none.
- `GET .../thumbnail?v={thumbnailId}` (books, series, and `.../thumbnails/{tid}?v={tid}`): when `v` is the thumbnail's current id the
  answer carries `Cache-Control: private, max-age=31536000, immutable` instead of Komga's `private, max-age=0, must-revalidate`.
- `GET /api/v1/books/{id}/pages/{n}?v={version}` and `.../pages/{n}/thumbnail?v={version}`: the same for pages, with the version
  `{lastModified}-{sizeBytes}` of the book (`lastModified` in Unix seconds, both in lower-case hex, from the `BookDto`).
- Any other `v` (or none, as Komga clients send) is ignored: the answer is revalidated as in Komga (strong ETag, 304).

Deliberate additions for PDF and EPUB (`docs/stripwolf-api.md`, "CBZ from PDF and EPUB"):

- `MediaDto.contentKind` (after Komga's fields): `COMIC`, `TEXT` or `UNKNOWN` for PDFs and EPUBs, `null` for comic archives.
- `MediaDto.solid` (last field, bool): `true` for a solid RAR or 7z archive, which the server converts to CBZ like a PDF (pages are
  read from the CBZ once it exists; the Komga page endpoints do not change). `LibraryDto.convertSolidArchives` (last field, bool,
  default `true`; also in `LibraryCreationDto` (absent: `true`) and `LibraryUpdateDto` (absent keeps it)): convert them at all.
  Unlike Komga's `convertToCbz` for archives, the original is never replaced or deleted.
- `LibraryDto.convertToCbz` keeps Komga's name but means: store a CBZ of every PDF and comic EPUB (and, with
  `convertSolidArchives`, every solid RAR/7z archive) of the library in its write folder, for the same book (Komga converts other
  archive formats to CBZ in place). The book keeps its id, series, metadata and read progress; its pages come from the CBZ, while
  `GET books/{id}/file` still sends the original. New fields after `writable`:
  `writePath` (string or `null`: the library's write folder, an absolute folder outside the root and every other library where
  converted CBZs and uploads go; `null` = none, then a `writable` root is used; for non-admins `""` when set) and
  `convertTextBooks` (bool, default `false`: text PDFs too), also in `LibraryCreationDto` and `LibraryUpdateDto` (absent keeps the
  value, `null` or `""` clears the write folder). `convertToCbz: true` without a write folder or writable root is 400, and so is a
  `writePath` inside a library or one the server cannot write to. A `PATCH` checks this only when it sends `convertToCbz`,
  `writable`, `writePath` or `root`, so a write folder that went missing later does not block other changes (the library then
  converts into the cache, `docs/stripwolf-api.md`, "Library conversions"). **Default**: Komga's default is `false`;
  here a `LibraryCreationDto` without `convertToCbz` gets `true` when the server option `StripWolf:ConvertOnScan` is on (default)
  and the CBZs have a place (`writePath` or `writable: true`), else `false`. Komga clients that send
  the field explicitly get exactly what they send.
- Text books (`contentKind` `TEXT`) are not part of the catalogue unless the library has the StripWolf field
  `includeTextBooks` (bool, after `convertTextBooks` in `LibraryDto`, default `false`; also in `LibraryCreationDto` and `LibraryUpdateDto`,
  absent keeps the value): the Komga API does not list, count, search or serve them (404 by id, except for admins), and a series of
  only text books does not exist for it. Komga lists them. `convertTextBooks` only has an effect when `includeTextBooks` is on.
  Unreadable and unsupported files stay listed with their `media.status`, as in Komga; admins see them on the ignored files list
  as well (`docs/stripwolf-api.md`, "Ignored files").
- `GET /api/v1/books/{id}/file` always sends the original file; the CBZ is a StripWolf endpoint
  (`/api/stripwolf/v1/books/{id}/file?format=cbz`).

Deliberate additions for writable libraries and uploads (`docs/stripwolf-api.md`, "Uploads"):

- `LibraryDto.writable` (bool, last field), `LibraryCreationDto.writable` (bool, default `false`), `LibraryUpdateDto.writable`
  (absent keeps the value). Komga clients that do not send it create read-only libraries.
- The role `UPLOAD` (`UserDto.roles`, creation and update): upload and delete files in writable libraries. Komga does not
  know it; Komga clients show or send it as an opaque string.
- The role `BOOK_REPLACE` (`UserDto.roles`, creation and update, an extra value in the same list): together with `UPLOAD`, upload
  a file that replaces a book (`replacesBookId`: the upload becomes a new book; the original is only hidden, never overwritten or deleted).
  Not granted by default; admins always may. Unknown to Komga, an opaque string for Komga clients like `UPLOAD`.
- `GET /api/v1/books?superseded=true` (admins; others 403): only the books hidden because an upload superseded them. Without the
  parameter superseded books are hidden from book lists, search, on-deck, siblings and the series' `booksCount` as if they did not
  exist; `GET /api/v1/books/{id}` still answers for them.
- Komga's `DELETE /api/v1/books/{id}/file` stays unimplemented; deleting a file is `DELETE /api/stripwolf/v1/books/{id}`.

## Library options

Every field of Komga's `LibraryDto` is accepted, stored and returned (creation defaults are Komga's), so Komga clients can send and
read them; the browser's library editor offers only the ones that do something.

| Option (`LibraryDto`) | State | Notes |
|---|---|---|
| `importComicInfoBook`, `importComicInfoSeries`, `importComicInfoCollection`, `importComicInfoReadList`, `importComicInfoSeriesAppendVolume` | implemented | `docs/comicinfo.md` |
| `importEpubBook`, `importEpubSeries` | implemented | OPF metadata, applied like ComicInfo |
| `importLocalArtwork` | implemented | `SIDECAR` thumbnails, see "Deliberate deviations" and `docs/architecture.md`, "Local artwork" |
| `importMylarSeries` | not implemented | Mylar's `series.json` is not read |
| `importBarcodeIsbn` | implemented (default `true`, as Komga) | books without an ISBN get the EAN-13 ISBN barcode of their **last page** only (Komga may look at more pages). A ComicInfo or EPUB ISBN wins, a locked or edited ISBN is untouched; runs as the lowest-priority background task after scans and conversions, once per unchanged book; `metadata.isbnSource` = `BARCODE` (see deliberate additions); `docs/architecture.md`, "Barcodes" |
| `scanForceModifiedTime` | implemented | a series' `fileLastModified` is the latest of its folder and its books, as Komga; the scanner compares every file's size and time anyway, so changed books are found with or without it |
| `scanInterval`, `scanOnStartup` | implemented | `scanOnStartup` adds to the server's `StripWolf:ScanOnStartup` |
| `scanCbx`, `scanPdf`, `scanEpub` | implemented | `scanCbx` also takes standalone ACBF documents (`.acbf`, media type `application/x-acbf+xml`, profile `DIVINA`; Komga has no ACBF), see `docs/acbf.md` |
| `scanDirectoryExclusions` | implemented | matched against folder names (whole name, ignoring case), added to the built-in exclusions (`@eaDir`, `#recycle`, ...); Komga excludes every folder whose path contains the text |
| `oneshotsDirectory` | implemented | a folder of that name (ignoring case) holds one-shots; Komga matches any path that contains the text |
| `emptyTrashAfterScan` | implemented | after full scans; not after the scans of changed folders that `watchForChanges` runs (a book moved in two steps must still be in the trash) |
| `seriesCover` | implemented | |
| `hashFiles` | implemented | XXH128, as Komga |
| `hashPages` | not implemented | no page hashes (Komga uses them for duplicate pages); duplicates are found by file hash and ISBN instead (`GET /api/stripwolf/v1/duplicates`) |
| `hashKoreader` | not implemented | no KOReader sync |
| `analyzeDimensions` | implemented | |
| `repairExtensions` | not implemented | the server never renames files (most libraries are read-only) |
| `convertToCbz` | implemented, StripWolf meaning | see "Deliberate additions for PDF and EPUB" |
| `namingLanguages` | StripWolf addition (after `watchSettleSeconds`) | languages of the file names (`de`, `en`, `fr`, `nl`; another code is 400), default `[]` ("fits most"). See "Names from file names" below |
| `watchForChanges`, `watchSettleSeconds` | StripWolf additions (after Komga's fields and StripWolf's earlier additions) | Komga has no file watcher. `watchForChanges` (default `true`) watches the root and scans the changed folders once nothing changed under them for `watchSettleSeconds` (default 60, 2 to 3600, else 400); `docs/architecture.md`, "Watching libraries". Komga clients that do not send them get the defaults on creation and keep the stored values on PATCH |
| `importOcrIsbn` | StripWolf addition (after `lookupIsbnMetadata`) | Komga has no OCR. Default `false`: books still without an ISBN after the barcode search get the one on their imprint page, read by text recognition of the front and back pages that hold only text, in the background at the lowest priority; `metadata.isbnSource` = `OCR`; `docs/ocr.md`. Komga clients that do not send it get `false` on creation and keep the stored value on PATCH |
| `lookupIsbnMetadata` | StripWolf addition (after `namingLanguages`) | Komga has no online metadata. Default `false`: books with an ISBN get their empty details (title while it is the file name, summary, number, release date, authors, links, the series' publisher and language) from the Deutsche Nationalbibliothek, Open Library and Google Books, in the background; ComicInfo and edits win; `docs/isbn-lookup.md`. Komga clients that do not send it get `false` on creation and keep the stored value on PATCH |

### Names from file names

Komga names books and series after their files and folders and numbers books by their position in natural order of the file
names. StripWolf keeps `name` (series and book) as the folder and file name, but the default `metadata.title` is read from the
name (`docs/file-names.md`): the book's title after its number, the series' readable name. `number` stays the position, but the
position follows the numbers in the file names (or ComicInfo) when every book has one, and `metadata.number`/`numberSort` are
the number in the file name instead of the position. Locked fields and ComicInfo values win as in Komga.

## Endpoints

| Endpoint | Contracts/Data | Endpoint | Notes |
|---|---|---|---|
| `GET /api/v1/actuator/info` | `ActuatorInfoDto` | done | `build.version` |
| `GET /api/v1/claim`, `POST /api/v1/claim` | `ClaimStatusDto`, `UserRepository.CountAsync/CreateAsync` | done | |
| `GET /api/v2/users/me` | `UserDto`, `UserRepository.GetAsync` | done | issues the browser session cookie (`docs/api-auth.md`) |
| `POST /api/v1/users/logout`, `POST /api/logout` | - | done | ends the cookie session (the second path is StripWolf's) |
| `GET/POST /api/v2/users`, `PATCH/DELETE /api/v2/users/{id}` | `UserCreationDto`, `UserUpdateDto`, `UserRepository` | done | admin |
| `PATCH /api/v2/users/me/password`, `PATCH /api/v2/users/{id}/password` | `PasswordUpdateDto`, `UpdatePasswordAsync` | done | host hashes |
| `GET/POST /api/v2/users/me/api-keys`, `DELETE .../{keyId}` | `ApiKeyDto`, `ApiKeyRequestDto`, `UserRepository` API key methods | done | only the hash is stored; key shown once; StripWolf addition `lastUsedDate` (last field, recorded at most hourly, `null` when never used) |
| `GET /api/v1/libraries`, `GET /api/v1/libraries/{id}` | `LibraryDto`, `LibraryRepository.ListAsync/GetAsync` | done | |
| `POST /api/v1/libraries`, `PATCH/DELETE /api/v1/libraries/{id}` | `LibraryCreationDto`, `LibraryUpdateDto`, `LibraryRepository` | done | admin; host validates the root |
| `POST /api/v1/libraries/{id}/scan`, `/analyze`, `/metadata/refresh` (and `/refresh-metadata`), `/empty-trash` | `ScanRepository` | done | background tasks |
| `GET /api/v1/series` (query filters) | `SeriesRepository.SearchAsync` | done | host builds an `allOf` from the query |
| `POST /api/v1/series/list` | `SearchRequestParser`, `SeriesRepository.SearchAsync` | done | |
| `POST /api/v1/series/list/alphabetical-groups` | `AlphabeticalGroupsAsync` | done | |
| `GET /api/v1/series/latest`, `/new`, `/updated` | `LatestAsync`, `NewAsync`, `UpdatedAsync` | done | |
| `GET /api/v1/series/{id}` | `SeriesRepository.GetAsync` | done | |
| `GET /api/v1/series/{id}/books` | `BookRepository.OfSeriesAsync` | done | |
| `PATCH /api/v1/series/{id}/metadata` | `SeriesMetadataUpdateDto`, `MetadataRepository.PatchSeriesAsync` | done | admin |
| `POST/DELETE /api/v1/series/{id}/read-progress` | `MarkSeriesReadAsync`, `MarkSeriesUnreadAsync` | done | |
| `GET /api/v1/series/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../thumbnails/{tid}/selected` | `ThumbnailRepository` | done | generated covers fit 300 × 300 like Komga's default thumbnail size (`StripWolf:ThumbnailWidth`/`ThumbnailHeight`; Komga's size setting is not offered through `/api/v1/settings`); strong ETag, 304, `Cache-Control: private, max-age=0, must-revalidate` (immutable with `?v=` the current thumbnail id, see deliberate additions); uploads admin only (multipart `file`, `selected`), max `ThumbnailUploadMaxBytes` (5 MB), decoded to verify, JPEG/PNG/WebP/GIF only (else 415), stored unchanged; select/delete answer 202; generated covers and local artwork cannot be deleted (400, as Komga); local artwork (`SIDECAR`) is listed and served like the others, as a cover made at the cover box (see "Deliberate deviations") |
| `POST /api/v1/series/{id}/analyze`, `/metadata/refresh` | `AnalyzeSeriesTask`, `RefreshSeriesMetadataTask` | done | admin, 202 |
| `GET /api/v1/series/{id}/collections` | `CollectionRepository.ListForSeriesAsync` | done | |
| `GET /api/v1/books` (query filters), `POST /api/v1/books/list` | `BookRepository.SearchAsync` | done | |
| `GET /api/v1/books/latest`, `/ondeck` | `LatestAsync`, `OnDeckAsync` | done | on-deck as Komga |
| `GET /api/v1/books/{id}` | `BookRepository.GetAsync` | done | |
| `GET /api/v1/books/{id}/previous`, `/next` | `SiblingInSeriesAsync` | done | |
| `GET /api/v1/books/{id}/pages` | `PageDto`, `GetPagesAsync` | done | plus `type`, `doublePage`, `bookmark` (see deliberate additions) |
| `GET /api/v1/books/{id}/pages/{n}`, `/thumbnail` | `GetPageInfosAsync`, `GetFileInfoAsync` | done | Core reads the archive; page thumbnails are JPEGs with a 300-pixel longest edge, as Komga's; `Cache-Control: private, max-age=0, must-revalidate` with a strong ETag (304), immutable with the current `?v=` (see deliberate additions) |
| `GET /api/v1/books/{id}/file`, `GET /api/v1/books/{id}/file/{name}` | `GetFileInfoAsync` | done | streamed with Range; the trailing name is ignored (Komga's download URL with a file name) |
| `GET /api/v1/books/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../thumbnails/{tid}/selected` | `ThumbnailRepository` | done | as for series |
| `POST /api/v1/books/{id}/analyze`, `/metadata/refresh` | `AnalyzeSeriesTask`, `RefreshSeriesMetadataTask` | done | admin, 202 |
| `DELETE /api/v1/books/{id}/file`, `DELETE /api/v1/series/{id}/file` | - | not planned | destructive file deletion is deliberately not offered |
| `PATCH /api/v1/books/{id}/metadata` | `BookMetadataUpdateDto`, `PatchBookAsync` | done | admin; `metadata.comicInfo` is read-only (ignored) |
| `PATCH/DELETE /api/v1/books/{id}/read-progress` | `ReadProgressUpdateDto`, `ReadProgressRepository.UpdateAsync/DeleteAsync` | done | `Invalid` → 400 |
| `GET /api/v1/books/{id}/readlists` | `ReadListRepository.ListForBookAsync` | done | |
| `GET/POST /api/v1/collections`, `GET/PATCH/DELETE /api/v1/collections/{id}` | `CollectionDto`, `CollectionRepository` | done | writes admin; `search`, `library_id`, `unpaged` |
| `GET /api/v1/collections/{id}/series` | `SeriesRepository.SearchAsync` with `collectionId` | done | Komga's series filters; sort fixed as Komga (`collection.number` when ordered, else title) |
| `GET /api/v1/collections/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../selected` | `ThumbnailRepository` | done | selected poster or a mosaic of the first four series covers; Komga has no previous/next for collections |
| `GET/POST /api/v1/readlists`, `GET/PATCH/DELETE /api/v1/readlists/{id}` | `ReadListDto`, `ReadListRepository` | done | writes admin |
| `GET /api/v1/readlists/{id}/books`, `.../books/{bookId}/previous|next` | `OfReadListAsync`, `SiblingInReadListAsync` | done | |
| `GET /api/v1/readlists/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../selected` | `ThumbnailRepository` | done | selected poster or a mosaic of the first four book covers |
| `GET /api/v1/genres`, `/tags`, `/tags/series`, `/tags/book`, `/sharing-labels`, `/publishers`, `/languages`, `/age-ratings`, `/series/release-dates` | `ReferentialRepository` | done | `library_id` (repeatable, narrows the access), `collection_id`, `series_id` and `readlist_id` (`tags/book`); one id each for the latter three |
| `GET /api/v1/authors`, `/api/v1/authors/names`, `/api/v1/authors/roles` | `AuthorsAsync`, `AuthorNamesAsync`, `AuthorRolesAsync` | done | deprecated v1 lists |
| `GET /api/v2/authors`, `/api/v2/authors/names`, `/api/v2/authors/roles` | `AuthorsAsync` | done | paged in the host (at most 10 000 authors), `search` (contains), `role`, `library_id`, `collection_id`, `series_id`, `readlist_id`; the other v2 referential lists (`/api/v2/genres` ...) are todo |
| OPDS | - | later | |

## Server-sent events

`GET /sse/v1/events` (`text/event-stream`), authenticated like every endpoint, implemented in `Endpoints/SseEndpoints.cs` and
`Events/EventHub.cs` (design and limits: `docs/architecture.md`, "Live updates"). Event names and JSON payloads are Komga's
(`SseController`, `interfaces/sse/dto`), DTOs in `Contracts/Komga/SseDtos.cs`:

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
| `StripWolfScanProgress` | `ScanProgressDto` (`docs/stripwolf-api.md`, "Task progress") | **StripWolf addition**, admins only (see below) |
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
- **Added event `StripWolfScanProgress`** (admins who can see the library, like `TaskQueueStatus`): the progress of a library scan or
  analysis, about once a second while it runs, once when it ends, and again when the conversions to CBZ queued after it advance
  (its `booksIgnored` and `conversions*` counts). Komga has no such event. It is safe for Komga clients
  because every Komga event is a *named* event: an `EventSource` delivers a named event only to listeners registered for that
  name (`onmessage` gets only unnamed events, whose type is `message`), and Komga's web client registers one listener per Komga
  event name, so a name it does not know is dropped by the browser; a client that parses the stream itself sees an unknown
  `event:` name and, like Komga's own clients, has no handler for it. The `StripWolf` prefix keeps it from clashing with a
  future Komga event.

## StripWolf extensions (`/api/stripwolf/v1/`)

| Endpoint | Contracts/Data | Endpoint |
|---|---|---|
| `GET capabilities` | `CapabilitiesDto`, `StripWolfFeatures` | done |
| `GET sync?since={cursor}&limit=`, `GET sync?continuation=` | `SyncResponseDto`, `SyncRepository.GetChangesAsync`, `GetSnapshotAsync` | done |
| `GET libraries/{id}/series` | `LibrarySeriesListDto`, `SeriesRepository.ListLibraryRowsAsync`, `LibraryCursorAsync` | done (strong ETag, 304) |
| `GET libraries/stats` | `LibraryStatsDto`, `LibraryRepository.StatsAsync` | done (totals per library over what the caller sees; Komga has no such endpoint, only Micrometer gauges under `/actuator/metrics`) |
| `GET series/{id}/books` | `SeriesBookListDto`, `BookRepository.SeriesRowsAsync` | done (compact rows of `GET /api/v1/series/{id}/books`) |
| `POST thumbnails` | `ThumbnailBatchRequestDto`, `ThumbnailRepository.GetCoversAsync` | done (binary `application/vnd.stripwolf.thumbnails`) |
| `PUT read-progress` | `ReadProgressBatchRequestDto`, `ReadProgressRepository.ApplyBatchAsync` | done |
| `POST uploads`, `GET`/`HEAD`/`PATCH`/`DELETE uploads/{id}`, `POST uploads/{id}/complete` | `UploadCreateDto`, `UploadSessionDto`, `UploadRepository`, host `UploadService` | done (`UPLOAD` role; `BOOK_REPLACE` too with `replacesBookId`) |
| `POST libraries/{id}/books` (multipart) | `UploadService.UploadDirectAsync` | done (`UPLOAD` role; `BOOK_REPLACE` too with `replacesBookId`) |
| `GET libraries/{id}/folders` | `LibraryFoldersDto`, `UploadRepository.ListSeriesFoldersAsync` | done (`UPLOAD` role) |
| `GET ignored`, `GET ignored/summary`, `POST`/`DELETE ignored/{id}/include`, `POST`/`DELETE books/{id}/ignore` | `IgnoredFileDto`, `IgnoredSummaryDto`, `IgnoredFileRepository` | done (admins) |
| `POST pairing`, `GET`/`DELETE pairing/{id}`, `POST pairing/redeem` and `POST pairing/sign-in` (both anonymous) | `PairingDto`, `PairingStatusDto`, `PairingResultDto`, `PairingSignInDto`, `PairingRepository`, host `PairingCodes`, `ShortCodeGuard` | done (`purpose` `app` or `browser`) |
| `GET conversions`, `POST conversions/{bookId}` | `ConversionOverviewDto`, `ConversionService.GetOverviewAsync`, `ConvertNowAsync` | done (admins) |
| `GET tasks/progress` | `TasksProgressDto`, `ScanProgressDto`, `LibraryCountsDto`, host `ScanProgressTracker` | done (admins; also the event `StripWolfScanProgress`; per scan the ignored books and the conversions queued after it, with `?libraries=true` each library's conversion and ignored-file counts) |
| `GET books/{id}/file`, `DELETE books/{id}` | `BookFileStateDto`, `UploadRepository.GetFileStateAsync`, `DeleteBookAsync` | done |
| `GET books/{id}/file?format=cbz`, `GET`/`POST books/{id}/conversion` | `ConversionStatusDto`, host `ConversionService` | done (the download and `POST` need `FILE_DOWNLOAD`) |
| `POST users/me/logout-everywhere` | `UserRepository` (security stamp) | done (`docs/api-auth.md`) |

Wire formats with examples: `docs/stripwolf-api.md`.
