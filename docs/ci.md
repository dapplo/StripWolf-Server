# Continuous integration

Three workflows run on GitHub Actions:

| Workflow | File | Runs on | What it does |
| --- | --- | --- | --- |
| Build and test | `dotnet.yml` | every pull request and push to `main` | `dotnet build` and `dotnet test` in Release |
| Downloads and image | `release.yml` | every pull request, push to `main`, tag `v*`, by hand | standalone downloads per platform (`build/package.sh`, smoke test), the Docker image for amd64 and arm64, the pre-release of `main`, the release of a tag |
| NuGet packages | `packages.yml` | changes of a package | tests, pack, publish new versions to nuget.org (`docs/packages.md`) |

## One compilation per platform

Native AOT compiles only on the operating system and architecture it targets, and a compilation takes minutes, so each
platform is compiled once. The Docker image is not compiled again: the `image` job takes the linux-x64 or linux-arm64 archive
of the `package` job and builds the Dockerfile's `prebuilt` stage from it (`APP_SOURCE=prebuilt`). The final image is the same
as with `docker build .`, which still compiles inside the SDK image (the default `build` stage), and it proves with
`--self-check` that PDFium and every library it needs load in the chiseled runtime image.

## How much a pull request builds

`build/ci-scope.sh` compares a pull request with its base branch and picks a scope:

| Scope | When | Builds |
| --- | --- | --- |
| `full` | push to `main`, tag, run by hand, or a pull request that changes `build/`, `.github/workflows/`, `Dockerfile`, `.dockerignore`, `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `sixlabors.lic`, a `.csproj`, the host `src/StripWolf.Server/` or the PDFium code `src/StripWolf.Server.Files/Pdf/` | all five downloads, both images |
| `default` | any other pull request that changes code | linux-x64 download and its amd64 image |
| `docs` | a pull request that changes only `docs/` and `.md` files | no downloads, no images (tests still run) |

The platforms a pull request leaves out still start, on a Linux runner for a few seconds, and succeed with every step skipped,
so their checks keep reporting under the same names. Everything that is published (`main`, tags) always builds every
platform, so a platform-only break shows up on the merge at the latest, before a pre-release or release is made of it. To try
every platform on a branch before merging, start "Downloads and image" by hand (Actions, Run workflow, pick the branch).

A newer push to a pull request cancels the older run of the same workflow; runs on `main` and tags always finish.
