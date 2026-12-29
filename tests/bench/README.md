# Scan benchmark: StripWolf Server vs Komga

Scripts that generate a synthetic comic library and measure a server on it: startup, first full scan, rescans, request
latency, CPU time, memory and disk use. Results and the method are written up in `docs/benchmarks.md`.

Needs Python 3 with `requests`, `numpy`, `Pillow` (and `matplotlib` for the chart), a published StripWolf Server
(`dotnet publish src/StripWolf.Server -c Release -r linux-x64 -o /tmp/pub`) and, for the comparison, Komga's jar with Java 21+.
Run as root if possible: the page cache is dropped before every scan phase (`/proc/sys/vm/drop_caches`); without root the
script reads the library once instead (warm cache for both servers) and records that in the result.

```sh
# the libraries (the large one is about 15 GB; pages are rendered once into <out>.pool)
python3 genlib.py generate --out /var/tmp/bench-lib-small --series 20 --books 200
python3 genlib.py generate --out /var/tmp/bench-lib-large --series 300 --books 3000

# one run per server, each from an empty data directory (/var/tmp/bench-data/<label>), never two at the same time
python3 bench.py --server stripwolf --bin /tmp/pub/StripWolf.Server --lib /var/tmp/bench-lib-large --label sw-large-1
python3 bench.py --server komga --jar /opt/komga/komga-1.30.2.jar --lib /var/tmp/bench-lib-large --label komga-large-1

# variants: two cores, a small Komga heap, scan only (no conversion), only some phases
python3 bench.py ... --taskset 0,1
python3 bench.py --server komga ... --xmx 512m --phases first
python3 bench.py --server stripwolf ... --env StripWolf__ConvertOnScan=false
python3 bench.py --server komga ... --library-option importBarcodeIsbn=false --komga-task-pool 4

# memory: a snapshot (RSS, PSS, private dirty, breakdown by mapping) 20 s after every phase, a reader's work (pages, page
# thumbnails, a PDF page rendered by PDFium and converted again), 10 idle minutes, and a restart on the same data
python3 bench.py --server stripwolf ... --mem --phases first,rescan,latency,mutate,reading,restart --idle-minutes 10
python3 memmap.py <pid>                             # the breakdown of any running process

python3 report.py                                   # Markdown tables of results/*.json
python3 report.py --chart chart.png --chart-runs komga-large-1,sw-large-1 --chart-names Komga,StripWolf
```

## What a run does

1. Restores the library (`genlib.py restore`), drops the page cache, starts the server with an empty data directory and
   samples `/proc/<pid>` every 0.25 s (RSS, CPU time = utime + stime + cutime + cstime of all threads, I/O).
2. **Startup**: time until `GET /api/v1/claim` (StripWolf: `/api/stripwolf/v1/claim`) answers 200; idle RSS 10 s later. Claims the server (`POST` to the same address).
3. **First scan**: creates the library with `POST /api/v1/libraries` (StripWolf: `/api/stripwolf/v1/admin/libraries`; `{"name", "root"}`, every other option at the server's
   default; both servers start a scan on creation) and polls until the server is **done** (below). Then records the CPU time of
   the next 10 s (should be about zero), waits 20 s and records the settled RSS and the data directory size.
4. **Rescan, nothing changed**: drops the page cache, `POST /api/v1/libraries/{id}/scan`, waits for the scan's log line
   (StripWolf: `Scanned library`, Komga: `Library updated in`), then for "done".
5. **Latency**: drops the page cache, then 500 requests each (one warm-up first) over one keep-alive connection with Basic
   auth: `GET /api/v1/series?page=n&size=20`, `GET /api/v1/books/{id}/pages/{n}` (random CBZ books, pages 1-15),
   `GET /api/v1/books/{id}/thumbnail`; p50, p95 and max.
6. **Rescan, 1 % changed**: `genlib.py mutate` gives 1 % of the CBZs a new modification time and adds 1 % new CBZs, then a
   scan as in 4 (done = the new books are in and everything is done again); the library is restored afterwards.
7. With `--phases ...,reading`: a reader's work (5 pages and a page thumbnail of 20 CBZs, one page converted to PNG, 5 pages of a
   PDF whose converted CBZ was removed, so PDFium renders them, and the CBZ that this visit converts again).
8. With `--idle-minutes N`: nothing for N minutes, snapshots after 1, 2, 5 and 10 of them. With `--phases ...,restart`: the server
   is stopped and started again on the same data (claimed, with the scanned library; its startup scan finds nothing new).
9. Stops the server (SIGTERM) and writes `results/<label>.json` (every phase, the done state, an RSS/CPU time series, and with
   `--mem` the memory snapshots under `memory`).

With `--mem` every phase ends with a snapshot after 20 quiet seconds (`memmap.py`): RSS, PSS (shared pages divided among the
processes that map them), private dirty memory (what the process alone holds and the kernel cannot drop without swap), and RSS per
group of mappings: the binary's code and its data, the GC heap, the native heap (glibc arenas), thread stacks, libraries.

## Done

Besides "done", a run prints and records (`readable_s`) the time until every book is in, analyzed and has its cover: what a reader
sees, while hashing and the rest may still run. With `--library-option hashFiles=false` StripWolf Server's done state expects no
hashes. To imitate a NAS disk, run the script in a block I/O control group with a request limit (see "Scanning from a slow disk"
in `docs/benchmarks.md`).

Polled every 0.5 s from the servers' own SQLite files, opened read-only:

- **StripWolf Server**: every book file is in the database and not deleted; no book has media status `UNKNOWN` or `OUTDATED`
  (all analyzed); every book has its file hash (`hashFiles` is on by default); every `READY` book has a cover thumbnail row;
  and, with `ConvertOnScan` on (the default), the conversion queue is empty and idle (`GET /api/stripwolf/v1/admin/conversions`, asked
  only once the database part holds: a request counts as someone using the server, which slows a scan down) and every comic PDF
  and EPUB has its CBZ in `cache/converted` (`*.pinned.cbz`, converted ahead of time).
- **Komga**: its task queue (`tasks.sqlite`, table `TASK`) is empty; every book file is in the database and not deleted; no
  book has media status `UNKNOWN` or `OUTDATED`; every book has its file hash; every `READY` book has a thumbnail row
  (`THUMBNAIL_BOOK`; text EPUBs without a cover image are allowed to have none).

## Reading while a scan runs

`--phases scanlat` (instead of `first`) measures what a reader feels while the server is busy. The reader library (a second,
smaller library) is scanned first; then a reader reads it for `--latency-seconds` (default 40) while nothing else runs ("idle"),
during the first scan of `--lib` ("scan"), and with `--conv-lib` while the PDFs of that library are converted to CBZ
("conversion"). The reader (`ReaderLoad`) requests book details, the pages list, a page of the series list and a cover, then
pages one after the other (a page thumbnail every 4th page, the read progress every 3rd) with `--reader-think` seconds (0.1)
between them; p50, p95, p99 and max per request type and situation go to `reading_latency` in the result.

With `--browser` a Chromium reads instead (`browser-reading.js`, needs Node.js with the `playwright` package and its browser): it
signs in, opens books inside the app as a person does and measures, in the page, the time from clicking "Read" to the first page
on screen and from a key press to the next page on screen (`browser_latency`; a page that does not show within 15 s counts as a
timeout).

```sh
python3 bench.py --server stripwolf --bin /tmp/pub/StripWolf.Server --lib /var/tmp/bench-lib-large \
    --reader-lib /var/tmp/bench-lib-small --conv-lib /var/tmp/bench-convlib --phases scanlat --taskset 0,1 --label lat-2c
python3 bench.py ... --phases scanlat --browser --label browser-2c
```

The conversion library used in `docs/benchmarks.md` is four copies of the 200-page image PDF of `genconv.py` (see below):
`mkdir -p /var/tmp/bench-convlib/Heavy` and hard-link `/var/tmp/bench-conv/Conv/Image PDF 200.pdf` there as `Image PDF 1.pdf`
to `Image PDF 4.pdf`.

## Conversion benchmark

Measures the image and conversion code (PDF, EPUB and solid archive to CBZ, page transcoding, covers and page thumbnails); the
results are in `docs/benchmarks.md`, "Conversion and covers". Needs `py7zr` in addition to the packages above.

```sh
python3 genconv.py --out /var/tmp/bench-conv        # inputs: <out>/Conv (a library) and <out>/pages (single pages)

# through the API of the published (AOT) server: one conversion per book, then PDF pages, page thumbnails and PNG pages, each
# with wall time, CPU time and peak RSS (reset per phase, needs root); writes results/<label>.json
python3 convbench.py --bin /tmp/pub/StripWolf.Server --inputs /var/tmp/bench-conv --label conv-after-1

# in the process (not part of the solution): allocated bytes, LOH/POH allocations (GCAllocationTick events), gen2 collections,
# CPU time and peak RSS per scenario, each scenario in a process of its own
dotnet build -c Release ConvBench
./convbench-inproc.sh ConvBench/bin/Release/net11.0/ConvBench.dll /var/tmp/bench-conv            # or name scenarios:
./convbench-inproc.sh ConvBench/bin/Release/net11.0/ConvBench.dll /var/tmp/bench-conv cover pdf-text

# cover sizes: a scan without conversion of the small library; the result's data_after_first_scan has thumbnails_mib
python3 bench.py --server stripwolf --bin /tmp/pub/StripWolf.Server --lib /var/tmp/bench-lib-small --label covers-a \
    --phases first --env StripWolf__ConvertOnScan=false
```

To compare with an older commit, check it out into a worktree (`git worktree add /tmp/sw-base <commit>`), publish it, and run the
Python scripts against both binaries one after the other, never at the same time. ConvBench calls `StripWolf.Server.Files` and
`StripWolf.Server.Imaging` directly (`StripWolf.Server.Core` before the split into ports and adapters), so for commits before "Keep pages and rendered PDF bitmaps off the large object heap" its PDF scenarios need the older
API (`PdfPageImage` held managed byte arrays then, and BGRA pixels were encoded with `EncodeBgraAsJpegAsync`).

## Barcode benchmark

Detection rate, wrong reads and time per page of the back-cover barcode search (`StripWolf.Barcodes/ComicBarcodes.cs`) on generated
back covers (`tests/Shared/TestBarcodes.cs`) at several decode sizes; the results are in `docs/benchmarks.md`, "Barcodes". Not
part of the solution.

```sh
dotnet run -c Release --project tests/bench/BarcodeBench -- 200 1000,1400,1800,2400,0   # pages, long edges (0: full size)
SHOW_MISSES=1 dotnet run -c Release --project tests/bench/BarcodeBench -- 200 1800        # also lists the pages not found
```

