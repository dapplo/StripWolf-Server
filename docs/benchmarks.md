# Benchmarks: scanning a library, StripWolf Server vs Komga

Measured on 2026-12-11 with the scripts in [`tests/bench`](../tests/bench/README.md). The raw results of every run are in
`tests/bench/results/*.json`.

## Summary

First full scan of 3,067 books (about 15 GB) on 4 cores, each server from an empty data directory and a cold page cache:

| | Wall time | CPU time | Peak memory (RSS) | Memory after the scan |
|---|---|---|---|---|
| Komga 1.30.2, default settings | 53 min 56 s | 3,353 s | 1,895 MiB | 1,894 MiB |
| Komga, barcode search off | 7 min 31 s | 494 s | 1,879 MiB | 1,756 MiB |
| Komga, barcode search off, 512 MB heap | 7 min 53 s | 711 s | 965 MiB | 696 MiB |
| Komga, barcode search off, 4 task threads | 2 min 54 s | 599 s | 2,482 MiB | 774 MiB |
| **StripWolf Server, default settings** (includes converting 60 PDFs/EPUBs) | **37 s** | **82 s** | **172 MiB** | **88 MiB** |
| StripWolf Server, conversion off | 32 s | 74 s | 175 MiB | 120 MiB |
| StripWolf Server on 2 cores | 42 s | 72 s | 154 MiB | 76 MiB |

![Wall time, CPU time and peak memory of the first full scan](images/benchmark-first-scan.png)

Against Komga's fastest configuration measured here (barcode search off, 4 task threads), StripWolf Server with default
settings needed about a fifth of the wall time, a seventh of the CPU time and a fourteenth of the peak memory. Against Komga's
defaults the gap is much larger, but most of that is one Komga feature (see "Why Komga's default run is so slow").

Where Komga is ahead:

- **Disk use of the data directory.** Komga: 57 MiB. StripWolf Server: 78 MiB without conversion (the cover thumbnails are
  files, 60 MiB, measured with the earlier 300 × 400 covers; not measured again with 300 × 300, see "Conversion and covers"), 334 MiB with it (257 MiB of converted CBZ files in the conversion cache, which is bounded at 5 GiB).
- **Barcode ISBN search.** Komga's runs inside its metadata refresh and looks at more pages; StripWolf Server reads only the last
  page of books without an ISBN, after everything else (see "Barcodes" below). The numbers in this summary were measured before the
  barcode search existed; it adds about 80 ms per book on one core in the background, after the scan and the conversions.

## What was measured

| | Komga | StripWolf Server |
|---|---|---|
| Startup until the API answers | 10.1 s | 0.18 s |
| Idle memory (RSS) 10 s after startup | 535 MiB | 66 MiB (51 MiB since the idle memory work, see "Idle memory") |
| Rescan, nothing changed | 0.50 s, 1.15 s CPU | 0.22 s, 0.12 s CPU |
| Rescan, 1 % of the books changed and 1 % added | 32.8 s, 38.1 s CPU | 1.2 s, 1.8 s CPU |
| Series list page, p50 / p95 | 6.7 / 11.4 ms | 3.7 / 5.2 ms |
| One page image, p50 / p95 | 6.2 / 9.1 ms | 2.2 / 4.6 ms |
| One cover thumbnail, p50 / p95 | 2.8 / 3.7 ms | 1.5 / 2.2 ms |

(Komga with default settings, run `komga-large-1`; StripWolf Server with default settings, run `sw-after-large-1`. Latencies are
500 requests each over one local keep-alive connection, so they show the server's own work, not a network.)

The first scan was repeated: Komga defaults 3,236 s and 3,197 s; StripWolf Server 37.0 s and 35.1 s.

## Method

- **Machine**: a cloud VM with 4 cores (Intel Xeon, 2.1 GHz), 15 GiB RAM, local SSD, Linux. Both servers ran as plain
  processes, one at a time, never together.
- **Versions**: Komga 1.30.2 run from its release jar with Java 21 (OpenJDK 21.0.13); StripWolf Server as the Native AOT
  binary published from this repository (`linux-x64`).
- **Library** (`genlib.py`, identical for both): 3,000 CBZ files in 300 series, 20 to 30 pages each, pages are 1988x3056
  JPEGs of 170 to 250 KB; 85 % of the books have a `ComicInfo.xml`; plus 30 image PDFs, 30 image EPUBs and 7 text EPUBs.
  No CBR files: there is no free RAR encoder to generate them with.
- **Settings**: every library option at the server's default, except where a row says otherwise. Komga's JVM sized its own
  heap (a quarter of the RAM) unless the row says "512 MB heap" (`-Xmx512m`).
- **Done** means: every book file is in the database, none is waiting for analysis, every book has its file hash, every
  readable book has its cover thumbnail, Komga's task queue is empty, and for StripWolf Server the conversion queue is empty
  with every comic PDF and EPUB converted. The state is polled from each server's own SQLite files.
- **Cold cache**: the page cache was dropped before each scan phase.
- **CPU time** is user plus system time of the whole process; **peak memory** is the kernel's high-water mark of the resident
  set (`VmHWM`).

## Why Komga's default run is so slow

Komga's task log shows where its 54 minutes go: 2,791 s are spent in `RefreshBookMetadata`, 323 s in generating
thumbnails, 97 s in analysing books and 30 s in hashing. `RefreshBookMetadata` is slow because the library option
"import ISBN from barcode" is on by default: Komga decodes pages of every book to look for a barcode. With that option off
the same scan takes 7.5 minutes.

Komga also runs one task at a time by default ("task threads" in its server settings). With 4 threads it finishes in under
3 minutes and uses 2.5 GiB at its peak.

## What changed in StripWolf Server for this

Before this work a first scan of the same library took 176 s (164 s in the repetition) with 174 s of CPU time. Now it takes
37 s with 82 s of CPU time. The changes:

- Books are analysed in parallel (`ScanWorkers`, default: the number of processors, at most 4). Each file is hashed right
  before its analysis, so it is read from disk once instead of in a second pass over the whole library.
- Page dimensions are read from the first 16 KiB of each image (more only when the header is further back) instead of a
  64 KiB prefix, from a pooled buffer. Since then the header bytes are parsed by the server itself (`StripWolf.Formats/Images/ImageHeaders.cs`:
  JPEG, PNG, GIF, WebP, BMP, QOI) without ImageSharp, allocation or exceptions; ImageSharp only sees formats the parser does not
  know and malformed headers. Before, a prefix that ended inside a large Photoshop (APP13), EXIF or ICC segment made ImageSharp
  throw once or twice per page before the analysis read more. First-chance exceptions during a scan: 0 for healthy files (the
  benchmark library has small headers, so it had none before either, runs `fc-base` and `fc-new`; the unit test
  `Analyzing_real_world_like_pages_throws_no_exception` counts them for pages with such segments).
- JPEG covers are decoded at 1/2, 1/4 or 1/8 size by the decoder and resized once: 20 ms instead of 42 ms per cover.
- A rescan of an unchanged folder writes nothing. Before, it renumbered every series and wrote about 46 MB to the
  write-ahead log for 3,000 unchanged books.
- The series totals are refreshed once per series after its books are done, not after every book.

With `ImageWorkers=4` (default 2) the scan takes 25 s at the same peak memory; the default stays at 2 to leave room for
readers on a small NAS.

## Idle memory

Measured on 2026-12-11 on the same machine and library, with `bench.py --mem` (runs `idle-before-large` and `idle-after-large`;
the timing pairs `-t2` and `-t3`). Every number is MiB. **RSS** counts every resident page, also pages of files the kernel can drop
and read again (the binary's code); **PSS** divides shared pages among the processes that map them; **private dirty** is what the
process alone holds and the kernel cannot give to anyone else without swap. Private dirty is the honest cost on a NAS.

### Before and after

"Settled" is 20 s after the last request of a phase; the phases run one after another on one server.

| Moment | Before: RSS / PSS / private dirty | After: RSS / PSS / private dirty |
|---|---|---|
| Fresh start, unclaimed, 10 s | 58.6 / 56.7 / 29.7 | 50.9 / 49.0 / 22.5 |
| Fresh start, unclaimed, after the first idle trim (100 s) | 59.5 / 57.5 / 29.5 | 48.3 / 46.3 / 19.2 |
| Claimed, first scan of 3,067 books done, settled | 100.1 / 95.9 / 74.1 | 78.8 / 76.8 / 56.6 |
| Rescan (nothing changed), settled | 129.9 / 125.7 / 103.7 | 78.3 / 76.3 / 55.5 |
| 1,500 requests (series pages, page images, covers), settled | 235.4 / 231.3 / 207.9 | 92.2 / 90.2 / 66.9 |
| Rescan with 1 % changed and 1 % new books, settled | 238.8 / 234.6 / 211.4 | 116.3 / 114.3 / 90.7 |
| Reading: 100 pages, 20 page thumbnails, a PNG conversion, 5 PDF pages rendered by PDFium, the PDF converted again, settled | 249.4 / 245.3 / 221.5 | 116.7 / 114.7 / 90.6 |
| … then 2 minutes idle | 229.5 / 225.3 / 201.5 | 53.6 / 51.6 / 27.5 |
| … then 10 minutes idle | 229.5 / 225.4 / 201.5 | 54.0 / 52.0 / 27.9 |
| Restart on the same data (claimed, one library, startup scan), 10 s | 154.2 / 150.2 / 121.3 | 95.6 / 93.7 / 63.6 |
| … 2 minutes later | 151.5 / 149.5 / 118.4 | 56.5 / 54.5 / 24.4 |

Peak RSS of the first scan: 165 MiB before, 114 to 119 MiB after. The fresh-start rows were measured separately (`memmap.py`,
same binaries, empty data folder).

Before, the server never gave anything back: after a scan and some reading it stayed at 230 MiB for good, and a restart only went
back to 150 MiB because the startup scan grew it again.

### Where the idle memory goes

After the workload above and 10 idle minutes:

| Part | Before: RSS / private dirty | After: RSS / private dirty | What it is |
|---|---|---|---|
| GC heap | 158.5 / 158.5 | 11.3 / 11.3 | Managed objects. After: the live objects after a compacting collection (5.9 MiB on a fresh start, for example dependency injection, the 330 endpoints of the browser client's files and the API, Kestrel and logging; the rest is state of the work done, such as in-memory caches) |
| Native heap (glibc) | 31.4 / 31.4 | 5.0 / 5.0 | SQLite's two remaining connections, PDFium's state after its first use, zlib, OpenSSL (2.3 MiB on a fresh start) |
| Binary: code and read-only data | 20.1 / 0 | 18.8 / 0 | The executable's pages that were touched (of 37 MB). Clean and file-backed: the kernel drops them under memory pressure and reads them again when needed. Counted in RSS and PSS, not in private dirty |
| Binary: .bss and .hydrated | 10.2 / 10.2 | 9.8 / 9.8 | Native AOT's runtime data structures (type and method tables), written at startup from a compressed form in the binary. A fixed cost that grows with the amount of code compiled in |
| System libraries | 5.5 / 0.5 | 5.1 / 0.5 | libc, libm, libstdc++, libssl/libcrypto (hashing). Shared with every other process that uses them (PSS 1.4 to 3.1 here) |
| libpdfium, libe_sqlite3 | 2.7 / 0.1 | 2.6 / 0.1 | Their code pages, file-backed like the binary's |
| Thread stacks, other | 0.5 / 0.5 | 0.9 / 0.9 | 10 to 12 threads |

What remains in private dirty (28 MiB) is the hydrated runtime data (10), the live managed heap (11), the native heap (5) and small
change. The 19 to 25 MiB of code pages are not memory the server takes from other programs; on a NAS under pressure the kernel
reclaims them first.

### What changed

| Change | Effect | Cost |
|---|---|---|
| **Idle trimmer** (`StripWolf:IdleTrimSeconds`, default 60; see `docs/architecture.md`, "Memory"): after a minute without requests and background work it closes unused archives, releases ImageSharp's pool, closes idle database readers but one and shrinks SQLite's caches, runs one compacting collection and `malloc_trim` | 109 → 54 MiB RSS, 83 → 28 MiB private dirty after the workload (`idle-after-large-notrim` vs `idle-after-large`); restart 96 → 57 MiB | Once per idle period: one blocking full collection of a small heap (about 40 ms here) plus the trim. A request arriving in that moment waits for it; nothing runs while work is in flight. The next request opens a database connection again, and a page request its archive |
| **Gen0 budget at most 4 MiB** (`System.GC.Gen0MaxBudget`). The non-concurrent workstation GC allows up to 200 MiB between gen0 collections (and on this machine its starting budget, derived from the 260 MiB L3 cache, is just as large); the GC keeps that much committed, so 1,500 requests grew the GC heap to 150 MiB with almost no collection | Fresh start 56.5 → 51.9 MiB RSS; after the 1,500 requests 229 → 109 MiB, peak of the first scan 168 → 137 MiB (measured without the arena limit) | More frequent gen0 collections; scan and request times unchanged (below) |
| **Two glibc malloc arenas** (`mallopt(M_ARENA_MAX, 2)` at startup unless `MALLOC_ARENA_MAX` is set; the default allows 8 per core) | After the trim the native heap is 5 MiB instead of 20 (`idle-after-large-arenas32`, `MALLOC_ARENA_MAX=32`); settled values 7 to 15 MiB lower, scan peak 126 → 114 MiB | None measured (scan 34.3 s with 32 arenas, 33.7 to 36.2 s with 2) |
| **No EventSource/EventPipe, no config file watcher** (`EventSourceSupport=false`; `appsettings.json` is read once) | Fresh start 60.2 → 56.5 MiB RSS, 2 threads fewer, binary 2.2 MB smaller | `dotnet-counters`/`dotnet-trace` cannot attach. OpenTelemetry was checked with an OTLP receiver: logs, metrics (with the runtime's `dotnet.gc.*`) and traces still arrive |

### Scan and request times

| Run (3 each, alternating) | First scan wall / CPU | Rescan unchanged | Rescan 1 % | Page image p50 / p95 | Cover p50 / p95 | Series page p50 / p95 |
|---|---|---|---|---|---|---|
| Before | 33.6, 36.3, 35.3 s / 79, 97, 93 s | 0.22 s | 1.11 to 1.22 s | 2.1 to 3.0 / 4.0 to 5.5 ms | 1.2 to 1.3 / 1.5 to 1.8 ms | 3.1 to 3.6 / 3.9 to 4.8 ms |
| After | 33.7, 36.2, 33.7 s / 80, 95, 89 s | 0.22 s | 1.11 to 1.22 s | 2.0 to 2.7 / 4.2 to 5.2 ms | 1.3 to 1.4 / 1.6 to 2.0 ms | 3.1 to 3.3 / 4.0 to 4.6 ms |

Within the noise of this VM (the same binary varies by 3 s between runs).

### Tried and not kept

- **Concurrent GC** (`DOTNET_gcConcurrent=1`): it limits gen0 to 6 MiB only on machines with small caches; here the budget stayed
  large and the heap grew the same (and it adds a background GC thread). The explicit gen0 limit does it on every machine.
- **`OptimizationPreference=Size`**: the binary is 1 MB smaller, the resident memory is the same within the noise. Not worth a
  slower build of the code.
- **`StackTraceSupport=false`, `UseSystemResourceKeys=true`** (not tried): their data are only read when an exception is formatted,
  so they should cost no resident memory, and they would take method names and messages out of the logs.
- **`DOTNET_GCgen0MaxBudget`**: Native AOT ignores this spelling; the setting is `GCGen0MaxBudget` (environment) or
  `System.GC.Gen0MaxBudget` (runtime configuration, used here).
- **A smaller SQLite cache**: the trimmer empties the caches when idle; during work the 4 MiB per connection keep queries fast.

### Limits

- This VM's 260 MiB L3 cache makes the runtime's default gen0 budget extreme; on a NAS processor with a few MiB of cache the
  "before" numbers would have been lower between collections, but the budget may still grow to 200 MiB when little survives. With the
  limit both behave the same.
- The trimmer works when the server is idle. A client that sends a request more often than every `IdleTrimSeconds` (an open
  browser tab, an app, a proxy's health check) used to keep it from ever trimming: on a Synology NAS the server sat at 416 MB for
  10 hours and went to 112 MB with "Free memory now". Now, when no background work has run for `IdleTrimSeconds` and nothing is
  in flight, it trims anyway, at most once every ten `IdleTrimSeconds`.

## Conversion and covers

Measured on 2026-12-11 on the same machine, before and after the review of the image and conversion code (the commits "Fit generated
covers into 300 x 300 like Komga", "Keep pages and rendered PDF bitmaps off the large object heap", "Pool the zip tail buffer and the
PDF cover buffer", "Leave EXIF, XMP and IPTC out of thumbnails"). Every number is from two runs; the scripts are described in
[`tests/bench/README.md`](../tests/bench/README.md#conversion-benchmark), the raw results are `tests/bench/results/conv-*.json` and
`covers-*.json`.

**Cover size.** Covers fit 300 × 300 like Komga's instead of 300 × 400. The small benchmark library (204 covers): 3,773,360 bytes
before (on average 18,496 bytes, 260 × 400), 2,432,658 bytes after (11,924 bytes, 196 × 300), 36 % less (`du`: 4.0 → 2.7 MiB). The
large library's data directory (the 60 MiB above) was not measured again; expect about a third less for its covers.

**In the process** (`tests/bench/ConvBench`, one process per scenario, `ImageWorkers` 2; allocation is managed memory allocated
during the scenario, "LOH" the part on the large object and pinned object heaps):

| Scenario | Before | After |
|---|---|---|
| 40 covers from 1988 × 3056 JPEG pages | 745 ms CPU, 29.5 MiB allocated (19.6 MiB LOH), 87 MiB RSS | 586 ms CPU, 2.3 MiB (no LOH), 63 MiB RSS |
| 4 JPEG pages transcoded to PNG | 5.78 s, 66.8 MiB allocated, 2.61 MB a page | 1.05 to 1.32 s, 41 MiB (39 MiB inside ImageSharp's PNG encoder), 3.03 MB a page |
| 8 pages transcoded to JPEG | 715 ms, 8.5 MiB allocated, 9 gen2 collections | 448 ms, 0.4 MiB, 1 to 3 |
| 60 image PDF pages rendered and encoded | about 5.4 s, 654 MiB allocated (645 MiB LOH/POH), 59 gen2 collections | about 5.4 s (noise 4.5 to 5.6 s), 1.2 MiB, none |
| 60 text PDF pages rendered and encoded | 2.74 s, 861 MiB allocated, CBZ 32.0 MiB | 1.94 to 2.22 s, about 1 MiB, CBZ 31.1 MiB (gray JPEGs) |
| 200 PDF pages passed through as their own JPEG | 212 ms, 45.9 MiB allocated | 156 ms, 2.8 MiB |
| 200 CBZ files opened | 38.1 MiB allocated | 25.7 MiB |
| solid 7z to CBZ | 2.3 MiB allocated (1.9 MiB LOH inside SharpCompress' LZMA decoder) | unchanged |

**Through the API** (`tests/bench/convbench.py`, the Native AOT server, peak RSS over the server's RSS before the phase):

| Phase | Before | After |
|---|---|---|
| Convert a 200-page image PDF (every page rendered) | 18.0 / 17.9 s, peak +75 / +53 MiB | 18.0 / 18.2 s, peak +28 / +27 MiB |
| Convert a 60-page text PDF | 3.13 / 2.70 s, CBZ 32.0 MiB | 2.47 / 2.06 s, CBZ 31.1 MiB |
| 20 PDF pages rendered for a reader | 2.40 / 2.37 s, peak +39 / +21 MiB | 2.07 / 2.01 s, peak +2.6 / +2.6 MiB |
| 100 page thumbnails | 1.44 / 1.34 s | 1.34 / 1.21 s |
| 10 pages as PNG (`?convert=png`) | 15.7 / 15.3 s, 26.3 MiB sent | 3.05 / 2.96 s, 30.5 MiB sent |
| Convert a passthrough PDF, a comic EPUB, a solid 7z | about 0.2 s, 0.11 s, 0.93 s | unchanged |

Rendering dominates PDF conversion (about 71 ms render and 23 ms encode for an image page, 8 ms and 27 ms for a text page) and is
unchanged: PDFium runs on one thread. Overlapping the encoding of one page with the rendering of the next could save up to a quarter
of the wall time; it is not done. Tried and not kept: rendering 32-bit BGRx instead of 24-bit BGR (same time, 5 MiB more RSS).
Text pages as 8-bit gray PNG would be about half the size of a gray JPEG (291 KiB instead of 530 KiB for a 1545 × 2000 page) but
need PNG entries in converted CBZs and the page cache; not done.

**Print PDFs** (2026-12-23, 4-core VM, one 983 MB book of 263 pages with CMYK art and a FOGRA39 profile, rendered at 2000 px and encoded):
483 s before, 88 s after the art is shrunk before its colours are converted (`docs/architecture.md`, "Print PDFs"), peak RSS 267 to 281 MB
before and 270 MB after. Seven pages still take 2 to 3 s: their art is stored with Flate, not as a JPEG. Against PDFium's own colours the pages differ by
0.1 to 2.6 of 255 levels on average (edges and grain, shrunk in another order), without a shift to lighter or darker.

## Reading while a scan runs

Measured on 2026-12-11 on the same machine with `bench.py --phases scanlat` (see
[`tests/bench/README.md`](../tests/bench/README.md#reading-while-a-scan-runs)), before and after "Readers before background work"
(`docs/architecture.md`). A reader reads the small library (204 books) without pause (0.1 s between pages, a page thumbnail every
4th page, the read progress every 3rd) for 40 s while nothing else runs, then during the whole first scan of the large library
(3,067 books, with the conversion of its 60 PDFs and EPUBs), then while four 200-page image PDFs are converted. The server was
limited to 4, 2 or 1 cores with `taskset`. "Before" is the commit before this work (runs `lat-base-*`, `br-base-2c`), "after" the
final code (`lat-new-*`, `br-new-2c`); one run each.

**Page image** (`GET /api/v1/books/{id}/pages/{n}`, ms, p50 / p95 / p99 / max):

| Cores | Situation | Before | After |
|---|---|---|---|
| 4 | idle | 4.1 / 7.0 / 9.2 / 27 | 4.2 / 7.0 / 7.7 / 13 |
| 4 | scan | 8.2 / **215** / 492 / 599 | 3.7 / **6.9** / 10 / 15 |
| 4 | conversion | 3.4 / 6.3 / 7.3 / 13 | 3.6 / 7.0 / 9.8 / 26 |
| 2 | idle | 4.1 / 6.9 / 12 / 249 | 4.5 / 7.4 / 12 / 15 |
| 2 | scan | 13 / **210** / 430 / 470 | 3.7 / **8.1** / 9.7 / 21 |
| 2 | conversion | 3.5 / 8.6 / 11 / 27 | 3.9 / 8.2 / 10 / 15 |
| 1 | idle | 3.7 / 6.6 / 8.3 / 32 | 4.3 / 7.9 / 11 / 17 |
| 1 | scan | 9.0 / **503** / 701 / 801 | 4.4 / **10** / 16 / 21 |
| 1 | conversion | 4.4 / 28 / 36 / 90 | 3.8 / 10 / 15 / 28 |

The other requests moved the same way during the scan: page thumbnails p95 139 / 215 / 479 ms before, 20 / 21 / 25 ms after (4 / 2
/ 1 cores); book details p95 96 / 86 / 447 ms before, 6 / 9 / 9 ms after; saving the read progress p99 176 / 752 / 298 ms before,
5 / 10 / 8 ms after (one save on 1 core took 538 ms). The reader also got more done: about 630 pages during the scan after against
about 280 before, because each page came back sooner and the scan took longer.

**In a browser** (`--browser`: Chromium reads in the app as a person does, 2 cores, ms from the click on "Read" to the first page on
screen and from a key press to the next page on screen, p50 / p95 / max):

| | Before, idle | Before, during the scan | After, idle | After, during the scan |
|---|---|---|---|---|
| Open a book | 42 / 125 / 125 | 223 / 345 / 345 | 42 / 137 / 137 | 49 / 66 / 139 |
| Turn the page | 14 / 143 / 176 | 16 / 270 / 328 | 13 / 32 / 89 | 14 / 28 / 113 |

No page failed to show within 15 s in either run.

**The trade-off: a scan takes longer while someone reads.** While read requests come in, a scan analyzes one book at a time. First
scan of the large library including its conversions, in seconds:

| Cores | Before, no reader | Before, with the reader | After, no reader | After, with the reader | After, with / without the reader |
|---|---|---|---|---|---|
| 4 | 25.5 (3 runs) | 43.2 | 27.1 (3 runs) | 69.4 | 2.6 × |
| 2 | 40.1 (2 runs) | 53.8 | 39.4 (2 runs) | 68.6 | 1.7 × |
| 1 | 66.8 | 65.6 | 69.3 | 73.8 | 1.07 × |

With this reader, who never stops, the scan took 1.6 times as long as before on 4 cores, 1.3 times on 2 cores and 1.1 times on
1 core (where there was only one worker to start with). A person who turns a page every 10 s keeps the scan at one worker for about
a fifth of the time (each request and the 2 s after it, `InteractiveQuietMilliseconds`; computed, not measured). Nobody reading costs nothing: the scan
runs with all its workers again 2 s after the last request.

**Unattended scans** (`--phases first`, no reader, the runs of the table above, before and after alternating): 4 cores 25.5 →
27.1 s (+6 %), 2 cores 40.1 → 39.4 s (−2 %), 1 core 66.8 → 69.3 s (+4 %). The same binary varies by 3 to 5 s between runs on this
VM, so the difference is within the noise or close to it. An earlier version of this work was 17 % slower on 2 cores (`exp5-*`,
4 alternating runs: 36.6 s before, 42.8 s): ImageSharp's `Parallel.For` queued its row work behind other background work on the
background threads; with `HideScheduler` it goes to the thread pool as before (38.0 s; all work on the pool instead of the
background threads: 35.4 s, but then reading during a scan is slow again).

**Idle memory** (`--mem`, 2 minutes after the first scan, after the idle trim): 47.1 MiB RSS and 24.7 MiB private dirty before
(`mem-base`), 48.1 MiB and 25.6 MiB after (`mem-final`). The background threads end after a minute without work; during a scan
there are up to 3 more threads.

Not measured: a NAS with spinning disks (the background threads' lower I/O priority only works with the BFQ scheduler, which this
VM does not use), and readers on other machines over a network.

## Barcodes

The library option `importBarcodeIsbn` (on by default, as in Komga) reads the ISBN barcode on the last page of books without an
ISBN (`docs/architecture.md`, "Barcodes"). Measured on 2026-12-12 on the same 4-core VM (Intel Xeon 2.1 GHz).

**Detection and size.** `tests/bench/BarcodeBench` generates 200 back covers as JPEGs (quality 55 to 91) in five sizes, from
1200 × 1800 to 3976 × 6112 (a 600 dpi A4 scan), 153 of them with an EAN-13 (bars 80 % to 100 % of the nominal width, at any of
six places on the page, tilted up to 3 degrees or turned by 90 degrees, with noise) and 47 without. Each page is decoded to grey
with its long edge halved while it stays at least the given size (a JPEG through the scaled IDCT, as the server does), then
searched; one thread, decoding included:

| Long edge at least | Found | Wrong code | Pages without a code, nothing found | Median ms per page | Mean | p95 |
|---|---|---|---|---|---|---|
| 1000 px | 144 of 153 (94.1 %) | 0 | 47 of 47 | 37.1 | 47.0 | 116.1 |
| 1400 px | 147 of 153 (96.1 %) | 0 | 47 of 47 | 40.6 | 48.4 | 115.9 |
| 1800 px (the default up to reader version 3) | 152 of 153 (99.3 %) | 0 | 47 of 47 | 52.3 | 67.5 | 158.3 |
| **2400 px (the default since reader version 4)** | **152 of 153 (99.3 %)** | **0** | **47 of 47** | **53.5** | **67.2** | **162.3** |
| full size | 151 of 153 (98.7 %) | 0 | 47 of 47 | 55.3 | 85.7 | 292.7 |

A 300 dpi comic page (about 2000 × 3000) has bars of 3 to 4 pixels and stays at full size; halving it to 1.5 to 2 pixels per
bar is what loses codes below 1800 (a bar edge between two pixels turns into grey). Halving pays off for 600 dpi scans: same
detection, a third of the time at p95. Without the three-row consensus (ZXing.Net decoding a row on its own) one page in about
a hundred gave a wrong code with a valid check digit; with it none did.

**An own decoder (reader version 6, 2026-12-22).** Pages of a real collection (4-core VM, two pages at a time, decoding of the
image not included): 159 back covers whose barcode versions 1 to 5 had missed while the OCR read the ISBN (about half show a
barcode at all), 77 back covers read before, 236 covers of books without an ISBN, 70 inner pages.

| Reader | 159 missed: the OCR's ISBN | 77 read before | 236 without ISBN: codes | 70 inner pages: codes | ms per missed page |
|---|---|---|---|---|---|
| ZXing.Net, reader version 5 | 9 | 72 | 58 | 0 | 55 |
| **own decoder, version 6** | **58** | **75** | **68** | **0** | **10** |
| zxing-cpp (native) | 25 | 66 | | 0 | 12 |
| ZBar (native) | 47 | 71 | | 0 | 104 |

Four of the 159 have another code than the OCR's ISBN (a distributor's code or another edition's barcode). Version 6 also reads the
add-on of 7 UPCs and press codes where version 5 did not, and gives none of the 4 add-ons that version 5 made up from print beside
the code. One code version 5 read is lost (its left bar is cut off by the scan; the OCR's close-up reads it). On the 200 generated pages above it finds 153
of 153 at every size, no wrong code.

The decoder takes 10 ms instead of 32 since it finds the edges of a row 16 pixels at a time (`Vector128`), with the same codes on all
542 pages; looking for an area of bars (`BarcodeBox`) went from 9.1 to 0.9 ms. A search allocates about 47 KB per page, the cut-outs of
a close-up 18 KB instead of 2.2 MB (they share one pooled buffer): no new array on the large object heap per page.

**Front covers the OCR need not read (2026-12-22).** Reading the front cover as text was 17 % of the processor time of barcode search and
OCR together on 15 books without an ISBN (23 % on the English ones). `BarcodeBox.MayShow` skips the covers with nothing like a
barcode. Measured on front covers of a real collection, decoded as for the OCR (long edge at least 1600 px):

| Front covers | Something like bars, `MayShow` | An area to read from close up, `Find` |
|---|---|---|
| 424 with a barcode the decoder reads | 424 | 245 |
| 17 with a code only the OCR reads | 17 | 10 |
| 154 without a code | 68 | 15 |

`Find` was measured on the pages as the barcode search decodes them. It would have lost 7 of the 17 codes: it asks for an area that
is well filled, to say where the barcode is, and bars of 1 px on scans of 800 px width are too ragged for that.

**Large pages (reader version 4, 2026-12-20).** The generated pages do not show what real ones did: on 270 real covers from
one collection, 1800 px found none of the 7 barcodes on pages of 3600 to 3999 px (digital albums of 2560 × 3600, bars of about
3 px at full size, 1.5 px halved); 2400 px and full size found all 7, in the same total time (22.9 s against 23.4 s for the 270
pages). Hence 2400: the same detection and time on the generated pages, and such pages are no longer halved.

**Small barcodes (reader version 2, 2026-12-14).** A 1517 × 1600 scan of a Dutch album's back cover has its barcode at about
1.7 px per module; version 1 missed it. The second round of passes for such pages (stretched rows, a local threshold;
`docs/architecture.md`, "Barcodes") finds it. On the 200 generated pages at 1800 px, same VM: still 152 of 153 and no wrong code,
median 41.5 → 50.3 ms, mean 52.4 → 60.2 ms, p95 129.3 → 140.9 ms; the 47 pages without a code now take about 35 ms more each
(six passes instead of three), the pages with one almost nothing more. Managed allocation per page 389 → 559 KiB.

**A library.** The 108 books of a small library made by `tests/bench/genlib.py` (1988 × 3056 pages, no barcodes, so every book
takes the slowest path: all three passes fail), through the published server: the search ran after the scan and the eight
PDF/EPUB conversions and took 8.6 s, **80 ms per book**, one book at a time; the server's peak memory was 182 MiB. For the 3,067
books of the summary that is about 4 minutes of one core, in the background. Komga's barcode search took 2,791 s of its 54-minute
scan (see "Why Komga's default run is so slow").

**Memory.** Measured on 2026-12-12 with `bench.py --phases first --mem --idle-minutes 5` on a generated library of 1,022 books
(`/var/tmp/bench-lib-mid`: 1,020 readable, none with a barcode, so every book takes all three passes), the published server,
once with the search and once with `--library-option importBarcodeIsbn=false`. RSS / private dirty in MiB; the search ran right
after the scan and took 51 to 65 s (about 50 ms of one core per book):

| Moment | Search off | Search on, before the fix | Search on, now |
|---|---|---|---|
| Startup, 10 s | 58.1 / 26.9 | 57.9 / 27.2 | 59.0 / 27.3 |
| First scan done, settled 20 s (the search runs) | 105.7 / 68.4 | 196 to 214 / 159 to 176 | 117.8 / 80.1 |
| Highest RSS while the search ran | (no search) | 215 | 118 |
| Idle 1 min | 100.8 / 63.4 | 152.6 to 214.8 / 115 to 178 | 116.0 / 78.3 |
| Idle 2 min | 64.9 / 27.5 (trimmed) | 146.8 to 208.9 / 109 to 172 | 111.9 / 74.2 |
| Idle 5 min | 65.0 / 27.6 | 64.7 / 27.1 | 65.9 / 28.2 |

Before the fix the GC heap grew to 150 MiB during the search: turning the page by 90 degrees for the third pass copied it
(6 MB, a new array on the large object heap for every book), and the grey copy of each page came from the shared array pool,
which keeps one 8 MiB array per thread that used it (the background threads take turns). Both are gone: the turned pass reads
the page's columns in place, and the grey buffer is one per image service, reused from book to book and dropped with
ImageSharp's pool when idle. The search now allocates about 0.4 MB per page instead of 2.4 to 6.6 MB (`BarcodeBench`, last
column) and adds about 12 MiB while it runs. The idle trimmer always gave the memory back, but only a minute after the search
ended (it counts as background work), so with a search of a minute or more the idle values stayed high for 2 to 3 minutes after
the scan; now they are only 12 MiB above the run without the search in that time, and the same once trimmed. Detection and
speed are unchanged (`BarcodeBench`, 200 pages at 1800 px: 152 of 153 found, no wrong code, median 40.8 ms per page instead of
44.0 ms in the same session).

Run it: `dotnet run -c Release --project tests/bench/BarcodeBench -- 200 1000,1400,1800,2400,0` (`SHOW_MISSES=1` lists the pages
not found).

## Scanning from a slow disk

Measured on 2026-12-14 on the same machine with a library of 1,022 books (4.8 GB, `genlib.py --series 100 --books 1000`),
conversion off, first full scan from a cold page cache. To come closer to a NAS, the benchmark ran in a block I/O control group
that limits the disk to 300 read requests and 120 MB per second (`blkio.throttle.read_iops_device` and `read_bps_device`): every
request then has a fixed cost, much like the seek a spinning disk makes when parallel scan workers take turns. The first scan is
limited by the disk there, not by the processor (about 18 s of CPU time either way).

| | Before | After |
|---|---|---|
| Slow disk, file hashing on (the default) | 75 s | **44 s** |
| Slow disk, file hashing off | 109 s | **44 s** |
| Local SSD, no limit, file hashing on | 9.4 s | 9.5 s |

Peak memory was the same in every pair (161 to 177 MiB). Runs `nas-base-1`, `nas-new-hash`, `nas-base-nohash`, `nas-new-nohash`,
`ssd-base`, `ssd-new`.

What changed:

- **Large reads.** A scan reads every file once from start to end (hashing it), and the analysis and the cover then find it in
  the cache. That read now asks for 1 MiB at a time instead of 128 KiB (`FileHasher.ReadSize`). Measured with the read size as the
  only change (runs `nas-buf-*`): 128 KiB 75 s, 1 MiB 44 s, 4 MiB 43 s but 40 MiB more resident memory with 4 scan workers.
- **One sequential read also without hashing.** Without file hashing, the analysis read about 16 KiB of every page, a small
  request each, plus the cover: only 887 MB of the 4.8 GB, but in so many requests that it took longer than reading everything.
  Now a book of up to 512 MiB is read through first in the same large reads, without hashing it
  (`BookProcessor.ReadThroughMaxBytes`; above that, as with a large PDF, the analysis reads only what it needs).
- **A limit on disk reads** (`ScanDiskReads`, added afterwards, default 0 = no limit): only that many scan workers read a file
  from disk at once; the others analyze books already read. Meant for spinning disks: a two-disk mirror (Synology RAID 1 or SHR
  with two disks) reads one file per disk at full speed, while four reads at once may make both disks seek between files. On a
  DS923+ mirror one scan showed 133 MB/s with four readers while a conversion reached 300 MB/s. On the request-limited disk above
  a limit of 2 made the first scan much slower (170 s instead of 45 s, runs `nas-dr2` and `nas-dr0`; without a limit on the local
  SSD 9.5 s, with 2 10.7 s, run `ssd-dr2`), because that disk answers several requests at once. So it stays off by default; try 2
  and 1 on the NAS itself.
- Tried and not kept: hashing after the analysis instead of before it (in the low priority hashing task, run `nas-hash-after`). Books were not readable
  any sooner (the analysis alone took 105 s, for the reason above) and the scan with hashing took 181 s instead of 75 s.

Run it (as root, cgroup v1; `254:0` is the disk's major:minor from `lsblk`):

```sh
mkdir -p /sys/fs/cgroup/blkio/nas
echo "254:0 300" > /sys/fs/cgroup/blkio/nas/blkio.throttle.read_iops_device
echo "254:0 125829120" > /sys/fs/cgroup/blkio/nas/blkio.throttle.read_bps_device
bash -c 'echo $$ > /sys/fs/cgroup/blkio/nas/cgroup.procs; python3 bench.py --server stripwolf --bin ... --lib ... --label nas-1 \
  --phases first --env StripWolf__ConvertOnScan=false'
```

`bench.py` also prints "readable after", the time until every book is analyzed and has its cover (what a reader sees, while
hashing and the rest may still run).

## Limits of this comparison

- The library is synthetic. Real comics are larger (30 to 100 MB a book is common), which adds reading time for hashing to
  both servers equally and makes the difference in wall time smaller on slow disks.
- One machine with a local SSD, not a NAS with spinning disks and a slower CPU. "Scanning from a slow disk" only imitates a NAS
  disk with a request limit; a real disk's seeks were not measured.
- Komga ran from its jar with the Java 21 installed here, not from its Docker image (which could not be downloaded in the
  test environment). The JVM flags of the official image may differ.
- The container image sizes could not be compared here for the same reason. For orientation: StripWolf Server's published
  folder is 63 MB (a 40 MB binary, 9 MB PDFium, 15 MB browser client) on a chiseled base image without a shell or package
  manager; Komga's jar alone is 127 MB and its image also carries a Java runtime.
- Komga 1.30.2 is the version in the fork this project started from; a newer release may behave differently.
- No CBR or CB7 files were in the benchmark library, so the conversion of solid archives is not part of these numbers.
