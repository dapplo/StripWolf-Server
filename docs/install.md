# Install without Docker

The Docker image ([README](../README.md#docker), [features.md](features.md#running-it)) is the recommended way to run StripWolf
Server on a NAS or an always-on server. For a quick tour, a review, or a computer without a container host there is a
**standalone download** per platform: the same Native AOT server as in the image, as a plain executable. Nothing else has to be
installed (no .NET runtime, no Docker).

- [Downloads](#downloads) · [Quick start](#quick-start) · [First run: the admin account](#first-run-the-admin-account)
- [Data folder](#data-folder) · [Listening address and hostname](#listening-address-and-hostname) ·
  [Connecting the StripWolf app](#connecting-the-stripwolf-app) · [Settings](#settings)
- [Running as a service](#running-as-a-service) · [Updating](#updating) · [Development with Aspire](#development-with-aspire)

## Downloads

Every [GitHub release](https://github.com/dapplo/StripWolf-Server/releases) has one archive per platform, plus a `.sha256`
checksum file for each:

| Platform | File |
|---|---|
| Windows x64 | `stripwolf-server-<version>-win-x64.zip` |
| macOS Apple silicon | `stripwolf-server-<version>-osx-arm64.tar.gz` |
| macOS Intel | `stripwolf-server-<version>-osx-x64.tar.gz` |
| Linux x64 | `stripwolf-server-<version>-linux-x64.tar.gz` |
| Linux arm64 (Raspberry Pi 4/5 with a 64-bit OS, arm64 NAS) | `stripwolf-server-<version>-linux-arm64.tar.gz` |

Every merge to `main` is published as a **pre-release** with the same files, versioned as the next release plus the number of
commits (`0.2.0-ci.137`; [`build/version.sh`](../build/version.sh)); the newest 10 are kept. Stable releases come from tags
(`v1.2.0`; a suffix such as `v1.2.0-beta.1` makes a hand-made pre-release). Builds of pull requests are only on the "Standalone
downloads" workflow run page (Actions tab, "Artifacts"; signed in to GitHub). All of it is built by
[`.github/workflows/release.yml`](../.github/workflows/release.yml).

Each archive unpacks into one folder (the Linux x64 one: about 31 MB packed, 63 MB unpacked):

| File | What |
|---|---|
| `StripWolf.Server` (`StripWolf.Server.exe` on Windows) | The server: one native executable (about 38 MB) |
| `libpdfium.so` / `pdfium.dll` / `libpdfium.dylib` | PDFium, renders PDF pages ([pdfium-binaries](https://github.com/bblanchon/pdfium-binaries)) |
| `libe_sqlite3.so` / `e_sqlite3.dll` / `libe_sqlite3.dylib` | SQLite |
| `wwwroot/`, `StripWolf.Server.staticwebassets.endpoints.json` | The browser client (Blazor WebAssembly) and its file list |
| `appsettings.json` | Settings, with commented examples |
| `README.md`, `LICENSE`, `THIRD-PARTY-NOTICES.md` | Short quick start, GPL-3.0, licenses of the bundled libraries |

Keep the files together: the server finds the libraries and the client next to its executable, whatever the working directory.

## Quick start

### Windows

1. Unpack the zip (for example to `C:\StripWolf`; not under `C:\Program Files`, see [Data folder](#data-folder)).
2. Double-click `StripWolf.Server.exe`, or run it in a terminal. The binary is not code-signed, so **SmartScreen** may show
   "Windows protected your PC": click "More info", then "Run anyway".
3. When Windows Firewall asks, allow access on **private networks** if phones or tablets should connect.
4. Open <http://localhost:25600>. The console window is the server: press Ctrl+C in it to stop the server. That is safe at any
   time: interrupted scans, analyses, conversions and lookups continue after the next start. Closing the window works too, but
   Windows gives a program only a few seconds then, so scans you started by hand may not be resumed.

### macOS

The binary is neither signed nor notarized, so **Gatekeeper** refuses to start it ("cannot be opened because the developer cannot
be verified"). Remove the quarantine flag the browser put on the download, then start it in Terminal:

```bash
tar -xzf stripwolf-server-*-osx-arm64.tar.gz      # Finder's double-click unpacks it too
cd stripwolf-server-*-osx-arm64
xattr -dr com.apple.quarantine .                  # once: this folder and every file in it
./StripWolf.Server
```

When macOS asks whether `StripWolf.Server` may accept incoming network connections, allow it for phones and tablets. Then open
<http://localhost:25600>.

### Linux

```bash
tar -xzf stripwolf-server-*-linux-x64.tar.gz
cd stripwolf-server-*-linux-x64
./StripWolf.Server
```

Needs glibc 2.35 or newer (Ubuntu 22.04, Debian 12, Fedora 36 or later; not Alpine/musl: use the Docker image there) and
OpenSSL 3 or 1.1 (installed on practically every desktop and server distribution). Then open <http://localhost:25600>.

`./StripWolf.Server --self-check` proves that PDF rendering works on the machine (it renders a built-in page and exits; it works on
every platform).

## First run: the admin account

A new server has no user. Like Komga, the **first visitor of the web page creates the admin account** ("claim"): open
<http://localhost:25600> right after the first start and choose the admin's email and password. Until then anyone who reaches the
server could claim it, which is why it is best done at once, or before the server is reachable from other devices.

Alternatively, create the admin from the start (only used while the database has no user):

```bash
StripWolf__AdminEmail=me@example.org StripWolf__AdminPassword='a long password' ./StripWolf.Server
```

(PowerShell: `$env:StripWolf__AdminEmail="me@example.org"; $env:StripWolf__AdminPassword="a long password"; .\StripWolf.Server.exe`.)
Then add a library under Administration (a name and the folder with your comics). Further users, rights and API keys are on
the administration pages; see [features.md](features.md).

## Data folder

Everything the server stores is in **one data folder**: the SQLite database `stripwolf.db`, `thumbnails/`, `cache/` (rendered PDF
pages, CBZ conversions), `uploads/` (uploads in progress) and `secret.key` (signs sessions and API keys). Your comic folders are
only read, unless you make a library writable. An import folder (`docs/imports.md`) is a folder of your own, outside your
libraries and the data folder; in Docker mount it read-write, for example `-v /volume1/comics-import:/import`, and pick
`/import` (or a subfolder per library) on the Import page.

| | |
|---|---|
| Default | `data/` **next to the executable** (a "portable" install: everything stays in the unpacked folder, delete the folder and nothing is left behind) |
| Change it | `--StripWolf:DataPath=/path/to/data`, the environment variable `StripWolf__DataPath`, or `"DataPath"` in `appsettings.json`; a relative path is relative to the executable's folder |
| Back up | the server backs up `stripwolf.db` with `secret.key` itself, every 6 hours into `backups/` (docs/backup.md); point `StripWolf__Backup__Path` at a folder on another disk. A missing or damaged database at start opens a recovery page instead of an empty server |

The folder must be writable by the user running the server: on Windows, unpack it somewhere you own (not `C:\Program Files`), or
point `DataPath` to a writable folder such as `%LOCALAPPDATA%\StripWolf`. The startup log names the data folder in use.

## Listening address and hostname

By default the server listens on **port 25600 on every network interface** (IPv4 and IPv6), as the Docker image and Komga do: it
is reachable as `http://localhost:25600` on the computer itself and as `http://<computer name or IP>:25600` from phones, tablets
and other computers on the network. That is what the StripWolf app needs.

Every page and API call needs a signed-in user, except the health check, the sign-in page and its files, the first-run claim and
redeeming a pairing code (all rate limited where it matters; see [architecture.md](architecture.md#identity-and-access)). Still:

- The server speaks **plain HTTP** by default: passwords and API keys cross the network unencrypted (the sign-in page says so when
  it is not opened over HTTPS or localhost). Keep it inside your home network or a VPN (Tailscale, WireGuard), and do **not**
  forward the port on your router. For access from the internet put a reverse proxy with HTTPS in front (and set
  `StripWolf__ForwardedHeaders__Enabled=true`), or give the server a certificate of its own (see [HTTPS](#https)).
- The operating system's **firewall** decides who reaches port 25600: Windows and macOS ask on the first start; on Linux, e.g.
  `sudo ufw allow from 192.168.1.0/24 to any port 25600 proto tcp`.

Change the address with any of:

| How | Example |
|---|---|
| Command line | `./StripWolf.Server --urls http://localhost:25600` (this computer only) |
| | `./StripWolf.Server --urls "http://*:8080"` (another port, every interface) |
| | `./StripWolf.Server --urls http://192.168.1.20:25600` (one network address) |
| Environment | `ASPNETCORE_URLS=http://localhost:25600`, or `ASPNETCORE_HTTP_PORTS=8080` (every interface) |
| `appsettings.json` | `"Urls": "http://localhost:25600"` (beats `ASPNETCORE_URLS`; `--urls` beats both) |

Only when none of these is set does the default `http://*:25600` apply.

### HTTPS

The browser client works over plain HTTP on any address (`http://nas:25600`, `http://192.168.1.10:25600`), and so does the
StripWolf app. To encrypt the connection without a reverse proxy, give the server a certificate (PEM or PFX) through Kestrel's
endpoint settings. Name every address you want, the HTTP one included, because a configured endpoint replaces the default:

```sh
StripWolf__DataPath=... \
Kestrel__Endpoints__Http__Url="http://*:25600" \
Kestrel__Endpoints__Https__Url="https://*:25643" \
Kestrel__Endpoints__Https__Certificate__Path=/certs/comics.crt \
Kestrel__Endpoints__Https__Certificate__KeyPath=/certs/comics.key \
./StripWolf.Server
```

or in `appsettings.json`:

```json
"Kestrel": {
  "Endpoints": {
    "Http":  { "Url": "http://*:25600" },
    "Https": { "Url": "https://*:25643", "Certificate": { "Path": "comics.pfx", "Password": "..." } }
  }
}
```

Use a certificate that your devices trust, e.g. from Let's Encrypt for a domain of yours, or `tailscale cert` for the machine's
`*.ts.net` name. A self-signed certificate makes browsers warn, and apps usually refuse it.

## Connecting the StripWolf app

Pairing ("Connect the StripWolf app" on your account page) shows a QR code and a short code. The address in it is, in this order:
what you type in the "Server address" field, else `StripWolf:PublicUrl`, else **the address your browser used**. So:

- Open the server in the browser **by the name or address the phone will use**, e.g. <http://my-pc:25600> or
  <http://192.168.1.20:25600>, not `localhost`: then the QR code carries that address. (Over `localhost` the panel warns that only
  this computer can reach it, and you can type the right address into the field.)
- Or set it once: `--StripWolf:PublicUrl=http://my-pc:25600` (or `StripWolf__PublicUrl`, or `"PublicUrl"` in `appsettings.json`);
  it is also what `GET /api/stripwolf/v1/capabilities` reports as `publicUrl`.
- The phone must resolve the name: plain computer names work on many home networks (mDNS: `my-mac.local` on macOS, and on most
  Linux desktops); otherwise use the IP address or a name from your router or Tailscale (MagicDNS).

The app can also be set up by hand, like a Komga server: address `http://my-pc:25600`, and your email and password or an API key.

## Settings

All settings of the Docker image work the same way, as command-line arguments, environment variables or `appsettings.json` (in
that order of precedence): `--StripWolf:ScanWorkers=2`, `StripWolf__ScanWorkers=2` or `"StripWolf": { "ScanWorkers": 2 }`. The
full list: [architecture.md](architecture.md#configuration). In `appsettings.json` Windows paths need doubled backslashes
(`"D:\\Comics"`) or forward slashes (`"D:/Comics"`).

Many of them can also be changed later by an admin in the browser (**Settings** in the menu): a value saved there wins over the
container's until it is reset, and the page shows where each value comes from and which changes wait for a restart. Security and
start-up settings (data folder, library roots, listening address, reverse proxies) stay container-only
([architecture.md](architecture.md#settings-in-the-browser)).

## Running as a service

For a quick tour, starting it by hand is enough. To keep it running:

**Linux (systemd)**: unpack to `/opt/stripwolf-server` and create a user for it (`sudo useradd --system --no-create-home stripwolf`),
then `/etc/systemd/system/stripwolf-server.service`:

```ini
[Unit]
Description=StripWolf Server
After=network-online.target
Wants=network-online.target

[Service]
User=stripwolf
ExecStart=/opt/stripwolf-server/StripWolf.Server
Environment=StripWolf__DataPath=/var/lib/stripwolf
StateDirectory=stripwolf
Restart=on-failure
NoNewPrivileges=true
ProtectSystem=strict
ProtectHome=read-only
PrivateTmp=true

[Install]
WantedBy=multi-user.target
```

`sudo systemctl daemon-reload && sudo systemctl enable --now stripwolf-server`; logs: `journalctl -u stripwolf-server -f`. The
user needs read access to the comic folders (`ProtectHome=read-only` keeps `/home` readable); a library's write folder (or a writable
library root) needs a `ReadWritePaths=` line.

**Windows**: the simplest is Task Scheduler: a task "At startup" (or "At log on") that runs `C:\StripWolf\StripWolf.Server.exe`,
"Run whether user is logged on or not", with "Stop the task if it runs longer than" switched off. To run it as a real Windows
service use a service wrapper such as [NSSM](https://nssm.cc/) (`nssm install StripWolf C:\StripWolf\StripWolf.Server.exe`,
then `nssm set StripWolf AppEnvironmentExtra StripWolf__DataPath=C:\StripWolf\data`); the server itself does not register as a
service, so `sc create` alone is not enough. Either way, set `DataPath` to an absolute folder.

**macOS**: a LaunchAgent in `~/Library/LaunchAgents` with `ProgramArguments` set to the executable and `RunAtLoad`/`KeepAlive`
true, loaded with `launchctl load`; or simply start it in Terminal when needed.

## Updating

Stop the server, replace the executable folder's contents with the new version (keep `data/` and your `appsettings.json`
changes), and start it again; the database is migrated at startup, after a backup of it (reason `upgrade`, docs/backup.md). With a `DataPath` outside the folder, unpack the new version
anywhere and point it at the same data folder.

## Development with Aspire

The Aspire app host (`src/StripWolf.Server.AppHost`) is **for development only**: it starts the server from source together
with the Aspire dashboard (logs, traces, metrics). It is not part of the downloads or the image, and nothing in production needs it.

To test with the StripWolf app on a phone while developing, let the server listen on every interface:

```bash
dotnet run --project src/StripWolf.Server.AppHost --launch-profile http-lan   # with the dashboard
dotnet run --project src/StripWolf.Server.AppHost -- --Lan true               # the same, with the default profile
dotnet run --project src/StripWolf.Server --launch-profile http-lan           # without Aspire
```

With `Lan=true` the app host opens the server's endpoint on `0.0.0.0:25600` (Aspire's `EndpointAnnotation.TargetHost`) instead of
localhost; the dashboard stays on localhost. Then browse to `http://<your computer's name>:25600` (so pairing codes carry that
address) and allow port 25600 in the firewall.
