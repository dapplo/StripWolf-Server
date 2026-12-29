# Backups and recovery

The database (`stripwolf.db` in the data folder) holds everything people did: users and API keys, reading progress, edited metadata,
collections, read lists, shelves, duplicate choices, ISBN lookups, barcode and OCR results, page hashes, remote syncs, imports and
settings. A rescan finds the books again, but not that. The comic files themselves are never part of a backup: that is the NAS's own
backup job.

## What a backup is

One zip per backup in the backup folder, named `stripwolf-backup-<UTC time>-<reason>.zip`:

- `stripwolf.db`: a copy taken with SQLite's `VACUUM INTO` on a read-only connection. It is consistent (one read transaction), compacted,
  a standalone file (no WAL), and scans, readers and writes go on while it is written.
- `secret.key`: the server secret. API keys, sessions, pairing codes and the stored remote-sync credentials are derived from it, so a
  database without its secret means every app pairs again and every remote sync needs its password again.
- `manifest.json`: format, time, reason, server and schema version, size and SHA-256 of the database, and counts (libraries, series,
  books, users, read progress, collections, read lists).

The copy is not checked again once made: `VACUUM INTO` reads every row of the live database and writes a new file, so a database it
can read through gives a sound copy, and a damaged one makes the backup fail. Checking the whole copy (`integrity_check`) took minutes
of CPU and disk on a NAS after every update. The counts are read from it for the manifest, and a backup is checked completely before
it is restored (see Restoring). It is zipped under a temp name and renamed when
complete, so a crash never leaves a file that looks like a backup. The file has mode 600: it holds the secret and the password hashes.
A backup needs free space for the uncompressed copy and the zip; with less than twice the database size free it is not tried (the
Backups page shows why).

A backup is the whole database. To set up a server afresh without hours of barcode and OCR work, the smaller identification file
(docs/identification-file.md) carries only what the searches found, per book file, to any server with the same files.

## When

- **On a schedule** (`StripWolf:Backup:IntervalHours`, default 6, 1 to 24): checked once a minute, the first time 5 minutes after the
  start. A backup is skipped while nothing changed since the newest scheduled or manual one (the newest entry of the change log, which
  every edit and every reading progress writes), but one is made at least once a day. Not while an admin paused the background work,
  and not while the database is damaged. After a failure the next try waits an hour. Off with `StripWolf:Backup:Enabled=false`.
- **Before an upgrade**: when a server version starts on a database a different version opened last (`meta.server_version`; every
  image is a new version, pre-releases included), it backs up first (reason `upgrade`, before migrations run). To keep the start short,
  the start only copies the database to `.pending-upgrade-<time>.db` in the backup folder: a copy-on-write clone (Linux `FICLONE`,
  like `cp --reflink`) when the last stop closed it cleanly and the file system can (btrfs, Synology's default; XFS), which takes a
  moment whatever the size, otherwise `VACUUM INTO` after reading the file ahead. On btrfs a database that changes all day ends up in
  thousands of pieces (copy-on-write), so reading it through can take minutes on spinning disks (530 MB: 126 s on a Synology NAS);
  `btrfs filesystem defragment` on the stopped database file fixes that (docs/install.md); once the server runs, the backup schedule zips it with the secret and applies the retention, like any other backup. A copy
  left by a stop is finished at the next start; one that cannot be read is deleted and the failure shows on the Backups page. While an admin paused the background work, the copy waits on disk and is finished after the resume. The checksum
  and the zip run on a thread of their own at the background priority (nice 10), as every backup's do.
- **Before a library is deleted** (`before-delete`), unless a backup was made in the last 10 minutes and nothing changed since. A
  failure does not stop the deletion.
- **Before a restore** (`before-restore`): the database the restore replaces.
- **By hand**: "Back up now" on the Backups page (`POST admin/backups`).

The backups run beside the task queue, not in it: a scan that takes hours does not hold one back.

## Where

`StripWolf:Backup:Path` (container only), default `backups` in the data folder. A relative path is relative to the data folder.

A backup on the same disk as the database does not survive that disk. Mount another share or disk as the backup folder; the Backups
page warns while the folder is on the same file system as the data folder (it compares the device of the mounts, so two Docker bind
mounts of the same NAS volume count as the same). On a Synology NAS for example:

```yaml
    volumes:
      - /volume1/docker/stripwolf:/data
      - /volume2/backup/stripwolf:/backups
    environment:
      - StripWolf__Backup__Path=/backups
```

Hyper Backup or a snapshot task can then copy that folder off the NAS.

## Retention

After each backup (not while the database is damaged):

- scheduled and manual backups: every one of the last `KeepHours` (24), then the newest of each of the last `KeepDays` (7) days,
  `KeepWeeks` (5) weeks and `KeepMonths` (6) calendar months that have backups. With the defaults about 20 files.
- `upgrade`: the newest `KeepUpgrades` (3). `before-delete` and `before-restore`: 14 days. `uploaded`: never removed.
- The newest backup is never removed.
- **The guard against backing up a disaster**: when newer backups suddenly hold less than half the books of the most any backup holds,
  the newest backup that still looks normal is kept, whatever its age (shown as "kept as last normal one"), and the emptied ones are
  marked "far fewer books". A wiped database can therefore not rotate the good backups away. After a deliberate big deletion that old
  backup stays until the backups that held more books have aged out.

The settings (except the folder) can be changed on the Settings page ("Backups").

## Starting page

The start does a few things before the server can answer: the check of the database after a stop that did not close it cleanly (`CheckOnStart`, it reads the whole file), a
restore that was asked for, the copy before an upgrade and the migrations. On a NAS with a large database that can take a while, so
meanwhile a small page listens on the server's addresses (`StripWolf:StartingPage`, on by default):

- every page in the browser shows "StripWolf Server is starting", the step it is in and for how long, in the browser's language
  (English, German, Dutch); it asks `GET /api/stripwolf/v1/starting` every 2 seconds and loads the same address again once the real
  server answers, so the reader lands where it wanted to go. The browser client that was already open notices the starting page's
  answers (header `X-StripWolf-Starting`) and loads itself again, which shows the same page;
- every API call gets 503 with `Retry-After: 5`, so apps report the server as unavailable for a moment instead of failing to connect.

Nothing is read from the database and nothing can be changed there. It stops right before the real server (or the recovery page)
takes the addresses. The log shows each step with its time, starting with `StripWolf Server <version> is starting` before anything
else and ending with `Prepared the start in <n> s`.

## Noticing damage

- **At start, after a stop that did not close the database cleanly**, before the database is opened: `PRAGMA quick_check`
  (`StripWolf:Backup:CheckOnStart=false` skips it). SQLite removes the write-ahead log (`stripwolf.db-wal`) when the last connection
  closes, so a log left beside the file means a crash, a kill (`docker stop` waits only 10 s unless told otherwise, see
  `docs/install.md`) or a power cut: the case where damage is likely. After a clean stop the start only opens the file far enough to
  know it is a StripWolf database. The check walks the database in b-tree order, mostly random reads: a 530 MB database took
  5 minutes on a NAS with spinning disks. So the start first reads the file once from start to end (seconds), and the check (and
  the copy before an upgrade) then runs from the file cache. A missing database file counts as lost, not as a new installation, when the data folder was used before (the secret,
  thumbnails or backups are there).
- **While running**: any SQLite "database disk image is malformed" or "not a database" error marks the database damaged: a banner for
  admins on every page, the Backups page says when and what, and scheduled backups and the retention stop.
- **Once a day** the scheduler runs the quick check again, not while the background work is paused (also "Check the database" on the Backups page).
  Both use a new database connection: SQLite's full-text search remembers the layout of the search index per connection, and a check on
  a connection that searched before the last write reports `fts5: checksum mismatch` although nothing is damaged.

## Recovering

### Recovery page

When the database is missing or damaged at start, the server does not create an empty one. A small recovery server answers on the same
addresses instead: every API path answers 503 (apps say the server is unavailable instead of showing an empty library), and the
browser shows the recovery page, in English, German or Dutch after the browser's language.

Signing in there takes the **recovery code** or the **admin of the container settings** (`StripWolf__AdminEmail`,
`StripWolf__AdminPassword`): the user table may be unreadable, so nothing in the database is asked. The code (12 letters and digits)
is in the server log and in `recovery-code.txt` in the data folder while the page runs. Wrong attempts wait a second each; after 30
in 10 minutes the page refuses for a while.

The page lists the backups, the newest usable one marked as recommended, with time, reason, size, version and counts, and offers:

1. **Restore** a backup: the server starts on it right away, and the page reloads into the normal server.
2. **Restore from a file**: upload a backup zip (from a download or another folder). It is checked completely and stored in the backup
   folder, then it can be restored.
3. **Start with an empty database** (type `EMPTY` to confirm).

A damaged database is never deleted: its files move into `damaged-<UTC time>/` in the data folder, where `sqlite3 stripwolf.db
".recover"` can still be tried by hand (the bundled SQLite has no recover extension, so the server does not offer salvage itself).

### Without a browser

- Put a backup zip into the data folder as **`restore.zip`** (File Station is enough) and restart the container. It is restored before
  the database opens and renamed to `restore.done-<time>.zip` (or `restore.failed-<time>.zip`, with the reason in the log, leaving the
  database untouched).
- **`StripWolf:Backup:RestoreFrom`**: `latest` (the newest usable backup, trying older ones when one fails; `before-restore` backups
  are skipped) or a backup's file name. Used only when the database is missing or damaged at start, never on a healthy one.

### From the Backups page

"Restore" on a backup (`POST admin/backups/{name}/restore`) checks it, notes it in `restore-request.txt` in the data folder and restarts
the server inside its process (no container restart policy needed). The page waits and reloads when the server is back.

### What a restore does

1. The backup is unpacked into a temp folder and checked: the manifest, the size and SHA-256 of the database, `integrity_check`, and a
   schema version this server knows (a backup from a newer server is refused: update first). Until here nothing changed.
2. A readable current database becomes a `before-restore` backup; a damaged one moves into `damaged-<time>/`.
3. The backup's database and secret take their places. A different current secret is kept as `secret.key.before-restore-<time>`.
4. The restored file is prepared (`DatabaseFiles.PrepareRestored`):
   - the change log jumps far ahead (by 10⁹) and every older cursor counts as too old, so every app and every StripWolf server that
     syncs from this one gets `resync: true` and loads everything again, instead of missing what changed after the backup;
   - unfinished upload sessions are dropped (their temp files in `uploads/` are deleted too);
   - the restore is noted in `meta` (`backup:restored_from`, `backup:restored_backup_date`, `backup:restored_date`); the Backups page
     shows it.
5. The server starts and scans every library (with `ScanOnStartup` off it queues the scans itself). Books added, moved or converted
   after the backup are found again, with the normal rescan's speed.

What is lost: reading progress, edits, lists, users and API keys made after the backup. With the 6-hour schedule that is at most a few
hours. Thumbnails stored after the backup stay as files no row points to; covers of books changed since are made again by the rescan.

## Code

- `Application/Backups`: `BackupService` (list, create, retention, upload, restore request), `BackupScheduler`, `BackupRetention`,
  `BackupArchive` (zip and manifest), `BackupWriter`, `BackupVerifier`, `StorageDevice`; port `IDatabaseBackups`.
- `Persistence`: `DatabaseFiles` (snapshot, inspection, preparing a restored file), `Database` implements `IDatabaseBackups` and notes
  damage.
- Host `Recovery/`: `DatabaseStartup` (everything before the database opens), `DatabaseRestore`, `RecoveryHost` and `RecoveryTexts`
  (the recovery page). `Program` loops to restart in process.
- API: docs/stripwolf-api.md, "Backups". Browser: Administration → Backups (`/admin/backups`).
