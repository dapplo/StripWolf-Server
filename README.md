# StripWolf Server

A lightweight, self-hosted comic book server for [StripWolf](https://github.com/dapplo/StripWolf) and for reading comics in the browser.

It speaks the [Komga](https://komga.org) REST API, so Komga clients can use it as a drop-in replacement, and has its own complete StripWolf API (`/api/stripwolf/v1`) with everything Komga offers plus faster endpoints and extra data, used by StripWolf and the browser reader.

Built with .NET 11 (Native AOT), ASP.NET Core, Blazor, Aspire and SQLite. Work in progress.

## Features

- Reads CBZ/ZIP, CBR/RAR (RAR4 and RAR5), CB7/7z, CBT/TAR, PDF and EPUB, detected by content, not by extension.
- Comic PDFs and image EPUBs are read page by page and converted to CBZ in the background; solid RAR/7z archives (slow to page
  through) are converted to CBZ once, page images copied unchanged. Originals are never changed.
- Text PDFs and EPUBs stay out of the comic catalogue, on an "Ignored files" list where an admin can include them.
- Folder = series, as in Komga; cheap rescans that only open new or changed files.
- Every ComicInfo.xml element is kept: page types, double pages and bookmarks are used by the reader; `SeriesGroup` and `StoryArc`
  fill collections and read lists. Hand-edited metadata is locked against rescans.
- Browser reader: single page, double page and continuous scroll; left to right, right to left and vertical; fit modes,
  keyboard, touch and click zones, thumbnail strip, bookmarks, progress shared with the app. Light and dark theme, phone layout.
- ACBF comics: ACBF documents inside archives and standalone `.acbf` books are read (metadata, page order, embedded images), and
  their panel frames give the browser reader a **panel-by-panel** mode; a panel editor in the browser draws and corrects panels; the
  book search finds comics with panels.
- ISBNs and US comic UPCs read from printed barcodes (back cover, front cover, pages 2 and 3) and, optionally, from imprint pages
  by text recognition; book details filled in from national library catalogues, Open Library and Google Books by ISBN, and from
  Metron by UPC (opt-in). Duplicates by file, ISBN or barcode.
- Read-only libraries are never written to. Writable libraries take uploads (resumable) and replacements, which hide the original
  instead of overwriting it.
- Users with per-library access and rights, API keys, and pairing of the StripWolf app by QR code or short code.

![The home page in the browser](docs/images/guide-home.png)

![Double-page mode in the browser reader](docs/images/reader-double-page.png)

How to use it: the [user guide](docs/user-guide.md). Everything it does: [docs/features.md](docs/features.md).

## Documentation

- [User guide](docs/user-guide.md): finding and reading comics in the browser, for everyone with an account.
- [Features](docs/features.md): what the server does, for the people running it.
- [Scan speed](docs/scan-speed.md): scan history, test runs that measure the fastest scan settings for a library's disks.
- [Installation](docs/install.md): the folders (`/data`, `/comics`, `/library`, `/import`, `/backups`) and what each is for, Docker and
  Synology step by step, Tailscale Serve and Funnel, backups, updating, troubleshooting; standalone downloads for Windows, macOS and
  Linux, running as a service.
- [Developer guide](docs/developer-guide.md): where to make a change, and the steps for common ones.
- [Architecture](docs/architecture.md): projects (ports and adapters), configuration settings, storage, scanning, reading, conversions, security.
- [Komga compatibility](docs/komga-compatibility.md): the Komga API (`/api/v1`): which Komga endpoints are implemented, and the deliberate differences.
- [StripWolf API](docs/stripwolf-api.md): the `/api/stripwolf/v1` endpoints (Komga's mirrored plus the StripWolf extras) with wire formats and examples.
- [API authentication](docs/api-auth.md): claim, sign-in, sessions, API keys, roles.
- [ComicInfo.xml](docs/comicinfo.md): how each ComicInfo element is read, stored and used.
- [ACBF](docs/acbf.md): ACBF documents inside archives and standalone `.acbf` books, and how they map to ComicInfo.
- [Panels](docs/panels.md): panels from ACBF frames, how they are stored, and reading panel by panel.
- [Data layer](docs/data-layer.md): SQLite schema, migrations, access control and repositories.
- [Browser client](docs/client.md): structure of the Blazor client and the routes it uses.
- [Benchmarks](docs/benchmarks.md): measured scan and reading performance.
- [NuGet packages](docs/packages.md): the code shared with the StripWolf app, its versioning and how to release it.
- [Backups and recovery](docs/backup.md): the automatic database backups, restoring one, and the recovery page.
- [Identification file](docs/identification-file.md): barcode and OCR results per book file, taken to a new server.
- [Helpers](docs/helpers.md): a faster computer that searches the comics for barcodes and ISBNs for the server.
- [Book search](docs/book-search.md): the "Find books" page and its conditions.
- [Names from file names](docs/file-names.md): how titles, series and numbers are read from file and folder names.
- [Folder structure](docs/folder-structure.md): author folders, groups and series split over several folders.
- [Import folders](docs/imports.md): an inbox per library for new comics, its decisions, journal and undo.
- [Remote sync](docs/remote-sync.md): copying the comics this server lacks from a friend's Komga or StripWolf Server.
- [Loose books](docs/loose-books.md): one-shots in a library's folder and joining them to a series.
- [Missing books](docs/missing-books.md): the numbers a series lacks, found on remote servers and retrieved from there.
- [ISBN lookup](docs/isbn-lookup.md): book details from online catalogues by ISBN or UPC, and "Fetch details" by title.
- [OCR](docs/ocr.md): ISBNs read from imprint pages.
- [Access log](docs/access-log.md): requests without sign-in, per address and day.
- [Continuous integration](docs/ci.md): the GitHub Actions workflows, what each builds and publishes.

## License

GPL-3.0, see [LICENSE](LICENSE). The API design follows Komga (MIT, © Gauthier Roebroeck). PDFs are rendered with PDFium
(BSD-3-Clause); see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Development

```bash
dotnet tool install -g Aspire.Cli --version 17.0.1   # once, for the Aspire app host
dotnet build -c Release
dotnet test -c Release
dotnet run --project src/StripWolf.Server            # http://localhost:25600
dotnet run --project src/StripWolf.Server.AppHost    # the same, with the Aspire dashboard (http profile)
dotnet run --project src/StripWolf.Server.AppHost --launch-profile http-lan   # reachable from a phone: http://<hostname>:25600
build/package.sh linux-x64 dev artifacts && build/smoke-test.sh artifacts/stripwolf-server-dev-linux-x64.tar.gz   # standalone download
```

The Aspire app host is for development only (dashboard with logs, traces and metrics); the image and the downloads run the
server alone. `http-lan` (the server project has a profile of the same name) listens on every interface instead of localhost,
to test with the StripWolf app; see [docs/install.md](docs/install.md#development-with-aspire).

The app host's default launch profile is `http` (`src/StripWolf.Server.AppHost/Properties/launchSettings.json`), also for
`aspire run` and Visual Studio: the dashboard is at <http://localhost:15280> (the console prints the sign-in link with its token),
its resource service and OTLP endpoints use plain http on localhost (`ASPIRE_ALLOW_UNSECURED_TRANSPORT=true`), so no certificate is
needed, and the server runs on its own http profile, <http://localhost:25600>. The `https` profile
(`dotnet run --project src/StripWolf.Server.AppHost --launch-profile https`, dashboard at <https://localhost:17280>) needs a trusted
ASP.NET Core development certificate; create and trust it once with `dotnet dev-certs https --trust` (on Linux, see
`dotnet dev-certs https --help` for trusting it), otherwise the dashboard cannot reach the resource service ("UntrustedRoot").

Where to make a change: [docs/developer-guide.md](docs/developer-guide.md). The design: [docs/architecture.md](docs/architecture.md).

## Without Docker

Every [release](https://github.com/dapplo/StripWolf-Server/releases) has a standalone download for Windows (x64), macOS (Apple
silicon and Intel) and Linux (x64 and arm64): unpack it, start `StripWolf.Server`, open <http://localhost:25600>. It listens on
port 25600 on every network interface (so the StripWolf app can connect) and keeps its data in `data/` next to the executable.
See [docs/install.md](docs/install.md) (also for Gatekeeper and SmartScreen, the firewall and running it as a service).

## Docker

Step by step, with a full compose file, Synology, Tailscale and backups: [docs/install.md](docs/install.md).

```bash
docker run -d --stop-timeout 30 -p 25600:25600 -v stripwolf-data:/data -v /path/to/comics:/comics:ro -v stripwolf-library:/library \
  ghcr.io/dapplo/stripwolf-server:latest
```

`/comics` is your collection, mounted read-only: add it as a library and the server only reads it. `/library` is a volume the
server may write to: give the library a write folder in it (for example `/library/comics`) to upload comics from the browser or
the API into that library, to store CBZ conversions of its PDFs and solid archives for the same books, and
to replace books with another file (replacing never overwrites or deletes a file: the original is only hidden, and deleting the
new file brings it back). Uploading needs the "Upload comics" right and replacing a book the separate "Replace books" right
(admins have both; new users neither). A bind mount for `/library` must be writable by uid 1654. See
[docs/architecture.md](docs/architecture.md#read-only-libraries-write-folders-and-writable-roots) and, for a compose example and the most useful
settings, [docs/features.md](docs/features.md#running-it).

PDFs and comic EPUBs are read page by page in the browser and by StripWolf; the server can also hand them out as CBZ, or store
CBZ copies in the library's write folder, read as the same books (library option "Convert PDFs and comic EPUBs to CBZ"). Text EPUBs are offered for download.
Solid CBR and CB7 archives (solid RAR4/RAR5 and 7z, where every page needs all pages before it unpacked) are detected and
converted to CBZ once in the background, page images copied unchanged, so reading them is fast afterwards (library option
"Convert solid CBR and CB7 archives to CBZ", on by default); originals are never changed.
`docker run --rm ghcr.io/dapplo/stripwolf-server:latest --self-check` checks that PDF rendering works in the image.
