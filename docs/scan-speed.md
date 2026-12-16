# Scan speed

How fast a scan reads and analyzes books depends mostly on the disks: an SSD answers many requests at once, a mirror of two
spinning disks serves about two, and every switch between files costs a spinning disk a seek. Three settings decide how a scan
uses them, per library (library editor) or for the whole server (Settings page, container options):

| Library field | Server setting | Meaning |
|---|---|---|
| `scanWorkers` | `ScanWorkers` (0: processors, at most 4) | Books analyzed at the same time: read, hashed, ComicInfo parsed, cover made |
| `scanDiskReads` | `ScanDiskReads` (0: no limit) | Of those, books read from disk at the same time (the one whole-file read per book that hashes it or reads it through) |
| `scanReadKilobytes` | `ScanReadKilobytes` (1024) | Size of each read of that whole-file read, 64 to 16384 KiB |

A library value of 0 means "the server setting". The browser shows all of this on the **Scan speed** page of each library
(Manage libraries, "Scan speed"); the API is in `docs/stripwolf-api.md`, "Scan speed".

![Scan speed page](images/scan-speed.png)

## Scan history

Every finished scan, deep scan and analysis of a library is recorded with what it did and the settings it ran with: when it
started, how long it took in all and how long the reading and analysis of books took (the part the settings change), books and
bytes, errors, the processor time the server used meanwhile, MB/s, and whether readers slowed it down (a scan analyzes one book
at a time while someone reads) or an admin paused it. A scan of watched changes is recorded only when it analyzed books. The
newest 100 entries per library are kept (table `scan_history`). A rescan of an unchanged library analyzes nothing, so only
scans that read books say something about the settings.

## Test run

A test run measures the settings instead of guessing them, without changing the library:

1. It picks a sample of the library's analyzed books (100 by default, 5 to 1,000), spread over its folders: every n-th book in
   path order, so many series and sizes are in it.
2. Each run reads and analyzes the whole sample the way a scan does: the whole-file read (hashing the file when the library hashes
   files, the hash is thrown away), the analysis, and the cover (made and thrown away). Nothing is written to the database or the
   thumbnail folder.
3. Before and after each book, the book is dropped from the operating system's file cache (`posix_fadvise DONTNEED`, the same call
   that keeps scans from filling the container's memory), so every run reads from the disk and no run is faster because an
   earlier one left the books in memory. This works on Linux only (the Docker image); elsewhere the page says that later runs may
   look faster than they are.
4. The test runs as a background task: no scan reads at the same time, and only one test runs on the server. Like a scan it
   makes way for readers; a run that readers, a running conversion or an admin's pause slowed down is measured once more.

Every measured run is also added to the scan history (kind "Test run").

### Before a library exists

The new-library form has the same test ("Scan test", below the scan settings), so the settings can be measured before the first
scan reads the whole collection with the defaults. It can start as soon as the location is filled in. The server checks the
location and the write folder like it does when the library is created (inside the allowed roots, no overlap with another
library), then walks them the way a scan does (the excluded folders, the formats switched on) and takes every n-th book file in
path order as the sample. The runs are the same as above; they start from the scan settings in the form. Nothing is stored:
there is no library yet, so no scan history either. "Use these settings" fills the recommendation into the form's three scan
fields, and the library keeps them once it is created. Only the latest test of a new library is kept (in memory), and closing the
form cancels a test that is still running.

### Where the time goes

Each run also says what limits it:

- **Per book: reading · analysis · cover**: the mean time of a book's whole-file read (with the hash when the library hashes
  files), of its analysis and of its cover (reading the page, waiting for an image slot, decoding, encoding). With several books
  at once these add up to more than the run's time. A read that takes most of the time points at the disks or at whatever the
  operating system does to hand the file over; a long cover time at large or unusual cover pages.
- **Processor time**, with the part spent **in the operating system**: reading files and the file system (checksums, an encrypted
  folder, a network share), not the server's own work. When the processor time is several times the run's time and the speed no
  longer rises with more books at once, the processor is the limit, not the disks; a high share in the operating system then says
  that reading itself is what costs.

### How a test chooses what to try

Nothing is assumed about the hardware. Each step changes one setting and goes on only while the change reads the sample at least
5 % faster than the best of the step so far (smaller differences are within what two runs of the same settings differ):

1. **Current settings**: the baseline.
2. **Books read at once**: 1, 2, 4, 8, 16 books read and analyzed at the same time, each by its own worker. A two-disk mirror
   typically gets faster from 1 to 2 and slower after that, so the step stops at 4; an SSD keeps getting faster for longer.
3. **Workers**: with the best number of reads, 2, 4 and 8 times as many workers, so the other workers analyze books already
   read and make covers while the disk reads the next ones.
4. **Read size**: 4 and 16 times larger reads while faster; when the first larger read is not faster, 4 and 16 times smaller.

Settings already measured in the test (often the current settings are one of the steps) are not read again; the earlier result
is shown with "measured before". A typical test makes 6 to 9 runs; on a NAS with a two-disk mirror (about 133 MB/s, 100 books of about 90 MB)
one run takes about a minute.

The **recommendation** is the outcome of the last step, when it was at least 5 % faster than the current settings; otherwise the
page says the current settings are as fast as anything tried. "Use these settings for (library)" writes them into the library
(`scanWorkers`, `scanDiskReads`, `scanReadKilobytes`), so its next scans use them; other libraries keep theirs. A library on
other disks can be tested and set on its own.

### What a test cannot see

- A test reads books one after the other like a scan, but a real first scan also walks the folders and writes to the database;
  those parts do not change with these settings.
- Other work on the NAS (another container, a RAID scrub, Synology's indexing) shares the disks and makes runs slower in a way
  the server cannot see. Run a test when the NAS is otherwise quiet, and repeat it when the numbers look odd.
- The file cache is dropped per book of this server's reads. A NAS with an SSD cache (Synology's read cache) may still serve
  books from that cache; it then measures the cache, not the disks.
