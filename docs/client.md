# Browser client

`src/StripWolf.Server.Client` is the browser UI: a Blazor WebAssembly app that the host serves as static files.
It talks to the server only through HTTP and only to the StripWolf API (`/api/stripwolf/v1/...`, `docs/stripwolf-api.md`), using the DTOs from `StripWolf.Server.Contracts` and the
source-generated `KomgaJsonContext` / `StripWolfJsonContext`, and for the admin pages the admin API (`/api/stripwolf/v1/admin/...`) with
`StripWolf.Server.Contracts.Admin` and its `AdminJsonContext` (no reflection-based JSON).

## Structure

| Folder | Content |
|---|---|
| `Services/` | `ApiClient` (one typed method per route), `Session` (current user, sign-in redirects), `UploadQueue` (uploads, see below), `Toaster`, `Interop` (all JS calls, guarded), `Prefs` (reader preferences and the file-locations choice in `localStorage`), `SearchBody` (Komga search JSON), `SearchScopes` (the search's library/shelf choice), `Text` (every UI string) |
| `Logic/` | Pure, unit-tested logic: reader spreads, input zones, page URLs, safe links, browse URL state, metadata edit diffing, password strength, `Capabilities` (what the user may do, exactly the server's policies: ADMIN does not imply FILE_DOWNLOAD or PAGE_STREAMING, as in Komga) |
| `Components/` | Reusable parts: cards, shelves, dialogs, editors, infinite-scroll sentinel |
| `Layout/` | `MainLayout` (app bar and drawer), `BareLayout` (sign-in, claim), `ReaderLayout` |
| `Pages/` | One component per route; the reader is `Pages/Reader.razor` plus `wwwroot/js/reader.js` |
| `wwwroot/` | `index.html`, `css/app.css` (hand-written, dark and light theme), `js/*.js` (ES modules, no libraries), PWA manifest and icons |
| `Mock/` | `mock-server.mjs`, a development stand-in for the API (not part of the build output) |

Tests live in `tests/StripWolf.Server.Tests/Client/`.

## Authentication

- `GET /api/stripwolf/v1/claim` decides whether the first-run claim page is shown; `POST /api/stripwolf/v1/claim` creates the admin.
- Sign-in is `GET /api/stripwolf/v1/users/me?remember-me=true` with Basic credentials once; the server answers with a
  session cookie. The password is never stored. Afterwards every request (and every image) authenticates with the cookie.
- Every request carries `X-Requested-With: XMLHttpRequest`, so the server must answer 401 without a
  `WWW-Authenticate: Basic` header (no browser password prompt) and can use the header as CSRF protection.
- A 401 on any call sends the user to `/login?returnUrl=...`; 429 shows the `Retry-After` delay. After signing in the client
  goes to `returnUrl` only when it is a plain relative path of the app (`Logic/ReturnPath.cs`: no scheme, host, leading slash,
  whitespace or control character), so a sign-in link cannot send the user to another site.
- Sign-out is `POST /api/stripwolf/v1/logout`.
- `localStorage` only holds the theme, reader preferences, whether file locations are shown, the rows of the home page, their order and its libraries, whether the book page shows its
  cover as a 3D book and whether right-to-left series open right to left (Account, "Reading", on by default; a series' own
  reader settings win) and how long the reader keeps the screen on (Account, "Reading", 10 minutes by default) (`sw.theme`, `sw.reader.defaults`, `sw.reader.series.{id}`, `sw.fileLocations.{userId}`,
  `sw.home.{userId}`: the row names in order, hidden ones with a leading minus, `sw.homeLibraries.{userId}`: the ids of the libraries the home page leaves out,
  `sw.bookCover3d.{userId}`, `sw.reader.followRtl.{userId}`, `sw.reader.book.{id}`: the direction picked in the reader for a book
  with its own reading direction, `sw.reader.keepScreenOn.{userId}`: minutes, 0 off, -1 as long as a book is open, `sw.offline.{userId}`: see "Reading offline").

## Plain HTTP on a host name

Browsers treat `http://nas:25600` or `http://192.168.1.10:25600` as an insecure origin (only HTTPS and localhost are secure
contexts) and hide the APIs that need one. The client works there anyway:

- `crypto.subtle` is missing, and the .NET WebAssembly loader refuses to start without it ("This engine doesn't support
  crypto.subtle"), although the runtime only uses it for an optional startup cache that it skips on insecure origins.
  `js/insecure-origin.js`, loaded before `blazor.webassembly.js`, puts a stand-in there whose methods reject. Nothing else in the
  client uses Web Crypto (.NET's own hashing in WebAssembly is managed code).
- `navigator.clipboard` is missing: copying (API keys, pairing codes) falls back to `document.execCommand('copy')`.
- The sign-in and setup pages show a notice that the connection is not encrypted (`InsecureNotice`).
- The server sends `Cross-Origin-Opener-Policy` only where the browser honours it (HTTPS, localhost), so the console stays clean.

`tests/e2e` signs in over `http://stripwolf.test:<port>` (mapped to 127.0.0.1) to keep this working.

## Content Security Policy

The app runs under `default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' data: blob:`.
To make that work:

- No inline scripts or event handlers; `index.html` loads `js/theme.js`, `js/insecure-origin.js` and Blazor only.
- `WasmFingerprintAssets=false`: with fingerprinting Blazor injects an inline `<script type="importmap">`, which
  `script-src 'self'` blocks. The server therefore serves `index.html`, the SPA fallback and every non-fingerprinted
  static file with `Cache-Control: no-cache` and an ETag (304 on `If-None-Match`), Brotli/gzip where the client accepts it.
- `OverrideHtmlAssetPlaceholders=false` and a plain `<script src="_framework/blazor.webassembly.js">`: the
  `#[.{fingerprint}]` placeholders are only rewritten by the client's own publish, not when the host publishes it as
  static web assets, and an unresolved placeholder is a 401/MIME error in production (`StaticClientTests` guards this).
- No `style` attributes in markup; dynamic values (progress, reader sizes) use `<progress>`, CSS classes or CSSOM from JS modules,
  which CSP allows.
- No `MarkupString` on server data; external links are limited to `http`/`https` and open with `rel="noopener noreferrer"`.

## Reading offline

The comics opened last stay on the device, so reading goes on without the server; Account › Reading sets how much space they may
use (`sw.offline.{userId}` in MB, 1 GB by default, 0 off). It needs a secure context (HTTPS or localhost): without one, or with the
browser's data saver on, nothing is stored and the client works as before. Books and series have "Keep offline" on top of that: those
comics stay until they are removed, whatever the limit and the data saver say. `Pages/Downloads.razor` lists both kinds; the home page shows the same list
(`Components/OfflineShelves.razor`) in place of its rows when the server cannot be reached.

- **`js/offline.js`** (called by `Services/OfflineBooks.cs` once the first page is on screen) registers the service worker and stores the
  open book: the answers the reader opens it with (`Logic/OfflineReading.cs`: book, pages, panels, bookmarks, next, previous, series), its cover and its page images, one
  at a time from the current page on, under the same versioned addresses the reader uses. It stops when the reader closes and goes on the next time the
  book opens. When the limit is reached, the books opened longest ago go. A changed book has other page addresses: its old pages go.
  The requests carry `X-StripWolf-Refresh: live`, so they do not hold up a scan.
- **The chosen books** are `pinned` in the list and are stored by the queue in `Services/OfflineBooks.cs`, one book at a time while the site is open, on
  every page and again after a reload; the book open in the reader goes first. Downloads need an open site: Background Fetch, which would go on without one,
  is being deprecated in Chromium. Choosing a book asks the browser for persistent storage (`navigator.storage.persist`; Firefox asks
  the user). When the browser has no more room, the opened books go before a chosen one is marked as "no room". A chosen book that changes on the server is stored again the next time it is opened.
- **The reader's thumbnail strip** marks the pages on the device (`OfflineBooks.StoredPagesAsync`) and follows them while they come in.
- **`js/offline-store.js`** is the storage both sides share: page images and answers in Cache Storage (`stripwolf-books`), the list of kept
  books, the unsent reading progress and the owner in IndexedDB (`stripwolf-offline`).
- **`service-worker.js`** passes every request to the server and only steps in when the server cannot be reached: the request fails, takes longer
  than 5 seconds while there is a kept answer, or a proxy answers 502, 503 or 504 (the server's own starting page, `X-StripWolf-Starting`, is passed on).
  For the next 10 seconds kept answers are then used at once. Only kept page images are answered from the device first (their address names
  the version). `books/{id}/overview`, which the book page asks for, is put together from the kept answers (the book, its series' details, the
  bookmarks, the neighbours on this device). It handles the routes the reader and the book page need and nothing else; uploads, downloads, events and administration do not pass through it.
- **The client's own files** are kept per build (`stripwolf-shell-{version}`), from the list with hashes the SDK writes (`service-worker-assets.js`).
  A tab opened from the kept files loads all of them from there, so it never mixes two builds. Online the server's files are always used, so an
  update shows at once.
- **Reading progress** (`PATCH books/{id}/read-progress`) is noted on the device before it is sent. What could not be sent goes out with
  `PUT read-progress` and its original time (the newest change wins) when the client starts, the connection returns or, where the browser has Background Sync, later in the
  background. Until then the book's answer carries the newer progress, so the reader resumes at the right page.
- **Whose data**: everything belongs to the signed-in user. Signing out sends the waiting progress if it can and removes everything; so does another user signing in. An
  ended session keeps the pages but opens nothing offline until the user signs in again.

The e2e steps `reader-offline` and `offline-downloads` run the client through a proxy that refuses, hangs or answers 502.

## Routes beyond Komga's

All routes are under `/api/stripwolf/v1/`. Besides the mirrored Komga endpoints (`docs/stripwolf-api.md`, "Komga endpoints under
/api/stripwolf/v1") the client uses:

- `…/rows` of every list of cards (`docs/stripwolf-api.md`, "List rows"): Home, the series lists, search and its suggestions, shelves, collections,
  read lists and "Want to read" take `BookRowDto` and `LibrarySeriesRowDto`, which `BookCard` and `SeriesCard` show. Only the first page of
  a list asks for the total. "Find books" keeps the full books, since its table shows their file, ISBN and size
- `GET /api/stripwolf/v1/books/{id}/overview` (the book page, in one answer) and, for admins, `GET /api/stripwolf/v1/admin/books/{id}/overview`
- `GET /api/stripwolf/v1/books/{id}/pages/{n}/thumbnail` (reader thumbnail strip)
- `GET /api/stripwolf/v1/books/{id}/pages/{n}?convert=jpeg` for pages browsers cannot show; `retry=N` is a cache-buster that must be ignored
- `GET /api/stripwolf/v1/books/{id}/next|previous` and `GET /api/stripwolf/v1/readlists/{id}/books/{bookId}/next|previous` (404 at the ends)
- `GET /api/stripwolf/v1/tags/series`, `genres`, `publishers`, `languages`, `age-ratings` (with `library_id`)
- `unpaged=true` on series books, collections, read lists and their content; `search=` on collections and read lists
- `POST /api/stripwolf/v1/admin/libraries/{id}/scan?deep=true`
- `GET /api/stripwolf/v1/capabilities` (`uploads` decides which libraries the upload page offers)
- The upload routes under `/api/stripwolf/v1/` (`docs/stripwolf-api.md`, "Uploads")
- `metadata.comicInfo`, the page fields `type`, `doublePage`, `bookmark` and the book search conditions `character`, `team`,
  `location` (StripWolf additions; when they are absent the features stay hidden)
- The "Find books" page (`/books/search`, `docs/book-search.md`) sends the StripWolf book conditions to `POST /api/stripwolf/v1/books/list`
- `GET /api/stripwolf/v1/events` (Komga's server-sent events plus the StripWolf events), read by `wwwroot/js/events.js` with `fetch` (so it carries
  `X-Requested-With`) and handed to `Services/LiveUpdates.cs` in batches. The script reconnects with backoff (1 s doubling to
  60 s), stops on 401/403 until the next sign-in and closes the stream after the tab has been hidden for a minute. `LiveUpdates`
  hands the changes to the pages at most once a second, and at most every five seconds while changes keep coming (a scan);
  after a gap in the stream every page loads again. The pages (home, library grid, series, book) reload in place, keeping the
  scroll position, and send those requests with `X-StripWolf-Refresh: live` (not counted as someone waiting, so a scan keeps its
  workers; every request of the admin pages carries `X-StripWolf-Refresh: admin`, their images `?refresh=admin`); the navigation reloads the library list on library events and shows admins the number of background tasks
  (`TaskQueueStatus`), or the percentage of a running scan (`StripWolfScanProgress`, a StripWolf event; the Libraries
  page shows the whole progress per library with `Components/ScanProgressPanel.razor` and loads `GET
  /api/stripwolf/v1/admin/tasks/progress` when it opens). Its "Background work" panel is a table (`Logic/BackgroundWorkView.cs`):
  what runs now (each library's conversions first, then the tasks), paused and waiting tasks (numbered in run order; first the searches
  that wait for the conversions, `waitingFor`), with the library linked to its card
  below (`#lib-{id}`) and, for a running task, its count from the library's progress (files to compare, books left, time left). Cover URLs get `?v=N` after an event about that book or series, so a cover generated after its card
  appeared is fetched again; the server ignores the parameter. The same code would work with Komga's stream, which sends every event to everyone.
- `PATCH /api/stripwolf/v1/books/{id}/read-progress` is also sent with `fetch(..., { keepalive: true })` when the tab closes
- Deep links need an SPA fallback to `index.html` for every non-API path
- `media.contentKind` and the routes of `docs/stripwolf-api.md`, "CBZ from PDF and EPUB": the book page names the format
  ("PDF (comic)", "PDF (text)", "EPUB (comic)", "Book (text)"), opens READY PDFs and EPUBs in the reader like archives, says
  that a text EPUB is for download only, and offers "Download as CBZ" (`POST .../conversion`, then polling `GET .../conversion`
  every 2 s until `ready`, then a plain link to `file?rendition=cbz`, next to "Download original (PDF)" with `file?rendition=original`;
  a book the server stored a CBZ for offers "Download as CBZ" (the default `file`) and the original, and its format line says
  "CBZ, converted from PDF"); the library editor sets `convertToCbz`, the write folder
  `writePath` (a text field under the root, cleared with an empty value), "Root is writable" (`writable`), a line saying where
  the CBZs will be stored (`Text.ConvertPlace`: the write folder, the root, or the server's cache only),
`convertTextBooks`, `convertSolidArchives` and, with `convertToCbz` on, `convertArchives`. The library card shows a "Write folder" chip and the same place in its conversion line. When the fields are
  absent, PDFs and EPUBs behave as before.
- `media.solid`: the book page's format line says "Solid archive" with the conversion state from `GET .../conversion` instead of
  the media status ("Solid archive (converted)", "(waiting for conversion)", "(converting)", "(not converted)"), and offers
  "Download as CBZ" like for PDFs; the "Conversions" admin page labels each job and failure with its `source` ("PDF", "EPUB",
  "Solid RAR", "Solid 7z"), and names each library in `targetProblems` (its CBZ target is no longer writable) with the reason.
- A library's own admin page (`/admin/libraries/{id}`, `Pages/Admin/LibraryAdmin.razor`) gathers everything about that library in tabs; the
  Libraries page (`/admin/libraries`, `Pages/Admin/Libraries.razor`) lists the libraries and has the views that belong to no single
  one (`sync`, `remote-servers`). `Logic/LibraryTabs.cs` holds the tabs, their views and every address (`LibraryTabs.Link(view, libraryId)`:
  `/admin/libraries/{id}?tab=duplicates`); an address of a library's view without a library asks for it. The numbers come from
  `GET admin/libraries/attention` (when the page opens, a view is opened or changes something, and when the background work is done; base
  `LibraryAttentionPage`). The pages own the title and the admin check; a view (`Components/LibraryViews/`, base `LibraryView`) gets
  `LibraryId` and reports changes with `OnChanged`. Something new about a library becomes a view there, and never asks for the library again.
  `LibraryOverview.razor` is both the list of short cards and, with a `LibraryId`, that library's overview. `Components/TabBar.razor` draws
  the tabs of these pages and of Settings. The views' earlier addresses (`/admin/duplicates?library=`, `/admin/libraries?tab=duplicates&library=`, ...) lead to them.
- Files on disk: the view `files` of a library's page (`FilesView.razor`) shows the books in the write folder ("Move into the library") and
  the originals of converted books ("Replace originals"), from `GET admin/libraries/write-folder` and `GET admin/conversions/originals`; a read-only library
  has no buttons but "Library settings". The library cards (`LibraryCardView.Attention`) and the conversions view link to it.
- The ignored files list (`docs/stripwolf-api.md`, "Ignored files"): the view `ignored` of a library's page (`IgnoredFilesView.razor`; reason chips and a name search; "Treat as comic", "Keep", "Ignore" and "Undo" per file; "Check again" for every file the server sorted by itself
  (needs a look, text book, unreadable, damaged pages, encrypted, unsupported; `ignored/{id}/check-again`); for a PDF that needs a look or is a
  text book, why (from `samples`, `Logic/ContentSamplesView`): the sampled pages counted as comic, text and unclear, what a comic
  (or text book) needs, a "Pages looked at" list with a reader link per page, the pictures' share and the text on it (lettering in
  short lines, or lines of running text); "Check again to see …" for PDFs analyzed
  before samples were kept; and "Check all again" above the list
  for every such file the filters show (`ignored/check-again`, after a confirmation; while it runs, a line per library with a bar counts down the files left, from the live scan progress; the count is shown when one reason is chosen;
  the toast says how many stored CBZs of PDFs are made again; the row then shows "Queued", "Checking now…" or "Queued, background work is paused" from the list's `check` until the check ran, polling every 3 s besides the book's live change, then "Checked again …: still failing" ("…: no change" for a file that needs a look or a text book), or a toast that the file can be read now (or, for those, that it is no longer listed); the button stays disabled while a check waits; other failed rows show when they were last read); for a file with pages (`pagesCount`) a small cover, its name linking to the book page and a "Look" button opening the reader (primary for "Needs a look"), which work for files kept out of the catalogue too because admins reach them by id; a download link; a card layout on
  phones), the
  library editor's "Include text books" switch (`includeTextBooks`; "Convert text books too" is disabled while it is off) and
  "Ignore this file" on the book page for admins.
- Pairing (`docs/stripwolf-api.md`, "Pairing"): the account page's "Connect the StripWolf app" panel prefills the address with
  `capabilities.publicUrl` or the browser's origin (editable; warnings for localhost, private and Tailscale addresses and plain
  http, from `PairingAddress.Warnings` in Contracts), takes an optional device name, and shows the QR code, the short code, a
  countdown and "New code"; it polls `GET pairing/{id}` every 2 s and shows "Connected: StripWolf on <device>", then reloads the
  API keys (with their last-used dates) for revocation. The QR code is made by `Logic/QrCode.cs`, a C# encoder (byte mode,
  level M, versions 1 to 40, mask by penalty score), and drawn by `Components/QrSvg.razor` as one SVG path with presentation
  attributes only: no JavaScript, no style attribute (CSP). `QrCodeTests` compare it module by module with the QRCoder package
  (tests only); the e2e run decodes the rendered SVG with its own decoder (`tests/e2e/qrdecode.js`: format BCH, Reed-Solomon
  syndromes, byte mode).
- Duplicates and barcode ISBNs (`docs/stripwolf-api.md`, "GET admin/duplicates"; `docs/architecture.md`, "Barcodes"): the view
  `duplicates` of a library's page (`DuplicatesView.razor`; reason chips; each group with its
  reason and key, a "Why" sentence (identical bytes, the same ISBN with different files, warning when a barcode ISBN is
  involved, or the same non-ISBN barcode number, saying whether it came from ComicInfo or the back cover) and its books with library, series, path, writable/read-only library, "converted CBZ", size, format, pages and read
  state, linking to book and series; a "Keep" radio per book (`PUT admin/duplicates/choice`), "Undo choice", "Delete the other copies"
  only when every other copy is in a writable library (a confirmation, then `DELETE books/{id}` per copy), the
  "Not decided"/"Decided" chips (`decided=`), the cleanup list download as CSV or text (`GET admin/duplicates/cleanup`, library filter
  carried over); a pager), linked from a library card's "Needs attention"
  ("2 groups of duplicates"). The library card's Identified row ("n of m books (p %)", `LibraryCardView.Identified`, linking to the statistics),
  the scan panel's "Reading barcodes: x of y" with books read and ISBNs found, the library editor's "ISBN from the barcode on the
  back cover" switch (`importBarcodeIsbn`) and the book page's ISBN with its source, linked to a search; the "Fill in book details by
  ISBN (online)" switch (`lookupIsbnMetadata`) and, for admins, the book page's "Fill in by ISBN" button (`POST books/{id}/isbn-lookup`).
- The conversions view (`docs/stripwolf-api.md`, "Conversions"): the view `conversions` of a library's page shows the running book with
  a progress bar, the number of waiting books and the next ten ("Convert now"), failures with their reason ("Retry"), the
  converted cache, the notice "N books not pre-converted" when its share for conversions ahead of time is full, and the
  notice "Conversions are paused" with the full folder, its free space and what the next book needs (`paused`); it refreshes
  every 2 s while open. For a new library the editor turns "Convert to CBZ" on when the server converts on scan and the library
  has a write folder or a writable root.
- What the browser may fill in: only sign-in and password forms have password boxes (`autocomplete="current-password"` or
  `"new-password"`). Keys of other services (the settings' secrets, a remote server's API key) use `Components/SecretInput.razor`, a
  text box that hides its characters: next to a password box a browser fills in a login it saved for the site, despite
  `autocomplete="off"`. Settings forms have `autocomplete="off"`, so nothing is suggested in their other boxes either.
  `BrowserFillTests` enforce this.
- The remote sync (`docs/remote-sync.md`, `docs/stripwolf-api.md` "Remote sync"): the view `sync` of the Libraries page
  (`SyncView.razor`) lists the remotes with their last run ("Sync now", "Check only", "Stop", edit, delete), the reports
  and the settings (speed limits in KB/s, shared libraries); it refreshes every 2 s while a run is queued or running. The remote
  editor (`Components/SyncRemoteEditor.razor`) has the kind, address, API key ("Test connection" loads the remote's libraries), one
  select per remote library ("Don't sync" or a library with a write folder or writable root, prefilled with the stored mapping or the
  suggestion), the place for libraries added later ("Don't sync until I map them" by default), "Keep everything in the mapped
  library", "Ask me about every new series", the labels to skip and the label for new series, and the schedule (default daily). The
  remotes table shows the mapped libraries, "N series need a decision" and new unmapped remote libraries. `/admin/sync/{id}` has
  "Needs a decision" (per series a target select: the candidates, disabled when their library cannot take books, and "New series
  in" every library that can; Approve, Ignore, "Approve all suggestions"), "Remembered places" (Forget), the excluded series with
  the remote series search; `/admin/sync/runs/{id}` is one report with its books, the waiting count and new libraries. The user editor has "Sync to other servers" (`SERVER_SYNC`).
- The import folders (`docs/imports.md`, `docs/stripwolf-api.md` "Import folders"): the view `import` of a library's page
  (`ImportView.razor`) sets the library's import folder (folder picker, "Place automatically when sure" or "Ask first", the files to clean up),
  shows the folder's counts and problem, and has "Check now" and "Delete kept files now" (with a confirmation). Tabs list the
  files that need a decision, are waiting, were placed, set aside or cleaned up; a card shows the cover, the clues with their source, the
  reason and the proposed place. "Place" accepts the proposal, "Choose…" searches the library's series or names a new one with
  number and title, "Check again" reads the file once more, "Set aside" moves it to `.rejected`, and "Undo" (placed files,
  with a confirmation) puts the original back. It refreshes every 5 s.
- **Covers**: "Change cover" (admins, book and series page; `Components/CoverDialog.razor`, API in `docs/stripwolf-api.md` "Covers"): the
  posters to pick from (made from a page, an image next to the files, uploads; uploads can be deleted), "Upload an image"
  (multipart through `uploadFormFile` in app.js); for a series "Automatic" and every book's cover; for a book a page picker with
  "Automatic", "Whole page" and "Part of the page", where the frame (`cropFrame` in app.js: drag to move, corners to resize, draw a
  new one) shows the part, with "Right half", "Left half" and "Front cover without the spine" (the server's automatic choice). The
  automatic frame of each page comes from `GET books/{id}/cover?page=n`. While the page image is on its way (a full page of a big scan
  or a RAR can take seconds) the page area shows a spinner with "Loading the page…" and no frame (`img` `load`/`error`).
- "Automatic cover" in the multi-select bar (admins, books and series): after a confirmation the selected books' covers, or those of
  every book of the selected series, go back to "Automatic" (`POST covers/automatic`, made in the background at once).
- Covers and thumbnails are always shown whole, never cropped: the server fits them into 300 × 300 keeping their shape (a page
  is about 2:3). Cards keep a tile of a fixed 2:3 shape, so grids line up and don't jump while images load, but the cover inside
  it (`.cover-art`) has the image's own shape and sits on the tile's bottom edge (next to the title): a Franco-Belgian album
  (about 3:4) or a spread leaves empty space above it, never a dark band; a taller image is fitted into the tile (`100cqh`, the
  tile is a size container). The book and series pages show the cover in its own shape with no tile. The series stack
  (`CoverStack`) puts its tilted layers inside `.cover-art`, so they have the front cover's shape. List rows, member lists, search
  suggestions and the reader keep their fixed boxes with `object-fit: contain`. The e2e run checks this (`assertCoversWhole`).
- A click on the book page's cover (or Enter on it) shows the cover over the whole screen (`ImageViewer`, closed by a click, the
  close button or Escape) without opening the reader. `CoverPreview` asks `GET books/{id}/thumbnails`: a selected uploaded or
  local poster is shown as stored (`.../thumbnails/{thumbnailId}`); a generated cover is shown as the full page it was made from
  (the first `FrontCover` page, else the first page the reader does not skip, from `GET books/{id}/pages`, with the reader's page URL) for users with
  `PAGE_STREAMING`; otherwise, or when a request fails, the cover thumbnail itself. It opens at once, before those requests are
  answered (the page list of a large archive can take seconds): the cover thumbnail shows as large as the full page will
  (`--aspect` from `app.js`) until the page is loaded. The 3D book below turns from the start too, with a plain back in the
  colour of the cover's edge until the back cover's thumbnail, then its page, is there (also when a book has no back cover page).
- The book page shows an upright cover as a 3D book (Account, "Covers", on by default, saved per user in this browser): turned a
  little away, with a page block on the right as thick as the page count asks (`Logic/BookCover3D.cs`) and a back cover, and
  turned with the pointer (`app.js`: the mouse's place over it turns the nearer side towards the reader, a finger dragged
  sideways turns it and it stays; no `:hover`, which stuck on touch screens); CSS `.book-3d` with `--turn`. A wide cover (a scan of back and front, a landscape album)
  stays flat: `app.js` sets `data-shape` from the loaded image's own size.
  With the option on, the full-size cover is the same 3D book and turns over to its back cover ("Turn over", or a click on the
  book): the last `BackCover` page, else the last page the reader shows (`CoverPreview.BackPage`: not a
  `Deleted` page, not a skipped repeated page, and not an `Advertisement` page while "Skip advertisements" is on; when that last page looks like a picture a scanner added, the page before it: "Added
  pages" in `docs/architecture.md`), only for users who may see
  pages and not when the front page is wider than tall (a scan of back and front already shows the back).
  The back is always as large as the front and the sides: a back cover scanned in about the front's shape fills it (`fitBack` in
  `app.js` cuts at most 15 % of it), any other picture lies whole on the plain back.
  A wrap-around scan (back cover, spine and front cover on one page) is a book of its own parts (`Logic/WrapAroundCover.cs`):
  when the cover is made from a part of its page (`cover` of `GET books/{id}/overview` has a `crop`, the server's automatic one or a
  person's, not for an uploaded poster), the back cover is the same strip at the other edge (mirrored, margins too) and the
  spine is what lies between, when it is at most a quarter of the front's width. The spine sits on the book's side and sets its
  thickness (the scanned spine's width against the front's); the book shows that side, so a book with its spine on the left
  turns the other way. A right-to-left book (front on the left of the scan) has its spine on the right and its page block on
  the left. The parts are canvases painted from the page (`Components/PagePart.razor`, `paintPart` in `app.js`: the CSP allows
  no style attributes), the page is fetched once for all of them; the full-size view shows front, spine and back and turns
  over across the spine. A cover chosen as the whole page (no crop) stays as before.
  Without a scanned spine, the side opposite the page block is closed by a plain side (`.cover-side`, `.book-side`) in the colour of
  the front cover's edge next to it: `app.js` averages a strip 3 % wide of the loaded cover (or the painted front part), a little
  darker, into `--side-colour` (dark grey until then).
- A book card shows the book's number before its title ("12 De mysterieuze mijn") unless the title already starts with it
  (`Logic/BookNumber.cs`).
- Scrolling: going back to a series page or a library's (or all libraries') series list (browser back, or a page's back arrow)
  puts the window where it was. `app.js` remembers, for each page it leaves, the scroll position and the first list item still
  on screen (`[data-anchor]`, on series and book cards and rows) with its distance from the top, and puts that item back at the
  same place: cards have `content-visibility: auto`, so cards above it that were not on screen since the page was drawn again
  only have an estimated height, and the bare scroll position would land elsewhere. `NavHistory.CameBack` tells the page it was
  a return; the series page then draws all its books first, the series list
  it opened with loads again every page it had loaded when it was left (`NavHistory.Loaded`, `Logic/LoadedPages.cs`, all requests at once).
- The letters above a series list are a filter (`?letter=U`, the search condition `titleSort` `beginsWith`; `#`: none of A to Z) that
  works together with the other filters and every order. "All" or the chosen letter again takes it off. Letters without a series
  under the other filters are disabled.
- Every page of the main layout has floating buttons at the bottom right (`ScrollButtons`):
  back as soon as the page is scrolled at all, to the top once scrolled down a screen, to the bottom while more than a screen is
  left (it follows a list that renders more as it scrolls, for at most two seconds). Floating back goes back in the browser's
  history; in a tab with no earlier page of the app (a link, a bookmark, a reload) it goes to the page's parent instead, which
  the page sets with `NavHistory.SetParent` (a series: its library; a book: its series).
- The series page has a back arrow and a link to its library in its first row, like the book page: back goes to the page the
  user came from, or to the library when the series was opened directly.
- A missing cover (`thumbnail` answers 404, as Komga does for a book without pages, e.g. an unsupported PDF) is hidden by
  `js/theme.js` (`img.img-missing`), so the card shows its empty placeholder instead of a broken image

## The library editor

The library editor (`Components/LibraryEditor.razor`, new and edit) shows only the basics at first: name, root folder,
formats, scan interval, series cover and "Watch for changes". Everything else sits in four sections that open on a click
(a button with `aria-expanded` over a body that is rendered only while open): "Book details" (ComicInfo, EPUB, local
artwork, barcode/OCR ISBNs, catalogue lookups, naming languages), "Write folder and conversions" (writable root, writing book details into the files, write
folder, conversions), "Scanning" (settle time, start scan, trash, hashing, page sizes, excluded folders, one-shots) and
"Speed and server load", marked "Advanced" (background priority, disk reads, workers, read size, the scan test). Every
option has its explanation under it. A failed check opens the section of its field. The values live in the component, so
closing a section keeps them. The e2e steps open a section with `openLibrarySection(dialog, name)`.

## ComicInfo in the client

- The reader uses each page's `type`, `doublePage` and `bookmark` (`GET /api/stripwolf/v1/books/{id}/pages`, see `docs/comicinfo.md`):
  pages typed `Deleted` are always skipped (they stay in the page numbering, the slider and the URL), pages typed
  `Advertisement` with the setting "Skip advertisements" (Account, "Reading", and the reader's settings; on by default, saved per user in this browser, for all
  series); a book whose pages would all be
  skipped shows them all. In double-page mode a declared double page stands alone, otherwise a landscape page does. Bookmarks
  are a list in the toolbar (key B) and marks on the page slider (placed by `reader.js` through CSSOM). The thumbnail strip
  labels every page that is not a plain story page. Reaching the last shown page completes the book.
- The user's own bookmarks (`docs/stripwolf-api.md`, "Page bookmarks") are in the same panel (`ReaderBookmarks`), loaded after the
  pages so they never delay the first one, and asked again when the panel opens. `Logic/OwnBookmarks.cs` keeps the list;
  `BookmarkStrip` shows a book's bookmarked pages on the book page and on `/bookmarks`.
- "Want to read" and "Set series aside" (`docs/stripwolf-api.md`) go through `Services/MyMarks.cs`; pages load the marks with what they
  show, because reading ends a mark on the server. `/want-to-read` and `/history` are the lists behind them.
- The book page shows `metadata.comicInfo` in a collapsed "Details" block; characters, teams and locations link to
  `/search?character=…`, `?team=…`, `?location=…`, which lists the books found with the StripWolf search conditions.
- The search in the app bar has a "Search in" choice at its right end (shown when the user sees more than one library or any
  shelf): everywhere, one library or one shelf. The choices are `Session.Libraries` and `GET shelves`, both what the server lists
  for the user (a user limited to shelves gets only theirs), held by `SearchScopes`; `Logic/SearchScope` adds `libraryId` or the
  StripWolf `shelfId` condition to the suggestions and the results, and `library_id`/`shelf_id` to the collection and read list
  search. The results page keeps it as `/search?q=…&library=…` or `&shelf=…`; changing it there searches again. The server
  narrows within what the user may see, so a scope never widens a search (`docs/stripwolf-api.md`, "Searching on a shelf").
- Panel by panel (`docs/panels.md`): the reader loads `GET /api/stripwolf/v1/books/{id}/panels` next to the pages; `ReaderPanels`
  keeps the reviewed pages, `Reader.razor` steps through the panels before turning a page, and `reader.js` (`showPanel`,
  `hidePanel`) zooms the page onto the panel with its pan and zoom code and lays a `.panel-mask` over the rest (placed through
  CSSOM). In panel mode one-finger moves are swipes and the wheel turns panels.
- Hiding white borders happens in the browser: `borders.js` draws a loaded page small (400 px wide) on a canvas and walks from each side
  to the first line that is not plain paper; the preloaded pages are looked at ahead. `reader.js` (`layoutCrops`) hands the shown part to
  the CSS (`.page.cropped`) through custom properties, one rule per fit, so a resized window needs no script. The rules are those of the
  app's `WhiteBorders.cs`: change both together.
- The panel editor (`Pages/PanelEditor.razor`, `/book/{id}/panels`, `docs/panels.md`): the page and the panel list, commands and
  saving in C# (`Logic/PanelEditing.cs`: `PanelEditorPage` with undo, `PanelOps` for sorting into rows, moving, cleaning);
  `wwwroot/js/panels.js` draws the panels as an SVG (viewBox 1 x the page's aspect, geometry as SVG attributes because of the
  CSP) and handles the pointer, and sends each finished drag and the editor keys back. A page is saved 0.8 s after a change and at
  once when another page opens.
- Pure logic: `ReaderPages`, `ReaderPanels` and `Spreads` in `Logic/ReaderLogic.cs` (tested in `tests/StripWolf.Server.Tests/Client/`).

## Selecting many

The library and "All libraries" grids, a series' books (grid and list), "Find books", collections, read lists and shelves can
select many series or books at once and act on all of them (`SelectionBar`, `SelectTick`, `Logic/Selection.cs`):

- **Start**: the page's "Select" button, the tick that appears on a cover under the mouse, or a long press on a cover on a
  phone or tablet (`installSelection` in `app.js`: 450 ms without moving; the following click and the browser's link menu are
  swallowed). While selection mode is on, a tap on a cover selects it instead of opening it; Escape or the bar's close button
  ends it. Leaving the page's query (another library, filter or sort, another search) ends it too.
- **Ranges**: Shift with a click selects everything from the last ticked item to the clicked one, in the page's order.
  "Select all" takes every item of the page; where the page loads while scrolling (library grids, "Find books") it says
  "Select all N" and loads the ids of all N first. On "Find books" ticks stay while paging through the results.
- **Actions** (the bar right below the "Select" button, which stays below the app bar while the page scrolls; it shows its
  actions before anything is ticked, and opening it by a tick keeps that cover where it was, `keepCardInPlace`): mark read or unread (unread asks first: it removes the progress),
  and for admins add to a collection (series) or read list (books, appended in selection order), put on or take off a shelf
  (series), and "Edit metadata": add or remove single tags, genres, labels or authors, set status, reading direction,
  publisher, language or age rating, or shift book numbers. Empty fields change nothing; changed fields get locked, as in the
  single editors. Requests go in parts of 500 ids to the bulk endpoints in `docs/stripwolf-api.md` ("Bulk actions").

## The action row

The book and series pages have one row of actions, also on a phone: the reading button, icons (`.btn.icon-only`, named by
`aria-label` and `title`) for mark as read, keep offline, download and edit, and a "⋯" menu (`Components/ActionMenu.razor`) for
everything else in groups (`ActionMenuGroup`): Reading, Details, File. A new action goes into the menu, not into the row. The menu lies
at the bottom of the screen on a phone, where it also takes the download over from the row (`.wide-only`, `.phone-only`). A finished
book or series has "Mark as unread" in the row. The menu is not there when it would be empty.

## Comparing two books

`Pages/Compare.razor` (`/compare/{left}/{right}?page=&shift=`) shows two books side by side; `original` in place of an id is the other
side's book read from its own file instead of its smaller copy (`?rendition=original` on its pages). The
pixels and bytes below a page are those of the file it is shown from (`pages?rendition=cbz` for a CBZ the server made). `Logic/PageComparison.cs` holds which
pages stand next to each other (`shift`: how far the right side is ahead), `CompareLinks` the addresses; page and shift are kept in
the address, replacing the history entry. `wwwroot/js/compare.js` zooms and moves both sides as one. It saves no progress.
With `copy=REDUCED` (or another kind of smaller copy) in the address the book has no smaller copy yet: the pages tried out for one stand
beside their originals, `page` counts those, and the buttons above the pages switch the kind or have the copy made. Everything that leads there has the class
`compare-offer`, which `app.css` hides on a screen of phone size (up to 700 px wide or 500 px high); the page itself then says it needs a larger one.

## Uploads

`Pages/Upload.razor` (`/upload`, in the menu for users with the `UPLOAD` role when they can see a library with a write folder or a
writable root) picks such a library (the file goes into its write folder, or its root without one) and where the books go: three
radio buttons for `placement` ("Detect automatically", the default; "Into a series", which turns on the series folder box,
autocompleted from `GET /api/stripwolf/v1/libraries/{id}/folders`; "As one-shots"). "Into a series" with an empty box lets the
picked files go and asks for the series first. It takes files from a
file picker or drag and drop. `wwwroot/js/upload.js` keeps the browser's `File` objects (never read whole) and sends each file in
`chunkSize` slices (`Blob.slice` + `fetch`, `PATCH uploads/{id}?offset=N`), one chunk in flight per file, so memory stays flat even
for a 1 GB file. `Services/UploadQueue.cs` is the queue: registered scoped, which in WebAssembly means one instance for the whole
app, so uploads continue while the user browses; it runs at most two files at a time, pauses (aborts the chunk in flight; the
server keeps what arrived), resumes from the server's offset, retries network failures and 5xx with a back-off, and shows each
refusal with its reason (too large, unsupported format, name conflict, read-only library, damaged file, no space). While an
upload is active, leaving the site asks for confirmation (`beforeunload`). "Detect automatically" uploads are completed with
`?background=true` (the server may convert the file and read its barcode and imprint pages first): the row shows "Identifying and
filing…" while the queue polls `GET uploads/{id}` every 2 seconds, then the series the book went to. Names the client checks before sending (extension,
empty file, `maxFileBytes`) only save a pointless upload; the server checks everything again.

Credits: the book and series pages list who made a comic by role (`Components/CreditRows.razor`, `Logic/Credits.cs`), each name a link
to all books of that person in any role (`/books/search?person=`), the publisher a link to all of its books. The book editor has a row
per person with a role to pick (`Components/CreditsEditor.razor`), and offers the names in use. The web links of a book
or series are rows too (`Components/LinksEditor.razor`): the service, with the catalogues offered, and the address, from which an
empty service is filled in (`Logic/LinkLines.cs`).

The book page keeps two different things apart: "Edit details" (admins: the metadata editor) and "Replace with another file…"
(`/upload?replace={id}`, one file, confirmed first), plus "Delete file" (confirmed) when `GET /api/stripwolf/v1/books/{id}/file-state`
allows them. Replacing never overwrites or deletes a file: the confirm dialog and the upload page say in one message, for every
library, that the original is only hidden, that the new file takes its place in the series with its details and read progress,
and that deleting the new file brings the original back. The upload page in replace mode offers the writable libraries the user
can upload to (the original's library preselected when it is one of them) and the series folder (empty: the original's). A
replacement shows "Replaces “title”" with a link to the hidden original, and a hidden original names and links its replacement.
"Replace with another file…" also needs `Session.CanReplaceBooks` (the `BOOK_REPLACE` role with `UPLOAD`, or an admin);
`/upload?replace=` refuses without it. The
library editor has the writable switch; read-only libraries show a lock. The user editor has the Upload role and, separately,
"Replace books" (`BOOK_REPLACE`, unchecked for a new user, with a short hint); hiding the action is a convenience, the server
checks the role on every upload.

## End-to-end tests

`tests/e2e/` drives this client in Chromium against a published server; see its README.

## Development without the server

```sh
dotnet publish src/StripWolf.Server.Client -c Release -o /tmp/pub-client
node src/StripWolf.Server.Client/Mock/mock-server.mjs --root /tmp/pub-client/wwwroot --port 5199 [--claimed] [--big 5000]
```

Without `--claimed` the first visit shows the claim page. With `--claimed` sign in as `admin@example.com` or
`reader@example.com`, password `stripwolf1`. The mock sends the production CSP, serves Brotli files, and simulates
edge cases: a library with 5000 series, right-to-left manga, a webtoon, a page that fails once, a TIFF page that
needs conversion, a PDF and a broken book, sign-in throttling (429 after 5 failures) and CSRF (403 without
`X-Requested-With`).
