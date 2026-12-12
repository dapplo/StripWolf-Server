# StripWolf Server

Self-hosted comic server: a Komga-compatible replacement for the [StripWolf](https://github.com/dapplo/StripWolf) client, plus a browser reader. Runs as a small Docker image (Native AOT) on a NAS. Read `docs/architecture.md` before changing anything.

- All code, comments, docs and CI are in English.
- .NET 11. The server is published with **Native AOT**: no reflection-based serialization, no EF Core, no MVC controllers, no runtime code generation. JSON goes through source-generated `JsonSerializerContext`s; endpoints are Minimal APIs. A trim/AOT warning is a build error (`TreatWarningsAsErrors`), never suppress one without a comment that proves it is safe.
- Storage is SQLite through plain `Microsoft.Data.Sqlite` with hand-written SQL in `StripWolf.Server.Persistence`. Always use parameters, never string-concatenate values into SQL. Until the first release the schema is the single migration `M0001Initial`, changed in place (nothing is deployed yet); from the first release on, schema changes are new numbered migrations again, never edits of an applied one.
- The Komga-compatible API (`/api/v1/...`) must keep Komga's exact JSON field names, paging shape and status codes; `docs/komga-compatibility.md` tracks what is implemented and lists the deliberate additions (new fields only after Komga's). ComicInfo.xml handling is documented element by element in `docs/comicinfo.md`. StripWolf-only endpoints live under `/api/stripwolf/v1/...`.
- Dependencies point inwards: `Contracts` and `Core` depend on nothing of ours, `Data` on `Contracts`, the `Client` only on `Contracts`, and `StripWolf.Server` (the host) wires them together.
- Security first: every endpoint requires authentication unless listed as public in `docs/architecture.md`; library paths and archive entry names are untrusted input (path traversal, zip bombs, huge images); secrets (passwords, API keys) are stored hashed only.
- Keep resource usage low: stream files instead of buffering, bound every cache, limit concurrent image work.
- Run `dotnet build -c Release` and `dotnet test -c Release` before committing; both must be clean. The Aspire app host needs the Aspire CLI (`dotnet tool install -g Aspire.Cli --version 17.0.1`).
- Package versions live in `Directory.Packages.props` (central package management).
