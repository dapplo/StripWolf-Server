# Developer guide

Where to make a change, and what else has to change with it. The design behind it is in [architecture.md](architecture.md); how each
feature works is in its own document (the list is in the [README](../README.md#documentation)).

- [The code in one picture](#the-code-in-one-picture)
- [How a request and a scan run](#how-a-request-and-a-scan-run)
- [Where is it](#where-is-it)
- [Steps for common changes](#steps-for-common-changes)
- [Rules the build and the tests check](#rules-the-build-and-the-tests-check)
- [Comments and documents](#comments-and-documents)

## The code in one picture

```
 browser client (Client)      StripWolf app           Komga clients
            \                      |                        |
             +---- StripWolfApi ---+                    KomgaApi         endpoints: read the request, call a use case, map the answer
                         \                                  /
                          +------------- Web --------------+             sign-in, errors, page and file responses, events
                                         |
                                    Application                          use cases, background tasks, and the ports (interfaces)
                                         |
                                      Domain                             books, series, libraries, users and their rules
                                         ^
      Persistence   Files   Imaging   Ocr   Catalogues   Remotes   Releases     adapters: implement the ports of Application
```

`StripWolf.Server` is the host: `Composition.cs` is the only place that connects ports with adapters. The projects without `Server` in
their name (`Formats`, `Archives`, `Barcodes`, `Catalogues`, `Ocr`, `Helpers`) and `StripWolf.Server.Contracts` are NuGet packages
that the StripWolf app uses too ([packages.md](packages.md)).

Documents and comments shorten paths: `Files/Pdf/PdfService.cs` is `src/StripWolf.Server.Files/Pdf/PdfService.cs`, and a path
without a project, such as `Covers/CoverService.cs`, is in `src/StripWolf.Server.Application/`, where the use cases are.

## How a request and a scan run

**A request**, for example "give me this series":

1. `StripWolfApi/SeriesEndpoints.cs` maps the route. The authentication handler and the policies in `Web/Security/` have run already.
2. The endpoint asks a repository port (`Application/Persistence/ISeriesRepository.cs`) for plain reads, or a use case in
   `Application/` when there is something to decide. It passes `user.Access`, so a series the user may not see is not found.
3. `Persistence/Repositories/SeriesRepository.cs` runs the SQL and returns a domain type.
4. `StripWolfApi/ContractMapper.cs` turns it into a DTO of `Contracts`; `KomgaApi/Endpoints/KomgaMapper.cs` does the same for Komga's.

**A scan**:

1. Something puts a `ScanLibraryTask` or `ScanChangesTask` in `Scanning/TaskQueue.cs`: the scan button, `Scheduler`, or `LibraryWatcher`.
2. `Scanning/TaskWorker.cs` takes the task and calls `LibraryScanner`.
3. `LibraryScanner` lists the files (`ScanWalks`) and compares them with the database (`LibraryComparer`, `ScanRepository.ScanSeriesAsync`).
4. `AnalysisRunner` takes the books several at a time, and `BookProcessor` handles each new or changed book: hash, analysis, ComicInfo and cover.
5. `LibraryScanner` lets `UnfinishedWork` queue what follows (conversions, barcodes, OCR, lookups), and each of those runs as its own task.

Users see the result without a reload: every write adds to the change log, and `Web/Events/EventHub.cs` sends the events.

## Where is it

| To change | Look in | Read |
|---|---|---|
| Creating, changing and deleting a library | `Application/Libraries/LibraryAdministration.cs` | [stripwolf-api.md](stripwolf-api.md) |
| How files become series and books | `Application/Scanning/` (classes below), `Persistence/Repositories/ScanRepository.cs` | [architecture.md](architecture.md#scanning) |
| What the folders of a library stand for | `Domain/Libraries/FolderRules.cs`, `FolderTitles.cs`, `Application/Libraries/FolderStructure.cs`, `Client/Pages/Admin/LibraryFolders.razor` | [folder-structure.md](folder-structure.md) |
| Moving the files of a library into a folder structure | `Domain/Libraries/FolderPlanner.cs`, `Application/Libraries/FolderArrangement.cs`, `Persistence/Repositories/FolderArrangementRepository.cs`, `Client/Pages/Admin/LibraryArrange.razor` | [folder-structure.md](folder-structure.md) |
| Titles and numbers from file names | `Domain/Naming/` | [file-names.md](file-names.md) |
| ComicInfo.xml and ACBF | `StripWolf.Formats` | [comicinfo.md](comicinfo.md), [acbf.md](acbf.md) |
| Opening archives, PDFs and EPUBs | `StripWolf.Archives`, `Files/Archives/`, `Files/Pdf/`, `Files/Analysis/` | [architecture.md](architecture.md#pdf-and-epub) |
| Conversion to CBZ and smaller copies | `Application/Conversion/` | [architecture.md](architecture.md#smaller-copies) |
| Covers | `Application/Covers/`, `Imaging/ImageService.cs` | [architecture.md](architecture.md#covers) |
| Barcode search | `Application/Barcodes/`, `StripWolf.Barcodes`, `StripWolf.Helpers` | [architecture.md](architecture.md#barcodes) |
| Text recognition | `Application/Ocr/`, `StripWolf.Ocr`, `StripWolf.Formats/Identifiers/` | [ocr.md](ocr.md) |
| Online catalogues | `Application/IsbnLookup/`, `StripWolf.Catalogues` | [isbn-lookup.md](isbn-lookup.md) |
| Import folders | `Application/Imports/` | [imports.md](imports.md) |
| Uploads | `Application/Uploads/`, `StripWolfApi/UploadEndpoints.cs` | [architecture.md](architecture.md#uploads-and-the-scanner) |
| Copying from other servers | `Application/RemoteSync/`, `StripWolf.Server.Remotes` | [remote-sync.md](remote-sync.md) |
| Search conditions | `Web/Search/` (JSON to conditions), `Persistence/Sql/ConditionSql.cs` (conditions to SQL) | [book-search.md](book-search.md) |
| Who may see what | `Persistence/Sql/AccessSql.cs`, `Domain/Users/` | [data-layer.md](data-layer.md) |
| The setup wizards of a new server and of a library | `Client/Pages/Admin/Setup.razor`, `Client/Pages/Admin/SetupLibrary.razor`, `Client/Components/Setup/`, `Application/Configuration/FirstSetup.cs` | [architecture.md](architecture.md#client-browser) |
| Sign-in, API keys, roles | `Application/Security/`, `Web/Security/` | [api-auth.md](api-auth.md) |
| The database | `Persistence/Migrations/`, `Persistence/Repositories/` | [data-layer.md](data-layer.md) |
| Pages of the browser | `Client/Pages/`, `Client/Components/`, texts in `Client/Services/Text.cs` | [client.md](client.md) |
| The reader in the browser | `Client/Pages/Reader.razor`, `Client/wwwroot/js/reader.js`, `Client/Logic/ReaderLogic.cs` | [client.md](client.md) |
| Builds, image, downloads | `.github/workflows/`, `build/`, `Dockerfile` | [ci.md](ci.md) |

In `Application/Conversion/`, each part of a conversion to CBZ has its class:

| Question | Class |
|---|---|
| Which books can be converted, or made smaller | `ConvertibleBooks` |
| Does the library store the CBZ, and why not | `ConversionTargets` |
| What is converted after a scan, without anybody asking | `LibraryConversions` |
| Someone asks for a conversion, or its state | `ConversionService` |
| What waits, runs and failed, and in which order | `ConversionQueue` (its jobs: `QueuedConversion`) |
| The loop in the background, pauses for a full disk, the history | `ConversionWorker`, `ConversionSpace` |
| One conversion from start to end | `ConversionRunner` |
| What is in the CBZ: pages, ComicInfo.xml, panels | `CbzWriter`, and `ConvertedPages` for the names of the pages |
| The CBZs in the write folder: names, storing, cleaning up | `StoredCbzs` |
| What the admin sees | `ConversionOverviews` |
| Making oversized books smaller | `SmallerCopyService`, `SmallerCopyTrials` |
| Replacing the originals by their CBZs | `OriginalsService`, `OriginalReplacement` |
| Moving books from the write folder into the root | `WriteFolderMoves` (in `Application/Uploads/`) |

In `Application/Scanning/`, each part of a scan has its class:

| Question | Class |
|---|---|
| What waits and runs, and what starts at a time or after a restart | `TaskQueue`, `TaskWorker`, `Scheduler`, `UnfinishedWork` |
| Which folders changed | `LibraryWatcher`, `WatchFilter`, `ChangeSettler`, `ChangeScopes` |
| One scan from start to end, of a library or its changed folders; the trash | `LibraryScanner` |
| Which files are there, in the root and the write folder | `ScanWalks`, `LibraryFolders` |
| Is a file a book of the library, and what do its name and folder say | `ScannedFiles` |
| What is new, changed, moved or gone | `LibraryComparer`, `JoinRenames` |
| One series or one file without a walk: uploads, books moved to another series | `SeriesScanner`, `BookPlaces` |
| The original is gone and its converted file takes its place | `CopyPlacer` |
| Reading books: several at a time, one book | `AnalysisRunner`, `BookProcessor` |
| Analyzing without a scan, "Check again" | `LibraryAnalyzer`, `FileRechecks` |
| Series details and collections from ComicInfo.xml, "Refresh metadata" | `MetadataRefresher`, `ComicInfoMapping` |
| Image files beside the books as covers | `LibraryArtwork`, `LocalArtwork` |
| Checksums of the files | `LibraryHasher` |
| Progress on the screen, and the scan history | `ScanProgress`, `ScanRuns` |

In `Application/Imports/`, each part of the import folders has its class:

| Question | Class |
|---|---|
| The import folder of a library, and why it cannot be used | `ImportFolders` |
| The loop in the background: walks the folders, takes the files one by one | `ImportWorker` |
| Which files of the folder count, paths, moving a file aside | `ImportFiles` |
| What is this file, and is the server sure where it goes | `ImportChecker`, `BookIdentifier` (the clues) |
| The library has the book already: is this file better | `ImportDuplicates` |
| Into the library | `ImportPlacer`, `PlacedComicInfo` (what is filled in) |
| Out of the library again | `ImportUndo` |
| An admin places, sets aside, deletes or checks again | `ImportService` |
| The CBZ a file is converted to before it is placed | `ImportWorkFiles` |
| No comics, kept originals, empty folders | `ImportCleaner` |
| Keeping the background work and an admin apart | `ImportTurns` |
| Books picked on a remote server | `RemoteImportService` |

In `StripWolfApi`, the endpoints are in the file named after their subject. Less obvious ones: `CatalogueEndpoints` (ISBN lookup and
"Fetch details"), `BarcodeAndOcrEndpoints` (what the searches found in a book), and for the app `SyncEndpoints`,
`ReadProgressEndpoints` (many books at once) and `ThumbnailBatchEndpoints` (many covers in one answer).

## Steps for common changes

### An endpoint

1. A decision goes into a use case in `Application`; the endpoint only reads the request and maps the answer.
2. Add the DTO to `Contracts` when an app or a reader needs it, or to `Contracts.Admin` when only administrators do. Register it in
   the JSON context of that project (`Json/ContractsJsonContexts.cs` or `AdminJsonContext.cs`). `Contracts` is a package: raise its version.
3. Map the route in `StripWolfApi`, below `Api.AdminPrefix` for administration. A new endpoint class is called from `Api.cs`.
4. Describe it in [stripwolf-api.md](stripwolf-api.md) (`ApiDocumentationTests` fails otherwise).
5. For the browser, add a method to `Client/Services/ApiClient.cs`.

The Komga API gets an endpoint only when Komga has it and it is for reading, with exactly Komga's fields; administration and editing
are only in the StripWolf API. It needs its twin in the StripWolf API, and
[komga-compatibility.md](komga-compatibility.md) says what is implemented.

### A library option

`matchIsbnByTitle` is a small example to follow: search for `MatchIsbnByTitle` and `match_isbn_by_title`.

1. `Domain/Libraries/Libraries.cs`: `Library`, `LibraryCreation` and `LibraryUpdate`.
2. The column, see [a column or table](#a-column-or-table), and `Persistence/Repositories/LibraryRepository.cs` (create, update and read).
3. `Contracts.Admin/LibraryAdminDtos.cs`: the same three types. In `StripWolfApi/ContractMapper.cs`, exclude it from `ToClientDto`
   when only administrators should see it.
4. `Application/Libraries/LibraryAdministration.cs`: check its value, and queue the task when switching it on means work for the books
   already there (`QueueNewSearches`). An option Komga has too also needs `KomgaApi/Dtos/LibraryDtos.cs`, so that Komga clients see it.
5. The use case that reads the option.
6. `Client/Components/LibraryEditor.razor`, with [its label and hint](#a-text-in-the-browser).
7. [stripwolf-api.md](stripwolf-api.md) and the document of the feature. For an option of Komga, also
   [komga-compatibility.md](komga-compatibility.md), "Library options".

### A server setting

1. `Application/Configuration/StripWolfOptions.cs`: the property with its default.
2. `Application/Configuration/ServerSettingDefinitions.cs`, when admins may change it in the browser: its group, whether it applies at
   once or after a restart, its range and why (`Why`). Leave it out when it guards security or is needed before the database opens
   ([Settings in the browser](architecture.md#settings-in-the-browser)).
3. `Client/Services/Text.cs`: `SettingLabel`, and `SettingHint`, `SettingWhy` or `SettingOff` where they apply, with their texts.
   A new group also needs a tab in `Client/Logic/SettingsTabs.cs`.
4. The table in [architecture.md](architecture.md#configuration), or the document of the feature that has its own settings table.

### A background task

1. `Application/Scanning/TaskQueue.cs`: a record derived from `ServerTask`. Its `Key` keeps the same work from being queued twice; its
   other properties decide when it runs (`LowPriority`, `Lowest`, `Immediate`).
2. `Application/Scanning/TaskWorker.cs`: the case that calls the use case.
3. Whoever queues it: `UnfinishedWork` after a scan, `Scheduler` at a time, or an endpoint.
4. When it must go on after a restart: `UnfinishedWork.Passes` with a `HasWorkAsync` that only looks (work the database shows), or
   `PendingTasks` (a task a person asked for, which nothing in the database shows).
5. `Client/Services/Text.cs`: `TaskType` and `TaskHint`, with their texts. `Client/Logic/BackgroundWorkView.cs` when it reports progress.

A name says when a method also changes something: `ReadAndStoreCrcsAsync`, `CheckAndApply`, `GetOrPairAsync`. Methods named `Get`, `Has` or
`Is` should only answer.

A long task gives way to more important ones (`TaskQueue.GiveWay`) and stops for readers and pauses, see
[Readers before background work](architecture.md#readers-before-background-work).

### A column or table

Until the first release, the schema is the one migration `Persistence/Migrations/M0001Initial.cs`, changed in place. Databases of
pre-releases exist, so every change is made in two ways:

- **A column**: in the `CREATE TABLE`, and in `PatchPreRelease` with `HasColumn` and `ALTER TABLE`.
- **A table**: a constant with `CREATE TABLE IF NOT EXISTS`, used by the migration and run by `MigrationRunner` at every start.

Then add the port in `Application/Persistence/`, the repository, its registration in `Composition.cs`, and
[data-layer.md](data-layer.md). From the first release on, a change is a new numbered migration instead.

### A role

1. `Domain/Users/Users.cs` (`UserRoles`) and `Contracts/Komga/UserDtos.cs`.
2. `KomgaApi/Endpoints/KomgaRoles.cs`, so that a role Komga does not know stays out of the Komga API.
3. The check: a policy (named in `Policies`, registered in `Composition.cs`), or in the use case.
4. `Client/Logic/Capabilities.cs`, `Client/Services/Session.cs` and `Client/Components/UserEditor.razor`, with its text.
5. [api-auth.md](api-auth.md).

### A text in the browser

Add the key to `Client/Resources/Strings.resx` (English), `Strings.de.resx` and `Strings.nl.resx`, and a member to
`Client/Services/Text.cs`. `LocalizationTests` compares the three files.

### An outside service or library

Declare what the use case needs as an interface in `Application`, implement it in an adapter project, and register it in
`Composition.cs`. A new project also goes into `ArchitectureTests`, into the solution and into the project table of
[architecture.md](architecture.md#projects). When the app needs the logic without a server, it belongs in a package.

## Rules the build and the tests check

| Rule | Checked by |
|---|---|
| Which project may use which | `ArchitectureTests` |
| No warning, no unused `using`, no broken `<see cref>` | the build (warnings are errors) |
| Nothing that Native AOT cannot compile (reflection, run-time code) | the build, for the server's projects |
| Komga's JSON stays Komga's | `KomgaJsonShapeTests`, `KomgaApiTests` |
| Every StripWolf endpoint is documented, every Komga endpoint mirrored | `ApiDocumentationTests` |
| English, German and Dutch texts have the same keys | `LocalizationTests` |
| Every background task has a name in the browser | `ScanProgressViewTests` |
| A changed package has a new version | the workflow `packages.yml` |

Before a pull request, run `dotnet build -c Release` and `dotnet test -c Release`. The browser tests are in
[tests/e2e](../tests/e2e/README.md); CI does not run them.

## Comments and documents

- A summary says what a member is for and what its name does not show: what it changes, when it returns null, why it is done this way.
- A method called `Get`, `Has`, `Is`, `Read` or `Check` should change nothing. When it stores something, let the name say so.
- Keep a summary directly above its member, also when you insert another member before it.
- Write the reason or the measurement, not who asked for it or when.
- Refer to a section by its heading: `docs/ocr.md, "When it runs"`.
- What a reader sees goes into [user-guide.md](user-guide.md) and [features.md](features.md), what an administrator sees into
  [features.md](features.md), how it works into the document of the feature.
