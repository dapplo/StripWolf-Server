# StripWolf Server: standalone download

A self-hosted comic server for the [StripWolf](https://github.com/dapplo/StripWolf) app and for reading comics in the browser.
This folder is the whole server: no .NET, Docker or other installation needed. For a NAS or an always-on server the Docker
image is the recommended way; this download is meant for trying it out and for computers without Docker.

Full guide: https://github.com/dapplo/StripWolf-Server/blob/main/docs/install.md

## Start

- **Windows**: double-click `StripWolf.Server.exe` (or run it in a terminal). SmartScreen may warn about an unknown publisher
  (the binary is not signed): "More info", then "Run anyway". Allow access to private networks when the firewall asks, if
  phones or tablets should connect.
- **macOS**: the binary is not signed or notarized, so Gatekeeper blocks it. Remove the download quarantine once, then start it
  in Terminal:

      xattr -dr com.apple.quarantine stripwolf-server-*/
      ./StripWolf.Server

- **Linux**: `./StripWolf.Server` (needs glibc 2.35 or newer, e.g. Ubuntu 22.04, Debian 12, and OpenSSL 3 or 1.1).

Then open http://localhost:25600 in a browser. On the first start the server has no user: the first visitor creates the admin
account ("claim"), so do that right away. Alternatively start it with `StripWolf__AdminEmail` and `StripWolf__AdminPassword` set
(environment variables) to create the admin without the browser.

## Defaults

| What | Default | Change it with |
|---|---|---|
| Listening address | port 25600 on every network interface | `--urls http://localhost:25600` (this computer only), `ASPNETCORE_HTTP_PORTS`, `Urls` in `appsettings.json` |
| Data folder | `data/` next to the binary: database, thumbnails, caches, `secret.key` | `--StripWolf:DataPath=/some/folder`, `StripWolf__DataPath` |
| Address in the pairing QR code | the address the browser used | `--StripWolf:PublicUrl=http://my-computer:25600` |

To connect the StripWolf app, open the server in the browser by its name or network address (http://my-computer:25600, not
localhost), sign in, and use "Connect the StripWolf app" on your account page.

Every page and API call except the sign-in and health check needs an account, but the server speaks plain HTTP: keep it inside
your home network (or behind a reverse proxy with HTTPS), do not forward the port to the internet.

Back up the `data` folder (especially `stripwolf.db` and `secret.key`) to keep users, API keys, read progress and metadata.

## Helping another server

This computer can search the comics of a StripWolf Server elsewhere, on a NAS for example, for barcodes and ISBNs: start
`StripWolf Helper.cmd` (Windows) or `./StripWolf.Server helper`, with a code from that server's page **Helpers**.
Details: https://github.com/dapplo/StripWolf-Server/blob/main/docs/helpers.md

## Updating

The admin page **Server** shows when a newer version is released. **Install ... and restart** there downloads it, checks it,
replaces the program files (keeping `data/` and `appsettings.json`; the old version stays in `.update/previous/`) and starts it.
Details, also for systemd and Windows services: https://github.com/dapplo/StripWolf-Server/blob/main/docs/install.md#updating
