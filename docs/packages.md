# NuGet packages

The server and the StripWolf app ([dapplo/StripWolf](https://github.com/dapplo/StripWolf)) share code through NuGet packages
published from this repository to [nuget.org](https://www.nuget.org). nuget.org needs no account or token to install a
package, so anyone can clone and build either project.

Package IDs start with `Dapplo.`, the ID prefix reserved for the dapplo account on nuget.org (verified checkmark; nobody else can
publish under it). The assemblies and namespaces keep their names without the prefix (`StripWolf.Server.Contracts`).

| Package | Project | Version in | What it holds |
|---|---|---|---|
| `Dapplo.StripWolf.Server.Contracts` | `src/StripWolf.Server.Contracts` | its `.csproj` | The wire DTOs of the StripWolf client API, the pairing link and code rules a client needs (`PairingAddress`, `PairingCodeRules`, `PairingLink`), the capabilities helpers (`StripWolfCapabilities`) (`/api/stripwolf/v1`, [stripwolf-api.md](stripwolf-api.md); not the admin API, whose types are in the unpublished `src/StripWolf.Server.Contracts.Admin`) and their source-generated `JsonSerializerContext`s |
| `Dapplo.StripWolf.Formats` | `src/StripWolf.Formats` | its `.csproj` | The comic file formats: the container format from the first bytes (ZIP, RAR, 7-Zip, TAR, PDF, EPUB, ACBF), ComicInfo.xml ([comicinfo.md](comicinfo.md)) and ACBF ([acbf.md](acbf.md)) reading and writing (with the panel frames), natural page order, image types and sizes from file headers, the automatic front cover of wrap-around scans (`StripWolf.Formats.Images.CoverCrop`, `AlignToFold` moves it to the spine's fold found in a page's brightness), the 3D book rules (`BookCovers`: back cover page, thickness, wrap-around front/spine/back, the turning book's view distance and size), the EPUB check (is an EPUB a picture book, which image is each page, its metadata), names from file names ([file-names.md](file-names.md)) and safe file names (`SafeFileNames`), which archive entries are pages (`PageEntries`), ISBN/GTIN/UPC rules and ISBNs in text (`StripWolf.Formats.Identifiers`: `Isbn`, `Gtin`, `IssueCodes`, `IsbnText`, `IssueCodeText`, `BarcodePages`), normalized panels (`StripWolf.Formats.Panels`: `Panel`, `AcbfPanels`, `PanelCodec`), the quality comparison of two copies of a book (`StripWolf.Formats.Quality`: `CopyQuality`, `BookQuality`; the server's "better copies" rule, used by the app before it offers to replace the server's copy), what a catalogue knows about a book and how the answers of several are merged (`StripWolf.Formats.Catalogues`: `BookRecord`, `BookRecordMerge`, `IsbnSourceGroups`, `IBookCatalogues`), which pages may hold the imprint and how a book is searched by OCR (`StripWolf.Formats.Ocr`: `ImprintSearch`, `TextPage`, `ITextReader`), the archive types (`StripWolf.Formats.Archives`: `IComicArchive`, `ComicArchiveEntry`, `ArchiveLimits`, the exceptions) |
| `Dapplo.StripWolf.Archives` | `src/StripWolf.Archives` | its `.csproj` | The archive readers (`StripWolf.Archives.ComicArchive.Open`): ZIP, RAR, 7-Zip and TAR, the format from the content, bounded by `ArchiveLimits`, with the server's workarounds for damaged and old files. Depends on `Dapplo.StripWolf.Formats` and SharpCompress. Also the file hash (`FileHashes`, XXH3-128) the upload duplicate check compares, and `CbzPanelWriter`, which writes panels as ACBF into a copy of a CBZ, and `ArchiveQuality`, which measures an archive's pages for `CopyQuality` from their image headers |
| `Dapplo.StripWolf.Barcodes` | `src/StripWolf.Barcodes` | its `.csproj` | The comic barcode reader (`StripWolf.Barcodes.ComicBarcodes`): EAN-13 (ISBN, UPC-A) with its add-on on a cover or indicia page, from greyscale or BGR(A) pixels. Depends on `Dapplo.StripWolf.Formats` |
| `Dapplo.StripWolf.Catalogues` | `src/StripWolf.Catalogues` | its `.csproj` | The online book catalogues ([isbn-lookup.md](isbn-lookup.md)): `CatalogueClient` asks the DNB, BnF, KB, Library of Congress, Open Library, Google Books and Metron about an ISBN, an issue UPC or a title, and Metron and the Grand Comics Database about a series and its issues, with the keys the user entered. Depends on `Dapplo.StripWolf.Formats` |
| `Dapplo.StripWolf.Ocr` | `src/StripWolf.Ocr` | its `.csproj` | The text recognition of imprint pages ([ocr.md](ocr.md)): `PageTextReader` runs the PP-OCR models on ONNX Runtime. Without the native library and the models: the server ships them, the StripWolf desktop app downloads them when its user switches the text recognition on (`OnnxRuntimeLibrary.UseFile`, `OcrModels`). Depends on `Dapplo.StripWolf.Formats` and `Microsoft.ML.OnnxRuntime.Managed` |
| `Dapplo.StripWolf.Helpers` | `src/StripWolf.Helpers` | its `.csproj` | A program as a helper of a server ([helpers.md](helpers.md)): `HelperRunner` (pairing, folders, speed, pause and the state for a live view), `HelperWorker`, the messages (`HelperProtocol`) with the version check (`HelperVersions.Fits`), the HTTP client, and the searches of a book the server uses itself (`BarcodeSearch`, `TextSearch`). What it needs of a program, such as decoding images or opening comics, are ports (`IHelperProgram`, `IHelperStore`). Depends on `Dapplo.StripWolf.Formats` |

## Rules for a package project

- The package metadata (authors, license, the StripWolf wolf icon `build/package-icon.png`, which is the app's logo, and the repository link) is shared
  in `Directory.Build.props`; a package project only sets `IsPackable`, its `PackageId` and its description.
- No package or project references: the package must install into the AOT desktop app, the trimmed Android and iOS apps and the
  AOT server without pulling anything in. `ArchitectureTests` check the references. The one exception is
  `Dapplo.StripWolf.Archives`, which exists to wrap SharpCompress: it references `Dapplo.StripWolf.Formats` (project reference,
  packed as a package dependency) and SharpCompress (and `System.IO.Hashing`), nothing else. Likewise `Dapplo.StripWolf.Barcodes`
  has a decoder of its own (ZXing.Net up to 1.2.0): it references `Dapplo.StripWolf.Formats`, nothing else, and only the Imaging adapter uses it. Its callers only need the types in
  Formats, so code that reads pages does not depend on the decompressors. `Dapplo.StripWolf.Catalogues` follows the same rule: only
  Formats, no logging library (it reports through a delegate), no key or account inside. `Dapplo.StripWolf.Ocr` needs ONNX Runtime's managed
  part besides Formats, never `Microsoft.ML.OnnxRuntime` itself: that would put its native library (20 to 48 MB) into the app.
- `Dapplo.StripWolf.Helpers` references only Formats, and the server's Application layer uses it: its searches are the server's own.
  Its JSON is spoken between releases that never saw each other: a field may be added, anything else raises
  `HelperProtocol.Version` (`HelperProtocolTests` hold the names).
- **An app is only a helper while its searches are the server's.** A pull request that raises the version of the barcode reader
  (`ComicBarcodes.Version`), of the text rules (`ImprintPages.Version`, `ReadVersion`, `TextPage.Version`) or of
  `HelperProtocol` keeps the released apps from helping until an app with the new packages is out: say so in the pull request, and
  update the packages in the app soon after.
- A change in `Dapplo.StripWolf.Archives` that needs new Formats types raises both versions in the same pull request; the workflow
  publishes both from the same run.
- `IsAotCompatible` and `IsTrimmable` are on; a trim or AOT warning is a build error, like everywhere in this repository.
- Its own version, independent of the server's: the server's `v*` releases and the pre-release on every merge to `main` do not
  publish packages.
- Semantic versioning of the API the types describe: a new field, type or endpoint is a minor version; removing or renaming
  one, or changing a field's meaning, is a major version (and a breaking change of the StripWolf API, which needs a reason). A
  fix that changes no JSON is a patch version. Readers ignore unknown JSON properties, so an app on an older package keeps
  working against a newer server.
- A package that depends on a pre-release (`Dapplo.StripWolf.Archives` on SharpCompress 0.51 beta) is a pre-release itself, such as
  `1.4.0-beta.1`: NuGet refuses the opposite (NU5104), and nobody gets it without asking for it. The server uses the project and so the
  beta; the app stays on the last stable package. Once the dependency is final, the package gets its stable version.
- For `Dapplo.StripWolf.Formats` the same rules apply to its public C# API. A change in what the parsers return for the same
  file (another page order, another ComicInfo value) is at least a minor version and named in the release notes, because the
  app and the server must agree on it (page numbers in read progress and thumbnails depend on the page order).
- The app only needs a newer package when it starts to use something new; Dependabot in the app offers the update.
- `Dapplo.StripWolf.Server.Contracts` holds only the client API: what an app or a reader uses. The admin API's types (library
  settings, users, tasks, conversions, imports, syncs, server status, ...) are in `src/StripWolf.Server.Contracts.Admin`, which only
  the server and the browser client reference and which is never packed: the app never administers a server, and admin types can
  change with every server version without a new package. 2.0.0 moved them out.

## Releasing

Nothing to do by hand: no tags, no button.

1. A pull request that changes a package's files raises that package's `<Version>` in its project file (SemVer, rules above).
   The `NuGet packages` workflow (`.github/workflows/packages.yml`) fails the pull request when the files changed but the version
   is already on nuget.org. It also packs the packages (version `0.0.0-ci.<run>`) and keeps them as a workflow artifact for
   trying them out locally.
2. After the merge, the workflow runs on `main`: for each package whose version is not on nuget.org yet it runs the tests, packs
   the package (plus symbols, `.snupkg`) and pushes it. nuget.org then validates and indexes it, which takes up to an hour
   before `dotnet restore` finds it.

A change of the shared package settings alone (`Directory.Build.props`, the icon) needs no new version; it ships with the next
one.

## One-time setup on nuget.org (trusted publishing)

The workflow logs in with [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing): GitHub's OIDC
token is exchanged for a short-lived API key, so no API key is stored anywhere.

1. On nuget.org, under the account (or organization) that owns the packages, open **Trusted Publishing** and add a policy:
   repository owner `dapplo`, repository `StripWolf-Server`, workflow file `packages.yml` (no environment).
2. In this repository's GitHub settings, add the Actions secret `NUGET_USER` with that nuget.org user name (the profile name,
   not the e-mail address).

The first push of a new package ID creates it on nuget.org under that account.
