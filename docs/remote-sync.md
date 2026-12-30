# Remote sync

Copies the comics this server does not have yet from another server, for example a friend's Komga or StripWolf Server, into this
server's libraries (each remote library into the local library it is mapped to). **Sync from other servers** on the Import and
sync tab of the admin page Libraries; API: `docs/stripwolf-api.md`, "Remote sync" and "Sync source".

The servers themselves (name, kind, address, API key) are kept under **Remote servers** on the admin page Libraries, one list for the sync and for
imports of hand-picked books (`docs/imports.md`, "Import from a remote server"). A server syncs only when "Sync this server's comics"
is on (`RemoteServer.Sync`, column `sync_remote.sync`): only those are on the Sync page, have a schedule and can run. Servers added on
the Sync page sync; servers added on the Remote servers page do not until it is turned on (their sync settings start empty, so
nothing is synced before their libraries are mapped). Every server added before this choice existed syncs.

## Two kinds of remotes

The admin picks the kind when adding a remote; it is never guessed.

| Kind | Read through | The API key's user on the remote needs |
|---|---|---|
| `KOMGA` | Komga's own API: `GET /api/v1/libraries`, `POST /api/v1/series/list`, `POST /api/v1/books/list`, `GET /api/v1/books/{id}/file` (imports also `GET /api/v1/series/{id}/books` and the thumbnails) | `FILE_DOWNLOAD` (and access to the libraries) |
| `STRIPWOLF` | the sync source API of the other StripWolf Server (`/api/stripwolf/v1/sync-source/...`) | `SERVER_SYNC` (admins have it), and the libraries must be shared there |

A StripWolf Server cannot be synced through its Komga API: before every run (and on "Test connection") a `KOMGA` remote is asked for
`GET /api/stripwolf/v1/capabilities`, and if it answers as a StripWolf Server the run stops with `IS_STRIPWOLF` ("add it as a
StripWolf Server"). That way the other side's sharing rules and `SERVER_SYNC` always apply. A `STRIPWOLF` remote that is not one
stops with `NOT_STRIPWOLF`.

## What a StripWolf Server shares

Nothing by default. An admin chooses the shared libraries in **Sync** > **Settings** ("Libraries other servers may copy from") and
gives the friend's account the right **Sync to other servers** (`SERVER_SYNC`, not granted by default). The friend's server then
sees only the libraries that are shared **and** that account may see, with its age rating and label restrictions; hidden
(superseded, ignored) books are never offered. Folder names and series labels go out, never server paths. Files can be resumed
(`Range`).

## Libraries: where each one goes

A remote's libraries are mapped one by one to local libraries that can take copies (a write folder, or a writable root), or to
"Don't sync": the friend's Dutch library into your Dutch one, his English into your English one, all in one remote. The editor
suggests a local library of the same name, else of the same language (a language word in the name, in German, English, French,
Dutch, Spanish or Italian: "Nederlands", "Dutch", "Niederländisch" and "NL" are one language); only a single fit is suggested.

A library the remote adds later is *new*: it goes into the remote's library for new libraries (`libraryId`), which is "Don't sync
until I map them" by default, so nothing arrives in a place nobody chose. Every run lists such libraries on its report and the Sync
page until they are mapped. A mapped local library that is deleted turns its row into "Don't sync".

Whether this server already has a book is always checked against **every** local library, so a separate library such as "From Tom"
receives only what you have nowhere.

## Where books go

Per remote series, in this order:

1. A remembered placement: an admin's decision, or where the first copied book of the series went (so later books follow it, even
   when a name changes on either side). Placements are listed on the remote's page and can be forgotten.
2. One-shots go into the mapped library's one-shot folder. A library without one gives each a series folder (the series of its
   ComicInfo.xml, else the series its file name starts with, else the book's own name), never the write folder's root.
3. Local series of the same name (title or folder name, ignoring case, accents, punctuation and collection status tags like
   `(ic) 1-12`) are looked for:
   - exactly one in the mapped library: the books join it (placed in the write folder under that series' folder, which the scanner
     merges with the series);
   - none anywhere: a new series folder in the mapped library, named like the remote's;
   - only in other libraries, or several: the series **waits for a decision**. Its books are counted as waiting and not copied.
4. With **Keep everything in the mapped library** other libraries are never looked at (no series waits because of them; several of
   one name in the mapped library: the folder name decides, as for uploads). With **Ask me about every new series** every series
   without a placement waits.

The remote's page lists the waiting series ("Needs a decision") with their books, size and reason, and a suggestion: the local
series in the mapped library, else the single series in another library that can take books, else a new series in the mapped
library. Per series: **Approve** (the chosen target, by default the suggestion: one of the candidates, or a new series in any
library that can take copies), **Ignore** (an excluded series), or "Approve all suggestions". Decisions are remembered; the next run
copies the books. Every run replaces the list with what it found.

## Labels

- **Skip their series with these labels**: remote series carrying one of these labels (Komga's sharing labels, a StripWolf Server's
  labels) are not synced; their books count as excluded. Labels are compared without case.
- **Label new series with**: series the sync creates here get this label (lower case), so a shelf can show or hide them. A series
  that already had books here is never labelled. The remote's own labels are not copied: they describe its shelves, not yours.

## A run

1. Check the remote (kind, key; fatal problems end the run as `FAILED`). Record the libraries it offers (new ones as above).
2. List every book of the mapped libraries. Books of excluded series, or of series with a skipped label, count as excluded.
3. A remote book is **present** when this server copied it from that remote before (remembered by remote book id, so a deleted copy
   is not fetched again), or a book here is known by one of the XXH3-128 checksums the remote knows the book by
   (a StripWolf remote sends those of earlier versions too, `docs/data-layer.md`, "Checksums of a book"), or the same ISBN-13, or the same file name and size, or
   the same series, number and title in another file (a CBR here, a CBZ there; `docs/imports.md`, "The same comic in another file").
   Komga leaves the hash empty while its library is not hashed: then ISBN and name + size decide.
4. Each missing book is placed (above); waiting series are stored for the remote's page.
5. Every placed book is downloaded (at most 3 attempts, resumed with a range), with the download speed limit, into a temporary
   file under the data folder (`uploads/sync-*.part`), then stored like an upload into its library's write folder (or writable
   root). A name that exists is numbered. The new book is scanned, hashed and analysed like any upload. Files from a StripWolf
   remote are checked against the hash it sent (of the file as it is there now), and the book keeps the remote's other checksums.
6. Before each book the free space is checked (`UploadReserveBytes`); a full disk ends the run.

"Check only" (`dryRun`) does steps 1 to 4 and lists the books a sync would copy in the report, and those it
would not because they are here in another file, with a link to the local book (a wrong one can still be imported by hand on the Import page); it also fills the waiting list, so
decisions can be made before the first copy.

States: `DONE`, `PARTIAL` (some books failed: they are tried again next run), `FAILED` (the remote could not be read), `CANCELLED`.
A run interrupted by a restart is marked `CANCELLED` at start; the next run continues where it stopped (copied books are present).

## Doing as little as possible

- A new remote syncs every mapped library completely; nothing has to be picked series by series.
- The mapping is suggested by name and language; unwanted series are excluded on the remote's page (search, then "Exclude").
  Exclusions are remembered by the remote's series id and can be undone.
- Only unclear series wait for a decision, and each decision is remembered.
- Schedules: by hand only, every 1, 6, 12 or 24 hours (the editor's default) or weekly. The first scheduled run comes one interval
  after the remote was added (use "Sync now" for the first one); afterwards one interval after the last run started. Only one run
  goes at a time across the server; a remote with a queued or running run is not queued twice.
- A run (also a check) starts only when this server is done with its own work: no scan, analysis, file hashing, conversion,
  metadata refresh or barcode or OCR search for ISBNs queued or running, and background work not paused. Otherwise it would compare
  with a catalogue that lacks the books, hashes or ISBNs that work has not found yet, and download those books again. It waits as
  "Waiting" with the reason, looks again every 5 seconds, and its time counts only from the start. After a library's first scan the
  barcode and OCR searches can take hours or days, and the first run waits for them; later scans search only new books. The ISBN
  catalogue lookup is not waited for: it finds no ISBNs, only data for known ones, and can wait an hour for a catalogue's quota.

## Reports

Every run is kept with its duration, the books seen, present, excluded, missing, waiting, copied and failed, the bytes copied and
missing, the waiting series, the new unmapped remote libraries and its error. The run page lists every copied and failed book (with a link to the new book) and, for a check, every missing one.
The newest 500 runs are kept, up to 10,000 books each.

## Speed limits

**Sync** > **Settings** sets two server-wide limits in KB/s (0: none): downloads of all this server's syncs and imports from remote
servers together, and the book
files this server sends to other servers' syncs. They apply at once, also to running transfers. Sync traffic does not count as
reading activity, so it does not slow down scans.

## Security

- Remote API keys are stored sealed with AES-256-GCM under a key derived from the server secret (`secret.key`), bound to the remote
  id; only their last four characters are shown again. Deleting `secret.key` makes them unreadable (enter them again).
- Redirects are not followed (the key would go along to another host). Answers are size-limited (32 MiB of JSON), a stalled
  download is dropped after 2 minutes, a request times out after 60 seconds.
- What a remote lists is untrusted too: a list that does not end after 2 000 pages per library ends the run, ids longer than 64
  characters are left out, titles and names are cut at 500 characters, an ISBN is digits only. A download never takes more than the
  size the remote listed for the file (the free-space check goes by that size), and a file listed without a size is not fetched.
- The API key travels in a header on every request: use an `https://` address for a remote outside your own network. The editor
  warns about a plain `http://` address and the list marks such a remote "not encrypted" (addresses of the machine itself excepted);
  it is not refused, because a friend's server inside a VPN or tailnet is often plain HTTP.
- Files from a remote are untrusted like uploads: they are placed under the write folder with sanitized names and then go through the
  normal analysis (archive limits, zip bombs, huge images).
- Only admins manage remotes. The sync source needs `SERVER_SYNC`, which is a separate right.
