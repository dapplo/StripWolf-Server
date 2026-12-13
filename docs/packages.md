# NuGet packages

The server and the StripWolf app ([dapplo/StripWolf](https://github.com/dapplo/StripWolf)) share code through NuGet packages
published from this repository to [nuget.org](https://www.nuget.org). nuget.org needs no account or token to install a
package, so anyone can clone and build either project.

Package IDs start with `Dapplo.`, the ID prefix reserved for the dapplo account on nuget.org (verified checkmark; nobody else can
publish under it). The assemblies and namespaces keep their names without the prefix (`StripWolf.Server.Contracts`).

| Package | Project | Tag | What it holds |
|---|---|---|---|
| `Dapplo.StripWolf.Server.Contracts` | `src/StripWolf.Server.Contracts` | `contracts-v<version>` | The wire DTOs of the StripWolf API (`/api/stripwolf/v1`, [stripwolf-api.md](stripwolf-api.md)) and their source-generated `JsonSerializerContext`s |
| `Dapplo.StripWolf.Formats` | `src/StripWolf.Formats` | `formats-v<version>` | The comic file formats: ComicInfo.xml ([comicinfo.md](comicinfo.md)) and ACBF ([acbf.md](acbf.md)) reading and writing, natural page order, image types and sizes from file headers |

The EPUB image check (is an EPUB a picture book, and which image is each page) is planned for a later `Dapplo.StripWolf.Formats`
version.

## Rules for a package project

- The package metadata (authors, license, the StripWolf wolf icon `build/package-icon.png`, which is the app's logo, and the repository link) is shared
  in `Directory.Build.props`; a package project only sets `IsPackable`, its `PackageId` and its description.
- No package or project references: the package must install into the AOT desktop app, the trimmed Android and iOS apps and the
  AOT server without pulling anything in. `ArchitectureTests` check the references.
- `IsAotCompatible` and `IsTrimmable` are on; a trim or AOT warning is a build error, like everywhere in this repository.
- Its own version, independent of the server's: the server's `v*` releases and the pre-release on every merge to `main` do not
  publish packages.
- Semantic versioning of the API the types describe: a new field, type or endpoint is a minor version; removing or renaming
  one, or changing a field's meaning, is a major version (and a breaking change of the StripWolf API, which needs a reason). A
  fix that changes no JSON is a patch version. Readers ignore unknown JSON properties, so an app on an older package keeps
  working against a newer server.
- For `Dapplo.StripWolf.Formats` the same rules apply to its public C# API. A change in what the parsers return for the same
  file (another page order, another ComicInfo value) is at least a minor version and named in the release notes, because the
  app and the server must agree on it (page numbers in read progress and thumbnails depend on the page order).
- The app only needs a newer package when it starts to use something new; Dependabot in the app offers the update.

## Releasing

1. Merge the change to `main`.
2. Tag the merge commit and push the tag, e.g. `git tag contracts-v1.0.0 && git push origin contracts-v1.0.0` (or create a release
   with that tag on GitHub).
3. The `NuGet packages` workflow (`.github/workflows/packages.yml`) runs the tests, packs the package with that version (plus
   symbols, `.snupkg`) and pushes it to nuget.org. A tag that does not end in a version like `1.2.0` or `1.2.0-beta.1` fails.

Pull requests that touch a package project only pack it (version `0.0.0-ci.<run>`), and the packages are kept as a workflow
artifact for trying them out locally.

## One-time setup on nuget.org (trusted publishing)

The workflow logs in with [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing): GitHub's OIDC
token is exchanged for a short-lived API key, so no API key is stored anywhere.

1. On nuget.org, under the account (or organization) that owns the packages, open **Trusted Publishing** and add a policy:
   repository owner `dapplo`, repository `StripWolf-Server`, workflow file `packages.yml` (no environment).
2. In this repository's GitHub settings, add the Actions secret `NUGET_USER` with that nuget.org user name (the profile name,
   not the e-mail address).

The first push of a new package ID creates it on nuget.org under that account.
