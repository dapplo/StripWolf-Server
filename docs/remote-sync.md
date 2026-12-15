# Remote sync

Copies the comics this server does not have yet from another server, for example a friend's Komga or StripWolf Server, into one of
this server's libraries. Admin page **Sync**; API: `docs/stripwolf-api.md`, "Remote sync" and "Sync source".

## Two kinds of remotes

The admin picks the kind when adding a remote; it is never guessed.

| Kind | Read through | The API key's user on the remote needs |
|---|---|---|
| `KOMGA` | Komga's own API: `GET /api/v1/libraries`, `POST /api/v1/series/list`, `POST /api/v1/books/list`, `GET /api/v1/books/{id}/file` | `FILE_DOWNLOAD` (and access to the libraries) |
| `STRIPWOLF` | the sync source API of the other StripWolf Server (`/api/stripwolf/v1/sync-source/...`) | `SERVER_SYNC` (admins have it), and the libraries must be shared there |

A StripWolf Server cannot be synced through its Komga API: before every run (and on "Test connection") a `KOMGA` remote is asked for
`GET /api/stripwolf/v1/capabilities`, and if it answers as a StripWolf Server the run stops with `IS_STRIPWOLF` ("add it as a
StripWolf Server"). That way the other side's sharing rules and `SERVER_SYNC` always apply. A `STRIPWOLF` remote that is not one
stops with `NOT_STRIPWOLF`.

## What a StripWolf Server shares

Nothing by default. An admin chooses the shared libraries in **Sync** > **Settings** ("Libraries other servers may copy from") and
gives the friend's account the right **Sync to other servers** (`SERVER_SYNC`, not granted by default). The friend's server then
sees only the libraries that are shared **and** that account may see, with its age rating and label restrictions; hidden
(superseded, ignored) books are never offered. Folder names go out, never server paths. Files can be resumed (`Range`).

## A run

1. Check the remote (kind, key; fatal problems end the run as `FAILED`).
2. List every book of the remote's libraries that are not excluded (`excludedLibraryIds`; empty means all, including libraries
   the remote adds later). Books of excluded series are counted as excluded.
3. A remote book is **present** when this server copied it from that remote before (remembered by remote book id, so a deleted copy
   is not fetched again), or a book here has the same XXH3-128 file hash, or the same ISBN-13, or the same file name and size.
   Komga leaves the hash empty while its library is not hashed: then ISBN and name + size decide.
4. Every missing book is downloaded (at most 3 attempts, resumed with a range), with the download speed limit, into a temporary
   file under the data folder (`uploads/sync-*.part`), then placed like an upload into the target library's write folder (or its
   writable root): into the folder of an existing series of the same folder name, else a new series folder named like the remote's,
   one-shots into the one-shot folder. A name that exists is numbered. The new book is scanned, hashed and analysed like any
   upload. Files from a StripWolf remote are checked against the hash it sent.
5. Before each book the free space is checked (`UploadReserveBytes`); a full disk ends the run.

"Check only" (`dryRun`) does steps 1 to 3 and lists the missing books with their sizes in the report.

States: `DONE`, `PARTIAL` (some books failed: they are tried again next run), `FAILED` (the remote could not be read), `CANCELLED`.
A run interrupted by a restart is marked `CANCELLED` at start; the next run continues where it stopped (copied books are present).

## Doing as little as possible

- A new remote syncs everything; nothing has to be picked.
- Unwanted remote libraries are unticked once in the remote editor; unwanted series are excluded on the remote's page (search, then
  "Exclude"). Exclusions are remembered by the remote's series id and can be undone.
- Schedules: by hand only, every 1, 6, 12 or 24 hours (the editor's default) or weekly. The first scheduled run comes one interval
  after the remote was added (use "Sync now" for the first one); afterwards one interval after the last run started. Only one run
  goes at a time across the server; a remote with a queued or running run is not queued twice.

## Reports

Every run is kept with its duration, the books seen, present, excluded, missing, copied and failed, the bytes copied and missing
and its error. The run page lists every copied and failed book (with a link to the new book) and, for a check, every missing one.
The newest 500 runs are kept, up to 10,000 books each.

## Speed limits

**Sync** > **Settings** sets two server-wide limits in KB/s (0: none): downloads of all this server's syncs together, and the book
files this server sends to other servers' syncs. They apply at once, also to running transfers. Sync traffic does not count as
reading activity, so it does not slow down scans.

## Security

- Remote API keys are stored sealed with AES-256-GCM under a key derived from the server secret (`secret.key`), bound to the remote
  id; only their last four characters are shown again. Deleting `secret.key` makes them unreadable (enter them again).
- Redirects are not followed (the key would go along to another host). Answers are size-limited (32 MiB of JSON), a stalled
  download is dropped after 2 minutes, a request times out after 60 seconds.
- Files from a remote are untrusted like uploads: they are placed under the write folder with sanitized names and then go through the
  normal analysis (archive limits, zip bombs, huge images).
- Only admins manage remotes. The sync source needs `SERVER_SYNC`, which is a separate right.
