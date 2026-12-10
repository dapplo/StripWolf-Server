# Komga compatibility

What StripWolf Server implements of Komga's REST API, and how far each part is done. Komga's JSON field names, the Spring `Page` shape, the sort syntax and the status codes must stay exact. The StripWolf client parses them (`KomgaJson.cs`).

State columns:

- **Contracts/Data**: the DTOs (`StripWolf.Server.Contracts`) and the repository method (`StripWolf.Server.Data`) exist and are tested.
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
- `PATCH .../read-progress` with `completed: true` accepts `page: 0` (StripWolf sends it); Komga rejects only a missing page with `completed: false`, and so does this server.
- `search_regex` is not run as a regex: only the prefix forms clients send (`^text.*` with `\` escapes, `^[0-9].*`) on `TITLE`/`TITLE_SORT` are translated to `beginsWith`; any other pattern is a 400 (no ReDoS).
- Anonymous requests to unknown `/api/...` paths answer 401 (authentication comes first); authenticated ones get a 404 error body. Other unknown paths serve the browser client's `index.html`.
- Archives are read as ZIP/CBZ, RAR/CBR and 7z/CB7. PDF and EPUB pages are not served. Solid RAR and 7z archives have to be decompressed from the start up to the requested page, so random page access in them is slow; CBZ is recommended.

## Endpoints

| Endpoint | Contracts/Data | Endpoint | Notes |
|---|---|---|---|
| `GET /api/v1/actuator/info` | `ActuatorInfoDto` | done | `build.version` |
| `GET /api/v1/claim`, `POST /api/v1/claim` | `ClaimStatusDto`, `UserRepository.CountAsync/CreateAsync` | done | |
| `GET /api/v2/users/me` | `UserDto`, `UserRepository.GetAsync` | done | |
| `GET/POST /api/v2/users`, `PATCH/DELETE /api/v2/users/{id}` | `UserCreationDto`, `UserUpdateDto`, `UserRepository` | done | admin |
| `PATCH /api/v2/users/me/password`, `PATCH /api/v2/users/{id}/password` | `PasswordUpdateDto`, `UpdatePasswordAsync` | done | host hashes |
| `GET/POST /api/v2/users/me/api-keys`, `DELETE .../{keyId}` | `ApiKeyDto`, `ApiKeyRequestDto`, `UserRepository` API key methods | done | only the hash is stored; key shown once |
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
| `GET /api/v1/series/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../thumbnails/{tid}/selected` | `ThumbnailRepository` | done | strong ETag, 304; uploads admin only (multipart `file`, `selected`), max `ThumbnailUploadMaxBytes` (5 MB), decoded to verify, JPEG/PNG/WebP/GIF only (else 415), stored unchanged; select/delete answer 202; generated covers cannot be deleted (400) |
| `POST /api/v1/series/{id}/analyze`, `/metadata/refresh` | `AnalyzeSeriesTask`, `RefreshSeriesMetadataTask` | done | admin, 202 |
| `GET /api/v1/series/{id}/collections` | `CollectionRepository.ListForSeriesAsync` | done | |
| `GET /api/v1/books` (query filters), `POST /api/v1/books/list` | `BookRepository.SearchAsync` | done | |
| `GET /api/v1/books/latest`, `/ondeck` | `LatestAsync`, `OnDeckAsync` | done | on-deck as Komga |
| `GET /api/v1/books/{id}` | `BookRepository.GetAsync` | done | |
| `GET /api/v1/books/{id}/previous`, `/next` | `SiblingInSeriesAsync` | done | |
| `GET /api/v1/books/{id}/pages` | `PageDto`, `GetPagesAsync` | done | |
| `GET /api/v1/books/{id}/pages/{n}`, `/thumbnail` | `GetPageInfosAsync`, `GetFileInfoAsync` | done | Core reads the archive |
| `GET /api/v1/books/{id}/file` | `GetFileInfoAsync` | done | streamed with Range |
| `GET /api/v1/books/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../thumbnails/{tid}/selected` | `ThumbnailRepository` | done | as for series |
| `POST /api/v1/books/{id}/analyze`, `/metadata/refresh` | `AnalyzeSeriesTask`, `RefreshSeriesMetadataTask` | done | admin, 202 |
| `DELETE /api/v1/books/{id}/file`, `DELETE /api/v1/series/{id}/file` | - | not planned | destructive file deletion is deliberately not offered |
| `PATCH /api/v1/books/{id}/metadata` | `BookMetadataUpdateDto`, `PatchBookAsync` | done | admin |
| `PATCH/DELETE /api/v1/books/{id}/read-progress` | `ReadProgressUpdateDto`, `ReadProgressRepository.UpdateAsync/DeleteAsync` | done | `Invalid` → 400 |
| `GET /api/v1/books/{id}/readlists` | `ReadListRepository.ListForBookAsync` | done | |
| `GET/POST /api/v1/collections`, `GET/PATCH/DELETE /api/v1/collections/{id}` | `CollectionDto`, `CollectionRepository` | done | writes admin; `search`, `library_id`, `unpaged` |
| `GET /api/v1/collections/{id}/series` | `SeriesRepository.SearchAsync` with `collectionId` | done | Komga's series filters; sort fixed as Komga (`collection.number` when ordered, else title) |
| `GET /api/v1/collections/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../selected` | `ThumbnailRepository` | done | selected poster or a mosaic of the first four series covers; Komga has no previous/next for collections |
| `GET/POST /api/v1/readlists`, `GET/PATCH/DELETE /api/v1/readlists/{id}` | `ReadListDto`, `ReadListRepository` | done | |
| `GET /api/v1/readlists/{id}/books`, `.../books/{bookId}/previous|next` | `OfReadListAsync`, `SiblingInReadListAsync` | done | |
| `GET /api/v1/readlists/{id}/thumbnail`, `GET/POST .../thumbnails`, `GET/DELETE .../thumbnails/{tid}`, `PUT .../selected` | `ThumbnailRepository` | done | selected poster or a mosaic of the first four book covers |
| `GET /api/v1/genres`, `/tags`, `/tags/series`, `/tags/book`, `/sharing-labels`, `/publishers`, `/languages`, `/age-ratings`, `/series/release-dates` | `ReferentialRepository` | done | `library_id` (repeatable, narrows the access), `collection_id`, `series_id` and `readlist_id` (`tags/book`); one id each for the latter three |
| `GET /api/v1/authors`, `/api/v1/authors/names`, `/api/v1/authors/roles` | `AuthorsAsync`, `AuthorNamesAsync`, `AuthorRolesAsync` | done | deprecated v1 lists |
| `GET /api/v2/authors`, `/api/v2/authors/names`, `/api/v2/authors/roles` | `AuthorsAsync` | done | paged in the host (at most 10 000 authors), `search` (contains), `role`, `library_id`, `collection_id`, `series_id`, `readlist_id`; the other v2 referential lists (`/api/v2/genres` ...) are todo |
| OPDS | - | later | |

## StripWolf extensions (`/api/stripwolf/v1/`)

| Endpoint | Contracts/Data | Endpoint |
|---|---|---|
| `GET capabilities` | `CapabilitiesDto`, `StripWolfFeatures` | done |
| `GET sync?since={cursor}&limit=`, `GET sync?continuation=` | `SyncResponseDto`, `SyncRepository.GetChangesAsync`, `GetSnapshotAsync` | done |
| `GET libraries/{id}/series` | `LibrarySeriesListDto`, `SeriesRepository.ListLibraryRowsAsync`, `LibraryCursorAsync` | done (strong ETag, 304) |
| `POST thumbnails` | `ThumbnailBatchRequestDto`, `ThumbnailRepository.GetCoversAsync` | done (binary `application/vnd.stripwolf.thumbnails`) |
| `PUT read-progress` | `ReadProgressBatchRequestDto`, `ReadProgressRepository.ApplyBatchAsync` | done |

Wire formats with examples: `docs/stripwolf-api.md`.
