# Dapplo.StripWolf.Server.Contracts

The JSON contracts of the [StripWolf Server](https://github.com/dapplo/StripWolf-Server) API (`/api/stripwolf/v1/...`):
request and response types, and `StripWolfJsonContext` and `KomgaJsonContext` (namespace `StripWolf.Server.Contracts.Json`), source-generated `JsonSerializerContext`s for them, so no
reflection is needed (Native AOT and trimming safe).

The API itself is documented in
[docs/stripwolf-api.md](https://github.com/dapplo/StripWolf-Server/blob/main/docs/stripwolf-api.md).

Versioning: the package version says which API version the types describe. A new field or endpoint is a minor version;
removing or renaming one is a major version. Unknown JSON properties are ignored when reading, so an older package still reads a
newer server's answers.
