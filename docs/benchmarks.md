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
  files, 60 MiB), 334 MiB with it (257 MiB of converted CBZ files in the conversion cache, which is bounded at 5 GiB).
- **Barcode ISBN search.** Komga can read an ISBN from a barcode on the pages. StripWolf Server does not have this feature.

## What was measured

| | Komga | StripWolf Server |
|---|---|---|
| Startup until the API answers | 10.1 s | 0.18 s |
| Idle memory (RSS) 10 s after startup | 535 MiB | 66 MiB |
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
  64 KiB prefix, from a pooled buffer.
- JPEG covers are decoded at 1/2, 1/4 or 1/8 size by the decoder and resized once: 20 ms instead of 42 ms per cover.
- A rescan of an unchanged folder writes nothing. Before, it renumbered every series and wrote about 46 MB to the
  write-ahead log for 3,000 unchanged books.
- The series totals are refreshed once per series after its books are done, not after every book.

With `ImageWorkers=4` (default 2) the scan takes 25 s at the same peak memory; the default stays at 2 to leave room for
readers on a small NAS.

## Limits of this comparison

- The library is synthetic. Real comics are larger (30 to 100 MB a book is common), which adds reading time for hashing to
  both servers equally and makes the difference in wall time smaller on slow disks.
- One machine with a local SSD, not a NAS with spinning disks and a slower CPU.
- Komga ran from its jar with the Java 21 installed here, not from its Docker image (which could not be downloaded in the
  test environment). The JVM flags of the official image may differ.
- The container image sizes could not be compared here for the same reason. For orientation: StripWolf Server's published
  folder is 63 MB (a 40 MB binary, 9 MB PDFium, 15 MB browser client) on a chiseled base image without a shell or package
  manager; Komga's jar alone is 127 MB and its image also carries a Java runtime.
- Komga 1.30.2 is the version in the fork this project started from; a newer release may behave differently.
- No CBR or CB7 files were in the benchmark library, so the conversion of solid archives is not part of these numbers.
