# Komga compatibility

What StripWolf Server implements of Komga's REST API, and how far each part is done. Komga's JSON field names, the Spring `Page` shape, the sort syntax and the status codes must stay exact. The StripWolf client parses them (`KomgaJson.cs`).

State columns:

- **Contracts/Data**: the DTOs (`StripWolf.Server.Contracts`) and the repository method (`StripWolf.Server.Data`) exist and are tested.
- **Endpoint**: the Minimal API endpoint in the host (`StripWolf.Server`). `todo` until the host author wires it up.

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

## Endpoints

| Endpoint | Contracts/Data | Endpoint | Notes |
|---|---|---|---|
| `GET /api/v1/actuator/info` | `ActuatorInfoDto` | todo | `build.version` |
| `GET /api/v1/claim`, `POST /api/v1/claim` | `ClaimStatusDto`, `UserRepository.CountAsync/CreateAsync` | todo | |
| `GET /api/v2/users/me` | `UserDto`, `UserRepository.GetAsync` | todo | |
| `GET/POST /api/v2/users`, `PATCH/DELETE /api/v2/users/{id}` | `UserCreationDto`, `UserUpdateDto`, `UserRepository` | todo | admin |
| `PATCH /api/v2/users/me/password`, `PATCH /api/v2/users/{id}/password` | `PasswordUpdateDto`, `UpdatePasswordAsync` | todo | host hashes |
| `GET/POST /api/v2/users/me/api-keys`, `DELETE .../{keyId}` | `ApiKeyDto`, `ApiKeyRequestDto`, `UserRepository` API key methods | todo | only the hash is stored; key shown once |
| `GET /api/v1/libraries`, `GET /api/v1/libraries/{id}` | `LibraryDto`, `LibraryRepository.ListAsync/GetAsync` | todo | |
| `POST /api/v1/libraries`, `PATCH/DELETE /api/v1/libraries/{id}` | `LibraryCreationDto`, `LibraryUpdateDto`, `LibraryRepository` | todo | admin; host validates the root |
| `POST /api/v1/libraries/{id}/scan`, `/analyze`, `/refresh-metadata`, `/empty-trash` | `ScanRepository` | todo | background tasks |
| `GET /api/v1/series` (query filters) | `SeriesRepository.SearchAsync` | todo | host builds an `allOf` from the query |
| `POST /api/v1/series/list` | `SearchRequestParser`, `SeriesRepository.SearchAsync` | todo | |
| `POST /api/v1/series/list/alphabetical-groups` | `AlphabeticalGroupsAsync` | todo | |
| `GET /api/v1/series/latest`, `/new`, `/updated` | `LatestAsync`, `NewAsync`, `UpdatedAsync` | todo | |
| `GET /api/v1/series/{id}` | `SeriesRepository.GetAsync` | todo | |
| `GET /api/v1/series/{id}/books` | `BookRepository.OfSeriesAsync` | todo | |
| `PATCH /api/v1/series/{id}/metadata` | `SeriesMetadataUpdateDto`, `MetadataRepository.PatchSeriesAsync` | todo | admin |
| `POST/DELETE /api/v1/series/{id}/read-progress` | `MarkSeriesReadAsync`, `MarkSeriesUnreadAsync` | todo | |
| `GET /api/v1/series/{id}/thumbnail`, `/thumbnails`, `POST/PUT/DELETE .../thumbnails/{tid}` | `ThumbnailRepository` | todo | host streams files |
| `GET /api/v1/series/{id}/collections` | `CollectionRepository.ListForSeriesAsync` | todo | |
| `GET /api/v1/books` (query filters), `POST /api/v1/books/list` | `BookRepository.SearchAsync` | todo | |
| `GET /api/v1/books/latest`, `/ondeck` | `LatestAsync`, `OnDeckAsync` | todo | on-deck as Komga |
| `GET /api/v1/books/{id}` | `BookRepository.GetAsync` | todo | |
| `GET /api/v1/books/{id}/previous`, `/next` | `SiblingInSeriesAsync` | todo | |
| `GET /api/v1/books/{id}/pages` | `PageDto`, `GetPagesAsync` | todo | |
| `GET /api/v1/books/{id}/pages/{n}`, `/thumbnail` | `GetPageInfosAsync`, `GetFileInfoAsync` | todo | Core reads the archive |
| `GET /api/v1/books/{id}/file` | `GetFileInfoAsync` | todo | streamed with Range |
| `GET /api/v1/books/{id}/thumbnail`, `/thumbnails`, ... | `ThumbnailRepository` | todo | |
| `PATCH /api/v1/books/{id}/metadata` | `BookMetadataUpdateDto`, `PatchBookAsync` | todo | admin |
| `PATCH/DELETE /api/v1/books/{id}/read-progress` | `ReadProgressUpdateDto`, `ReadProgressRepository.UpdateAsync/DeleteAsync` | todo | `Invalid` → 400 |
| `GET /api/v1/books/{id}/readlists` | `ReadListRepository.ListForBookAsync` | todo | |
| `GET/POST /api/v1/collections`, `GET/PATCH/DELETE /api/v1/collections/{id}` | `CollectionDto`, `CollectionRepository` | todo | |
| `GET /api/v1/collections/{id}/series` | `SeriesRepository.SearchAsync` with `collectionId` | todo | `collection.number` sort |
| `GET/POST /api/v1/readlists`, `GET/PATCH/DELETE /api/v1/readlists/{id}` | `ReadListDto`, `ReadListRepository` | todo | |
| `GET /api/v1/readlists/{id}/books`, `.../books/{bookId}/previous|next` | `OfReadListAsync`, `SiblingInReadListAsync` | todo | |
| `GET /api/v1/genres`, `/tags`, `/tags/series`, `/tags/book`, `/sharing-labels`, `/publishers`, `/languages`, `/age-ratings`, `/series/release-dates` | `ReferentialRepository` | todo | scope by `library_id`, `collection_id`, `series_id`, `readlist_id` |
| `GET /api/v2/authors`, `/api/v1/authors/names`, `/api/v1/authors/roles` | `AuthorsAsync`, `AuthorNamesAsync`, `AuthorRolesAsync` | todo | host pages the list |
| OPDS | - | later | |

## StripWolf extensions (`/api/stripwolf/v1/`)

| Endpoint | Contracts/Data | Endpoint |
|---|---|---|
| `GET capabilities` | `CapabilitiesDto`, `StripWolfFeatures` | todo |
| `GET sync?since={cursor}&limit=` | `SyncResponseDto`, `SyncRepository.GetChangesAsync` | todo |
| `GET libraries/{id}/series` | `LibrarySeriesListDto`, `SeriesRepository.ListLibraryRowsAsync` | todo |
| `POST thumbnails` | `ThumbnailBatchRequestDto`, `ThumbnailBatchEntryDto`, `ThumbnailRepository.GetCoversAsync` | todo |
| `PUT read-progress` | `ReadProgressBatchRequestDto`, `ReadProgressRepository.ApplyBatchAsync` | todo |
