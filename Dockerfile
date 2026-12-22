# syntax=mirror.gcr.io/docker/dockerfile:1

# Where the compiled server comes from:
#   build     (default, `docker build .`) compiles it here with Native AOT. Native AOT compiles for the architecture it
#             runs on, so build each platform on a machine of its own architecture instead of cross-publishing.
#   prebuilt  takes the unpacked standalone download of build/package.sh from the folder prebuilt/ of the context. CI uses
#             it (.github/workflows/release.yml), so the image and the Linux download share one compilation.
# The final image is the same either way and proves with --self-check that it works.
ARG APP_SOURCE=build

# The "aot" SDK image brings clang and the other native build tools.
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute-aot AS build
WORKDIR /src

# Restore first so the package layer stays cached as long as no project file changes
COPY global.json Directory.Build.props Directory.Packages.props sixlabors.lic ./
COPY src/StripWolf.Formats/StripWolf.Formats.csproj src/StripWolf.Formats/
COPY src/StripWolf.Archives/StripWolf.Archives.csproj src/StripWolf.Archives/
COPY src/StripWolf.Barcodes/StripWolf.Barcodes.csproj src/StripWolf.Barcodes/
COPY src/StripWolf.Catalogues/StripWolf.Catalogues.csproj src/StripWolf.Catalogues/
COPY src/StripWolf.Helpers/StripWolf.Helpers.csproj src/StripWolf.Helpers/
COPY src/StripWolf.Ocr/StripWolf.Ocr.csproj src/StripWolf.Ocr/
COPY src/StripWolf.Server.Domain/StripWolf.Server.Domain.csproj src/StripWolf.Server.Domain/
COPY src/StripWolf.Server.Application/StripWolf.Server.Application.csproj src/StripWolf.Server.Application/
COPY src/StripWolf.Server.Contracts/StripWolf.Server.Contracts.csproj src/StripWolf.Server.Contracts/
COPY src/StripWolf.Server.Contracts.Admin/StripWolf.Server.Contracts.Admin.csproj src/StripWolf.Server.Contracts.Admin/
COPY src/StripWolf.Server.Persistence/StripWolf.Server.Persistence.csproj src/StripWolf.Server.Persistence/
COPY src/StripWolf.Server.Files/StripWolf.Server.Files.csproj src/StripWolf.Server.Files/
COPY src/StripWolf.Server.Imaging/StripWolf.Server.Imaging.csproj src/StripWolf.Server.Imaging/
COPY src/StripWolf.Server.Ocr/StripWolf.Server.Ocr.csproj src/StripWolf.Server.Ocr/
COPY src/StripWolf.Server.Catalogues/StripWolf.Server.Catalogues.csproj src/StripWolf.Server.Catalogues/
COPY src/StripWolf.Server.Releases/StripWolf.Server.Releases.csproj src/StripWolf.Server.Releases/
COPY src/StripWolf.Server.Remotes/StripWolf.Server.Remotes.csproj src/StripWolf.Server.Remotes/
COPY src/StripWolf.Server.Web/StripWolf.Server.Web.csproj src/StripWolf.Server.Web/
COPY src/StripWolf.Server.KomgaApi/StripWolf.Server.KomgaApi.csproj src/StripWolf.Server.KomgaApi/
COPY src/StripWolf.Server.StripWolfApi/StripWolf.Server.StripWolfApi.csproj src/StripWolf.Server.StripWolfApi/
COPY src/StripWolf.Server.Client/StripWolf.Server.Client.csproj src/StripWolf.Server.Client/
COPY src/StripWolf.Server.ServiceDefaults/StripWolf.Server.ServiceDefaults.csproj src/StripWolf.Server.ServiceDefaults/
COPY src/StripWolf.Server/StripWolf.Server.csproj src/StripWolf.Server/
RUN dotnet restore src/StripWolf.Server/StripWolf.Server.csproj -r linux-$(dotnet --info | sed -n 's/^ *Architecture: *//p' | head -1)

COPY src/ src/
# Shown on the about page and in the log; declared after the restore so they don't invalidate its cache.
# Not named VERSION: build args are environment variables, and MSBuild would take that as $(Version).
ARG APP_VERSION=dev
ARG APP_REVISION=
ARG APP_BUILD_DATE=
RUN dotnet publish src/StripWolf.Server/StripWolf.Server.csproj --no-restore -c Release -o /app \
    -r linux-$(dotnet --info | sed -n 's/^ *Architecture: *//p' | head -1) \
    -p:InformationalVersion=$APP_VERSION -p:SourceRevisionId=$APP_REVISION -p:BuildDate=$APP_BUILD_DATE
# The final image has no shell; create the folders here so they can be copied with the right owner
RUN mkdir /data /comics /library

# The standalone download (build/package.sh) holds exactly the published server plus its README, LICENSE and notices
FROM mcr.microsoft.com/dotnet/runtime-deps:11.0-resolute AS prebuilt
COPY prebuilt/ /app/
RUN rm -f /app/README.md /app/LICENSE /app/THIRD-PARTY-NOTICES.md && test -x /app/StripWolf.Server && mkdir /data /comics /library

FROM ${APP_SOURCE} AS app

# Chiseled runtime-deps: no .NET runtime (the app is a native binary), no shell, no package manager,
# runs as the non-root user "app" (uid 1654).
FROM mcr.microsoft.com/dotnet/runtime-deps:11.0-resolute-chiseled
WORKDIR /app
COPY --from=app /app ./
COPY LICENSE THIRD-PARTY-NOTICES.md ./
# The time zone database, which the chiseled image leaves out (about 1.3 MB): with it the TZ variable gives the server its local
# time, the clock of the identification time slot (StripWolf:IdentificationSlot); without it every zone is UTC
COPY --from=mcr.microsoft.com/dotnet/runtime-deps:11.0-resolute /usr/share/zoneinfo /usr/share/zoneinfo
# Owned by the app user, so a new named volume starts writable (a bind mount still needs chown 1654)
COPY --from=app --chown=1654:1654 /data /data
COPY --from=app /comics /comics
# The writable library (uploads): owned by the app user like /data; /comics stays root-owned (mount it read-only)
COPY --from=app --chown=1654:1654 /library /library

# DOTNET_RUNNING_IN_CONTAINER: the base image sets it already; the update check reads it to tell admins to update the image
# instead of offering the self-update of the standalone downloads (docs/install.md, "Updating the Docker image")
ENV ASPNETCORE_HTTP_PORTS=25600 \
    DOTNET_RUNNING_IN_CONTAINER=true \
    StripWolf__DataPath=/data
# Proves in the final image (no shell: exec form) that PDFium and every shared library it needs load and render a page;
# the build fails otherwise. Leaves nothing behind.
RUN ["/app/StripWolf.Server", "--self-check"]
VOLUME /data /library
EXPOSE 25600
ENTRYPOINT ["/app/StripWolf.Server"]
