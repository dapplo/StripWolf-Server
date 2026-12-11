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

python3 report.py                                   # Markdown tables of results/*.json
python3 report.py --chart chart.png --chart-runs komga-large-1,sw-large-1 --chart-names Komga,StripWolf
```

## What a run does

1. Restores the library (`genlib.py restore`), drops the page cache, starts the server with an empty data directory and
   samples `/proc/<pid>` every 0.25 s (RSS, CPU time = utime + stime + cutime + cstime of all threads, I/O).
2. **Startup**: time until `GET /api/v1/claim` answers 200; idle RSS 10 s later. Claims the server (`POST /api/v1/claim`).
3. **First scan**: creates the library with `POST /api/v1/libraries` (`{"name", "root"}`, every other option at the server's
   default; both servers start a scan on creation) and polls until the server is **done** (below). Then records the CPU time of
   the next 10 s (should be about zero), waits 20 s and records the settled RSS and the data directory size.
4. **Rescan, nothing changed**: drops the page cache, `POST /api/v1/libraries/{id}/scan`, waits for the scan's log line
   (StripWolf: `Scanned library`, Komga: `Library updated in`), then for "done".
5. **Latency**: drops the page cache, then 500 requests each (one warm-up first) over one keep-alive connection with Basic
   auth: `GET /api/v1/series?page=n&size=20`, `GET /api/v1/books/{id}/pages/{n}` (random CBZ books, pages 1-15),
   `GET /api/v1/books/{id}/thumbnail`; p50, p95 and max.
6. **Rescan, 1 % changed**: `genlib.py mutate` gives 1 % of the CBZs a new modification time and adds 1 % new CBZs, then a
   scan as in 4 (done = the new books are in and everything is done again); the library is restored afterwards.
7. Stops the server (SIGTERM) and writes `results/<label>.json` (every phase, the done state, an RSS/CPU time series).

## Done

Polled every 0.5 s from the servers' own SQLite files, opened read-only:

- **StripWolf Server**: every book file is in the database and not deleted; no book has media status `UNKNOWN` or `OUTDATED`
  (all analyzed); every book has its file hash (`hashFiles` is on by default); every `READY` book has a cover thumbnail row;
  and, with `ConvertOnScan` on (the default), the conversion queue is empty and idle (`GET /api/stripwolf/v1/conversions`) and
  every comic PDF and EPUB has its CBZ in `cache/converted` (`*.pinned.cbz`, converted ahead of time).
- **Komga**: its task queue (`tasks.sqlite`, table `TASK`) is empty; every book file is in the database and not deleted; no
  book has media status `UNKNOWN` or `OUTDATED`; every book has its file hash; every `READY` book has a thumbnail row
  (`THUMBNAIL_BOOK`; text EPUBs without a cover image are allowed to have none).
