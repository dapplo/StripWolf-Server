# Architecture

StripWolf Server serves a comic collection to the StripWolf client (through a Komga-compatible REST API plus faster StripWolf-specific endpoints) and to the browser (a Blazor WebAssembly reader). Goals, in this order: **secure, fast, small**.

## Projects

| Project | Role | Depends on |
|---|---|---|
| `StripWolf.Server.Contracts` | JSON DTOs: Komga-compatible (`Komga/`) and StripWolf extensions (`StripWolf/`), with their source-generated `JsonSerializerContext` | nothing |
| `StripWolf.Server.Core` | Comic handling without storage or HTTP: archive readers, ComicInfo.xml, media-type detection, natural page sorting, image conversion and thumbnails (ImageSharp), file hashing | nothing |
| `StripWolf.Server.Data` | SQLite: migrations, repositories, search-condition to SQL translation, ids | Contracts |
| `StripWolf.Server` | Host and composition root: Minimal API endpoints, authentication, scanner and background tasks, serves the client | all of the above, ServiceDefaults |
| `StripWolf.Server.Client` | Blazor WebAssembly UI: browse, read, administer | Contracts |
| `StripWolf.Server.ServiceDefaults` | Aspire defaults: OpenTelemetry (only when an OTLP endpoint is set), health checks | nothing |
| `StripWolf.Server.AppHost` | Aspire app host for local development (dashboard) | launches the server |

The server is published with Native AOT into a chiseled `runtime-deps` image (no .NET runtime, no shell, non-root). See `CLAUDE.md` for the AOT rules.

## Configuration

Section `StripWolf` (environment: `StripWolf__Name`):

| Key | Default | Meaning |
|---|---|---|
| `DataPath` | `./data` (`/data` in the image) | `stripwolf.db`, `thumbnails/`, `secret.key` (64 random bytes, mode 600: signs session cookies and keys the API-key HMAC; back it up with the database, losing it invalidates every API key and session) |
| `AdminEmail`, `AdminPassword` | unset | Creates the first admin on an empty database; otherwise the first visitor claims the server in the browser (like Komga) |
| `ScanOnStartup` | `true` | Scan all libraries when the server starts |
| `ThumbnailWidth`, `ThumbnailHeight` | 300 × 400 | Bounding box of generated covers (same as the StripWolf client) |
| `MaxImagePixels` | 100 000 000 | Larger pages are refused for decoding (decompression-bomb guard) |
| `ImageWorkers` | 2 | Concurrent image decode/encode operations |
| `LibraryRoots` | empty | When set (`StripWolf__LibraryRoots__0=/comics`), library roots must be inside one of these folders |
| `OpenArchives`, `ArchiveIdleSeconds` | 4, 120 | Archives kept open for page streaming, and when an unused one is closed |
| `SessionHours`, `RememberMeDays` | 12, 30 | Lifetime of a browser session cookie without / with "remember me" |
| `MinPasswordLength` | 8 | Minimum length of new passwords |
| `PasswordIterations` | 600 000 | PBKDF2 iterations for new hashes (existing hashes keep theirs) |
| `MaxRequestBodyBytes` | 1 MiB | Request body limit (JSON bodies) |
| `ThumbnailUploadMaxBytes` | 5 MiB | Size limit of an uploaded poster (`POST .../thumbnails`, admins); the body limit is raised for that endpoint only |
| `ForwardedHeaders:Enabled`, `KnownProxies`, `KnownNetworks` | off | Honour `X-Forwarded-For`/`-Proto` from these proxies (loopback is always trusted), for HTTPS termination in a reverse proxy |

Libraries are created through the API/UI (a name and a root folder inside the container, e.g. `/comics`), as in Komga.

## Identity and access

- **Users** have an email, a password and roles: `ADMIN`, `FILE_DOWNLOAD`, `PAGE_STREAMING` (Komga's role names; `USER` is implicit). A user sees all libraries or a chosen subset; every repository query takes the caller's `LibraryAccess` so restricted users can never reach other libraries by id.
- **Passwords**: PBKDF2-HMAC-SHA256, 600 000 iterations, per-user random salt, stored as `pbkdf2-sha256$iterations$salt$hash`. Compared in constant time.
- **API keys** (what StripWolf uses): 32 random bytes as 64 hex characters, shown once; only an HMAC-SHA256 of the key (keyed with a value derived from `secret.key`) is stored. Sent as `X-API-Key`.
- **Authentication schemes**, all resolved by one handler:
  1. `X-API-Key` header.
  2. `Authorization: Basic` (Komga clients). Verified credentials are cached for a few minutes, keyed by an HMAC of the header with a per-process random key, so PBKDF2 does not run on every request.
  3. Session cookie `stripwolf_session` for the browser (`HttpOnly`, `SameSite=Strict`, `Secure` when the request is HTTPS), issued when a Basic-authenticated request to `GET /api/v2/users/me` asks for it, removed by `POST /api/logout`. The value is a token signed with HMAC-SHA256 (no server-side session store) and bound to the user's security stamp and password hash, so a password change or `POST /api/stripwolf/v1/users/me/logout-everywhere` ends every session. Details and request examples: `docs/api-auth.md`.
- **OIDC** will be added later as a fourth scheme; nothing else should assume passwords exist.
- **Brute force**: failed logins are rate limited per client address (IPv6 per /64) and per account, in memory and bounded: 5 free attempts, then an exponential delay (at most 15 minutes per address, 1 minute per account). A blocked client gets 429 with `Retry-After` and its credentials are not checked. Unknown emails cost the same PBKDF2 work as wrong passwords.
- **CSRF**: cookie-authenticated unsafe methods must carry the header `X-Requested-With: XMLHttpRequest`; API-key and Basic requests are not affected.
- **Public endpoints** (everything else needs an authenticated user): `/health`, `/alive`, the static client files, `GET /api/v1/claim`, `POST /api/v1/claim` (only while no user exists).
- **Headers**: `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `X-Frame-Options: DENY`, and a Content-Security-Policy that allows only same-origin scripts (plus `wasm-unsafe-eval` for Blazor), images from `self`/`blob:`/`data:`.
- **Untrusted input**: library roots are canonicalized; a book path must stay under its library root; archive entry names are never used as file-system paths; entry counts, entry sizes and image dimensions are bounded.

## Storage

SQLite in WAL mode, `synchronous=NORMAL`, `foreign_keys=ON`, one writer connection guarded by a lock and pooled read connections. Ids are 13-character time-sortable TSIDs (Crockford base32), like Komga's.

Tables (see `StripWolf.Server.Data/Migrations`): `library`, `series`, `series_metadata` (+ `series_genre`, `series_tag`, `series_sharing_label`, `series_link`, `series_alternate_title`), `book`, `book_metadata` (+ `book_author`, `book_tag`, `book_link`), `book_comicinfo` (+ `book_character`, `book_team`, `book_location`: the ComicInfo values Komga does not keep, see `docs/comicinfo.md`), `media` (status, media type, page count, comment), `media_page` (number, file name, media type, width, height, size, ComicInfo page type, double page, bookmark), `user`, `user_library`, `api_key`, `read_progress` (user, book, page, completed, read date, device), `collection` + `collection_series`, `readlist` + `readlist_book`, `thumbnail` (owner type and id, kind, selected, file name, size, dimensions), `search_fts` (FTS5 over series and book titles), `change_log` (monotonic sequence of changed entities, feeding the StripWolf sync endpoint).

Thumbnails are files under `DataPath/thumbnails/` (served with `ETag`/`If-None-Match`), not blobs, so SQLite stays small and responses can stream from disk.

Timestamps are stored as UTC ISO-8601 text and serialized exactly as Komga does: `yyyy-MM-dd'T'HH:mm:ss'Z'`.

## Scanning

As in Komga: each folder under a library root that directly contains book files is a **series** (named after the folder); each `.cbz/.zip/.cbr/.rar/.cb7/.7z/.cbt/.tar/.pdf/.epub` file is a **book**. Files directly in the root are one-shot series.

1. **Scan** (cheap): walk the tree, compare path + size + modification time with the database, add/update/soft-delete series and books.
2. **Analyze** (per new or changed book, background queue): detect the real format by magic bytes, list the image entries in natural order, record page media types, read `ComicInfo.xml`, generate the cover thumbnail, then hash the file (XXH128, as Komga).
3. **Metadata**: ComicInfo fields fill book metadata (title, number, summary, release date, authors by role, tags, links, ISBN/GTIN) and series metadata (series title, publisher, age rating, language, genres, reading direction from `Manga`, total book count from `Count`), unless that field is locked by a manual edit. `SeriesGroup` feeds collections, `StoryArc`/`StoryArcNumber` and `AlternateSeries` feed read lists (as Komga). Every other ComicInfo element is kept too (read-only `metadata.comicInfo`), and the `Pages` list gives each page its types, double-page flag and bookmark; the cover is the first `FrontCover` page. The mapping of every element: `docs/comicinfo.md`.

One background worker processes tasks from a bounded channel; image work is limited by `ImageWorkers`. A scan runs at startup, on demand (`POST /api/v1/libraries/{id}/scan`) and on each library's interval.

## Reading

`GET /api/v1/books/{id}/pages` lists the pages with ComicInfo's page type, double-page flag and bookmark; page numbers always follow the archive (a page typed `Deleted` is listed and served; the browser reader skips it). `GET /api/v1/books/{id}/pages/{n}` streams one page straight from the archive entry (1-based, `zero_based=true` supported). `convert=jpeg|png` and the `Accept` header trigger conversion only when needed (e.g. TIFF for a browser). A small LRU keeps the last few archives open so consecutive pages do not reopen the file. Page thumbnails and book files (`/file`, with `Range`, `ETag`, `If-Range`) are streamed, never buffered whole.

Solid RAR and 7z archives can only be decompressed from the start, so reading page *n* decompresses every page before it: page access in large solid archives is slow and costs CPU on a NAS. CBZ (or non-solid RAR) is recommended; the archive cache (`OpenArchives`) helps only within one archive.

PDF pages (server-side rendering) and EPUB are not served yet; such books are analyzed as `UNSUPPORTED`.

## APIs

- **Komga-compatible**: `/api/v1/...` and `/api/v2/users/...` with Komga's field names, paging object, sort syntax (`sort=metadata.titleSort,asc`) and search conditions (`POST /api/v1/series/list`, `POST /api/v1/books/list`). `docs/komga-compatibility.md` lists every endpoint and its state. `GET /api/v1/actuator/info` returns `build.version` (StripWolf reads it).
- **StripWolf extensions** under `/api/stripwolf/v1/`: designed for few round trips and small payloads.
  - `GET capabilities`: server version, feature flags and limits, so the client can detect this server.
  - `GET sync`: without a cursor a paged full pass over everything the user can see; with `since={cursor}` every series, book, read-progress change and deletion since the cursor, with the next cursor (replaces one `GET /books/{id}` per book). A too old cursor or an access change answers `resync`.
  - `GET libraries/{id}/series`: the whole library as compact rows (id, title, sort title, counts, cover ETag) in one compressed response.
  - `POST thumbnails`: several covers by id in one streamed binary response (skipping the ones whose ETag the client already has).
  - `PUT read-progress`: a batch of progress updates, each resolved with last-writer-wins on its timestamp.
  - Wire formats and examples: `docs/stripwolf-api.md`.
- **OPDS**: later.

## Client (browser)

Blazor WebAssembly, served as static files by the server, talking to the same API with the session cookie. Pages: first-run setup (claim), sign in, home (keep reading, on deck, recently added), libraries, series, book, reader (single/double page, continuous scroll, left-to-right and right-to-left, fit modes, keyboard/touch/click zones, preloading, progress sync), search, collections, read lists, metadata editing, administration (libraries, users, API keys, tasks).
