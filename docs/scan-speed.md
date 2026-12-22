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
("Libraries" in the administration, "Scan speed"); the API is in `docs/stripwolf-api.md`, "Scan speed".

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

## Barcode and OCR test

The scan is not the slow part of a large library: finding the barcodes and reading the imprint pages by OCR takes far longer
(seconds per book, [ocr.md](ocr.md)). Two server settings decide how fast that goes, and what they are worth depends on the
processors, the memory and the disks of the machine:

- **Speed of the barcode and OCR search** (`StripWolf:IdentificationSpeed`): how many books are searched at the same time.
  `QUIET` (the default) one, `BALANCED` as many as half the processors, `FAST` all processors but one. The OCR reads fewer at the
  same time when the server may use little memory (one book per 512 MB after the first GB). While someone reads, it is one book at
  a time at every speed.
- **Time slot with another speed** (`StripWolf:IdentificationSlot`, `StripWolf:IdentificationSlotSpeed`): between two times of
  every day the searches run at a second speed, for example `IdentificationSpeed` `QUIET` with the slot `23:00-07:00` at `FAST`
  (fast at night), or `FAST` with a slot `08:00-22:00` at `QUIET` (quiet by day). The slot follows the server's clock: in a
  container the `TZ` variable (`TZ=Europe/Berlin`), without it UTC; the Settings page shows the server's time beside the slot.
  Summer time needs nothing: the slot is a time of the local day. A search that runs when the slot begins or ends changes over
  at its next book; a search that is not running needs no wake, it reads the speed when it starts.
- **Read the next book ahead** (`StripWolf:IdentificationReadAhead`, off by default, Linux only): while a worker searches a
  book, the operating system already reads that worker's next book into its file cache, whole and in file order. A search reads a
  few pages from all over an archive; on a hard disk each is a seek, from the cache none. It reads the whole file where the search
  needs a part of it, so on a disk without seek times it can cost more than it gains. Every file read ahead leaves the cache
  again (`ReadAheadRun`): when its book's search is over, also a search that opened no file because earlier searches kept every
  page it needed; when a found series moved ahead of it (at most twice as many books as workers are read ahead at a time); and
  when the run ends or gives way. Before, such files stayed in the cache, which Docker and Synology count as the container's memory.

The **Barcode and OCR test** on the same page measures both on the library's own books. It takes a sample (40 books by default,
5 to 500, every n-th analyzed book in path order) and runs it through the real searches without storing anything: first the
barcode search of all books, then the OCR of the books in which no barcode was found, as the background work does it. Every book
is dropped from the file cache before each run.

1. One run per speed that differs on the machine (on two processors `QUIET` and `BALANCED` are the same, so there are two runs).
2. One more run with read-ahead, at the speed the test would recommend (Linux only).

The table shows for every run the books at the same time, the time of the barcode search and of the OCR, books per minute,
processor time and the peak memory of the server. A run during which someone read is measured once more.

The **recommendation** is the slowest speed that is within 5 % of the fastest (a worker that gains less than that is not worth
its processor and its 200 MB), with read-ahead when the run with it was at least 5 % faster. "Use this setting" writes both into
the server settings; they count at the next book the searches start. The test runs as a background task, so it waits for a
running scan or search and those wait for it; when other work comes first while it runs or an admin pauses the background work,
it ends as interrupted and can be started again. Only the latest test of a library is kept, in memory.

Measured on 32 real comics (CBR, 4-core VM with a fast disk, test of 20 December 2026):

| Run | Books at the same time | Barcode search | OCR | Books per minute | Peak memory |
|---|---|---|---|---|---|
| Quiet | 1 | 11.0 s | 51.1 s | 30.9 | 597 MB |
| Balanced | 2 | 5.0 s | 27.3 s | 59.4 | 802 MB |
| Fast | 3 | 3.9 s | 18.6 s | 85.5 | 916 MB |
| Fast with read-ahead | 3 | 3.7 s | 17.5 s | 90.7 | 944 MB |

The processor time was the same in every run (60 to 64 s): more workers do the same work side by side. What the test cannot
see is the same as for the scan test above.
