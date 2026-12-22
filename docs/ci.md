# Continuous integration

Three workflows run on GitHub Actions:

| Workflow | File | Runs on | What it does |
| --- | --- | --- | --- |
| Build and test | `dotnet.yml` | every pull request that changes more than documentation, and every push to `main` | `dotnet build` and `dotnet test` in Release |
| Downloads and image | `release.yml` | every push to `main`, tag `v*`, by hand; pull requests only when they change the packaging | standalone downloads per platform (`build/package.sh`, smoke test), the Docker image for amd64 and arm64, the pre-release of `main`, the release of a tag |
| NuGet packages | `packages.yml` | changes of a package | tests, pack, publish new versions to nuget.org (`docs/packages.md`) |

## One compilation per platform

Native AOT compiles only on the operating system and architecture it targets, and a compilation takes minutes, so each
platform is compiled once. The Docker image is not compiled again: the `image` job takes the linux-x64 or linux-arm64 archive
of the `package` job and builds the Dockerfile's `prebuilt` stage from it (`APP_SOURCE=prebuilt`). The final image is the same
as with `docker build .`, which still compiles inside the SDK image (the default `build` stage), and it proves with
`--self-check` that PDFium and every library it needs load in the chiseled runtime image.

## When a platform fails on `main`

| Failed build | Docker image | Pre-release |
| --- | --- | --- |
| Linux | not published | not published |
| Windows | published | not published |
| macOS (also when GitHub had no runner for it) | published | published without that download; its notes name what is missing |

Re-running the failed macOS job adds its download to the pre-release. The release of a tag needs every platform.

## What a pull request checks

A pull request runs the minimum; the full work happens after the merge.

| A pull request that changes | Runs |
| --- | --- |
| code | "Build and test" on Linux, which includes the trim and AOT analyzers |
| a NuGet package | also "NuGet packages" (the version must be raised before the merge) |
| the packaging: `release.yml`, `build/`, `Dockerfile`, `.dockerignore`, `global.json`, `Directory.Build.props`, `Directory.Packages.props` | also the linux-x64 download with its smoke test, and the amd64 image |
| only `docs/` and `.md` files | nothing (`docs/stripwolf-api.md` runs "Build and test": a test compares it with the endpoints) |

No pull request builds for Windows, macOS or arm64. A break that only shows in the Native AOT compilation or on one platform
therefore appears on `main`, where the run fails and publishes less (next section). To try every platform on a branch before merging, start "Downloads and image" by hand
(Actions, Run workflow, pick the branch); it publishes nothing.

A newer push to a pull request cancels the older run of the same workflow; runs on `main` and tags always finish.
