# Installing StripWolf Server

StripWolf Server runs in two ways:

- **Docker** (recommended for a NAS or an always-on server): the image `ghcr.io/dapplo/stripwolf-server` for x64 and arm64.
  It runs on a Synology, QNAP, Unraid or TrueNAS box, a Raspberry Pi with a 64-bit OS, or any Linux machine with Docker.
- **Standalone download** (Windows, macOS, Linux without Docker): the same Native AOT server as a plain executable. Nothing else
  has to be installed: no .NET runtime and no Docker.

Both work the same: one program, one data folder, your comic folders, and a web page on port 25600.

**Contents**

- [Before you start: the folders and what they are for](#before-you-start-the-folders-and-what-they-are-for)
- [Docker](#docker) · [Synology step by step](#synology-step-by-step) · [Other Docker hosts](#other-docker-hosts) ·
  [Docker settings](#docker-settings)
- [Reaching it from outside with Tailscale](#reaching-it-from-outside-with-tailscale)
- [Backups](#backups)
- [Updating the Docker image](#updating-the-docker-image) · [Troubleshooting](#troubleshooting)
- Without Docker: [Downloads](#downloads) · [Quick start](#quick-start) ·
  [First run: the admin account](#first-run-the-admin-account) · [Data folder](#data-folder) ·
  [Listening address and hostname](#listening-address-and-hostname) · [Connecting the StripWolf app](#connecting-the-stripwolf-app) ·
  [Settings](#settings) · [Running as a service](#running-as-a-service) · [Updating](#updating) ·
  [Development with Aspire](#development-with-aspire)

## Before you start: the folders and what they are for

The server keeps four kinds of things apart. Getting these right is the most important part of the installation: it decides
what the server may change, what you must back up, and what may live on a slow or a fast disk.

| In the container | Needed | Mode | What is in it | Back it up? |
|---|---|---|---|---|
| `/data` | **yes** | read-write | The server's own state: the database `stripwolf.db` (users, read progress, edited metadata, collections, read lists, shelves, scan results, ISBN lookups, settings), `secret.key`, `thumbnails/`, `cache/`, `uploads/` (unfinished uploads), `imports/` (files being imported) | **Yes**: `stripwolf.db` and `secret.key` (see [Backups](#backups)) |
| `/comics` (any name, as many as you like) | **yes** | **read-only** (`:ro`) | Your collection, as it is today. The server only reads it | Your NAS backup, as today |
| `/library` | optional | read-write | The **write folders** of your libraries: uploaded books, replacements, CBZ conversions that are kept, imported books, books copied from a friend's server | **Yes**: these are real books, often the only copy |
| `/import` | optional | read-write | **Import folders** ("inboxes"): drop new comics here and the server files them into the library's write folder | No (it empties itself) |
| `/backups` | recommended | read-write | Backups of the database, on another disk or share than `/data` (see [Backups](#backups)) | It *is* the backup: copy it off the NAS |

### `/data`: the server's own state

Everything the server knows about your comics, and everything people did in it, is in `/data`. The comic files are not.

| Inside `/data` | What | Can it be rebuilt? |
|---|---|---|
| `stripwolf.db` (with `-wal` and `-shm` while it runs) | The SQLite database | Only partly: a rescan finds the books again, but users, read progress, edits, collections, read lists, shelves, duplicate decisions, ISBN lookups, barcode and OCR results are gone, and re-reading a large collection takes days |
| `secret.key` | 64 random bytes that sign sign-ins and API keys | No. Without it every API key, every paired app and every sign-in stops working |
| `thumbnails/` | Covers and posters | Yes, made again when needed |
| `cache/pages`, `cache/converted` | Rendered PDF pages (at most `PageCacheMaxBytes`, 2 GiB) and CBZs made on demand (at most `ConvertedCacheMaxBytes`, 5 GiB) | Yes |
| `uploads/`, `imports/` | Unfinished uploads and syncs, files in the middle of an import | Not worth keeping |

Put `/data` on a **fast disk** if you have one (an SSD volume, or at least not a disk that sleeps): every page of the browser asks
the database. Plan for a few hundred MB of database plus covers for a large collection, and up to 7 GiB of caches with the
defaults (both limits can be changed on the Settings page). `/data` may not contain a library, and no library may contain `/data`.

In the image `/data` belongs to the image's user (uid 1654), so a **named Docker volume** works without any preparation. A
**folder of the host** (a bind mount such as `/volume1/docker/stripwolf/data:/data`) must be writable by the user the container
runs as; see [Which user the container runs as](#which-user-the-container-runs-as).

### `/comics`: your collection, read-only

Mount your existing comic folders **read-only** (`:ro`). A library is a folder in the container (for example `/comics`, or
`/comics/Manga`), and every sub-folder with books is a series, as in Komga. The server never creates, renames, changes or deletes
anything in a library's root unless an admin explicitly makes that library writable; `:ro` makes sure of it even then.

You can mount several shares, each as its own folder: `/volume1/Comics:/comics/de:ro`, `/volume2/Manga:/comics/manga:ro`. The
server must be able to *read* them: on a Synology that means the share permissions of the user the container runs as.

### `/library`: write folders (uploads, conversions, imports, syncs)

Some features have to store new files: uploading a book from the browser or the app, replacing a book with a better copy,
keeping the CBZ conversion of a PDF or a slow (solid) CBR, the import folder, and copying books from a friend's server. They never
write into your read-only collection. Instead every library can get a **write folder**, set in the library editor
("Write folder"): an extension of the library somewhere else. A folder in the write folder with the same relative path as a
folder of the library **is the same series**: the books you upload into "Asterix" land in `/library/comics/Asterix/` and show up
next to the ones in `/comics/Asterix/`. Converted CBZs go into a hidden `.stripwolf-converted` folder in it.

So mount one writable folder as `/library` and give each library its own sub-folder there: library `/comics` gets the write folder
`/library/comics`, library `/comics/manga` gets `/library/manga`. The server creates the sub-folder when it is missing.

Rules the server checks: a write folder may not be inside its own library, inside another library, or inside `/data`, and the
server must be able to create and delete a file there. Without a write folder a library is simply read-only: reading, metadata
editing, collections and everything else work; uploads, kept conversions and imports do not (conversions are then kept in
`/data/cache/converted` up to its size limit instead).

These are **real books** and often the only copy you have: back `/library` up like your collection.

### `/import`: import folders (optional)

An import folder is an inbox per library: copy new comics into it over SMB, a browser download or a script, and the server finds
out which series each belongs to and moves it into the library's write folder, or waits under **Libraries**, the library, **Import**,
**Import folder** when it is not sure. Mount one writable folder as `/import` and pick a sub-folder per library there (`/import/de`,
`/import/manga`). The server moves handled originals into `.imported` and `.rejected` inside it, and cleans up
files that are no comics (`.nfo`, `.jpg` ...), so do not use a folder that holds other things. Details:
[imports.md](imports.md).

### `/backups`: backups on another disk (recommended)

See [Backups](#backups). A backup in `/data/backups` protects against a damaged database, not against a dead disk; a folder on
another volume or share does both.

### Limiting what the folder picker shows

The library editor has a folder picker. By default it can browse the whole container (it never shows `/data`). To allow only
your mounts, set `LibraryRoots`; every library root, write folder and import folder must then be inside one of them:

```yaml
      - StripWolf__LibraryRoots__0=/comics
      - StripWolf__LibraryRoots__1=/library
      - StripWolf__LibraryRoots__2=/import
```

## Docker

The image `ghcr.io/dapplo/stripwolf-server` holds one native executable (no shell, no package manager), runs as a non-root user
(uid 1654 unless you choose another) and listens on port **25600**. It is built for **amd64 and arm64**.

| Tag | What |
|---|---|
| `latest`, `main` | The newest build of `main`. Every merge to `main` is also a GitHub pre-release |
| `0.2.0-ci.379` (example) | One build of `main`, by its pre-release version: pin this to stay on a version you know |
| `1.2.0`, `1.2` | A release (once there are releases) |
| `stable` | The newest release without a suffix (once there is one) |

### Docker compose example

A complete `docker-compose.yml`, for a Synology with the Tailscale proxy TSDProxy (see
[Reaching it from outside with Tailscale](#reaching-it-from-outside-with-tailscale)). Lines you do not need can go; the sections
below explain each part.

```yaml
services:
  stripwolf:
    image: ghcr.io/dapplo/stripwolf-server:latest
    container_name: stripwolf
    restart: unless-stopped
    user: "1026:100"                 # the DSM user (uid:gid) whose share permissions apply, see below
    stop_grace_period: 30s           # time to save unfinished work on stop (Docker's default is 10 s)
    mem_limit: 1g                    # optional hard cap; the server needs far less, the rest is file cache
    environment:
      - TZ=Europe/Berlin
      - StripWolf__PublicUrl=https://stripwolf.your-tailnet.ts.net   # the address apps and pairing codes use
      - StripWolf__ForwardedHeaders__Enabled=true                      # behind a proxy (TSDProxy, tailscale serve)
      - StripWolf__ForwardedHeaders__KnownNetworks__0=172.16.0.0/12    # Docker's networks: trust the proxy's headers
      - StripWolf__LibraryRoots__0=/comics                             # optional: the folder picker shows only these
      - StripWolf__LibraryRoots__1=/library
      - StripWolf__LibraryRoots__2=/import
      - StripWolf__Backup__Path=/backups                               # backups on another volume, see "Backups"
    ports:
      - "8342:25600"                 # host port 8342 -> the server's 25600 (for the home network)
    volumes:
      - /volume1/docker/stripwolf/data:/data          # database, secret.key, covers, caches: fast disk
      - /volume3/Books/Comics:/comics:ro              # your collection, read-only
      - /volume2/Books2/StripWolf:/library            # write folders: uploads, kept conversions, imports, syncs
      - /volume2/Books2/StripWolf-Import:/import      # optional: import folders (inboxes)
      - /volume2/Backup/stripwolf:/backups            # recommended: backups on another volume, see "Backups"
      - /usr/syno/etc.defaults/scemd.xml:/synology/scemd.xml:ro   # optional: the NAS's shutdown temperature, see "Heat"
    labels:                          # TSDProxy: publish as https://stripwolf.<tailnet>.ts.net, also on the internet (Funnel)
      - "tsdproxy.enable=true"
      - "tsdproxy.name=stripwolf"
      - "tsdproxy.port.1=443/https:25600/http, tailscale_funnel"
    networks:
      - tailscale-net

networks:
  tailscale-net:
    external: true                   # the network TSDProxy is attached to
```

Without Tailscale, leave out `labels`, `networks` and the two `ForwardedHeaders` lines, and set `PublicUrl` to the address your
phones use at home (`http://nas:8342`) or leave it out.

### Which user the container runs as

The image runs as uid 1654, a user your NAS does not know. That works with named volumes, but a folder of the host must then be
opened up for uid 1654 by hand (`sudo chown -R 1654:1654 /volume1/docker/stripwolf/data`), and on a Synology the shared folder
permissions (ACLs) still decide which comics it may read.

With `user: "<uid>:<gid>"` the container runs as **one of your own users** instead, so the NAS's normal permissions apply: what
that user may read in File Station, the server may read; where it may write, the server may write. On a Synology:

- The first user created on DSM usually has uid **1026**, the next 1027 and so on; the group `users` is **100**. To be sure, sign
  in with SSH and run `id <username>`.
- Better still, create a user just for the server (Control Panel, User & Group: "stripwolf", no admin rights) and give it
  **Read only** on the comic shares and **Read/Write** on the shares of `/data`, `/library`, `/import` and `/backups`.
- The folders behind `/data`, `/library`, `/import` and `/backups` must exist before the first start (create them in File Station).

A folder that the user may not read appears greyed out with a lock and "no permission" in the folder picker, instead of being
silently empty. On a Synology that almost always means the shared folder (or a sub-folder with its own ACL) does not grant that
user read access.

### Synology step by step

For DSM 7.2 with **Container Manager** (Package Center). DSM 7.1's "Docker" package works the same with the compose file over SSH.

1. **Folders.** In File Station create `docker/stripwolf/data` (and, if you want them, the write folder, import and backup folders,
   preferably on another volume for the backups). Decide which user the container runs as (see above) and check its permissions:
   read on the comic shares, read/write on these folders.
2. **Project.** Container Manager, **Project**, **Create**: name `stripwolf`, path `/volume1/docker/stripwolf`, source "Create
   docker-compose.yml", and paste the [compose example](#docker-compose-example) with your paths. Change the left side of each
   volume (the NAS folder) only; the right side (`/data`, `/comics`, ...) is what you choose in the server later.
3. Skip the web portal settings, **Done**. Container Manager pulls the image and starts it. The log (Container, `stripwolf`,
   **Log**) names the data folder and the address it listens on.
4. **Claim it.** Open `http://<nas>:8342` (the host port of your `ports:` line) **right away** and create the admin account:
   the first visitor of a new server becomes its admin ([details](#first-run-the-admin-account)). Do this before you publish it
   with Tailscale Funnel or anything else.
5. **Libraries.** The [setup wizard](features.md#setup-wizard) opens. After a few questions about the server it asks for the folder of your comics (`/comics`, or a sub-folder)
   and, if you want uploads, kept conversions, imports or syncs, for the write folder (`/library/comics`). The first scan starts at
   once. If you skip it, all of this is under Administration, **Libraries**, **New library**.
6. **The app.** On your account page, "Connect the StripWolf app": scan the QR code with the phone
   ([details](#connecting-the-stripwolf-app)).
7. **Folder watching.** The server notices new and changed files by itself, with one Linux "watch" per folder. Large collections
   can exceed the NAS's default limit; the log then says so, and the library is scanned every hour instead. To raise it: Control
   Panel, **Task Scheduler**, Create, Triggered Task, User-defined script, user `root`, event **Boot-up**, script
   `sysctl -w fs.inotify.max_user_watches=524288`. Run it once by hand (select it, **Run**), then restart the container.

**Memory on a Synology.** Container Manager counts the system's file cache of the books the server read as the container's
memory, so it can show far more than the server uses. The server's admin page **Server** shows both figures, split. A
`mem_limit` (1 GB is plenty) caps what Container Manager shows without slowing the server down.

**Heat.** Barcode and OCR searches keep the processor busy for hours on a large collection, and a Synology shuts itself down when
its processor reaches 95 °C. The server reads the processor temperature itself (the sensors in `/sys`, which every container sees)
and slows its background work down from 75 °C and pauses it from 85 °C, going on by itself once the NAS has cooled down (admin
page **Server**, section Temperature; thresholds under **Settings**, Processor and temperature). With the optional `scemd.xml` line of the compose
example it uses your model's own shutdown temperature instead of 95 °C. Keep the fans and dust filters clean, and consider the
fan mode "Cool mode" (Control Panel, Hardware & Power) on a NAS that is busy for long.

### Other Docker hosts

Any Docker or Podman host works with the same compose file: drop `user:` (or set it to the uid that owns your folders), adapt the
paths, and leave out the Tailscale parts if you don't use them. As a single command:

```bash
docker run -d --name stripwolf --restart unless-stopped --stop-timeout 30 -p 25600:25600 \
  -v stripwolf-data:/data \
  -v /srv/comics:/comics:ro \
  -v stripwolf-library:/library \
  ghcr.io/dapplo/stripwolf-server:latest
```

Named volumes (`stripwolf-data`, `stripwolf-library`) belong to uid 1654 in the image and need no preparation; for a folder of
the host either run the container as its owner (`--user 1000:1000`) or `chown 1654:1654` the folder.

- **Unraid**: add the container from the compose file (Compose Manager plug-in) or by hand with the same paths; use
  `/mnt/user/appdata/stripwolf` for `/data` and `--user 99:100` (nobody:users) for the share permissions.
- **QNAP Container Station, TrueNAS SCALE apps, Portainer**: paste the compose file; the rules for folders and users are the same.
- `docker run --rm ghcr.io/dapplo/stripwolf-server:latest --self-check` checks that PDF rendering works in the image (on that
  machine's CPU) and exits.

### Docker settings

Settings are environment variables `StripWolf__<Name>` (a `__` for each level: `StripWolf__ForwardedHeaders__Enabled`, list
entries numbered from 0: `StripWolf__LibraryRoots__0`). Most of them can be changed later by an admin on the **Settings** page in
the browser, which then wins over the container ([Settings](#settings)); these stay in the container on purpose:

| Setting | Default | What |
|---|---|---|
| `StripWolf__DataPath` | `/data` | The data folder (leave it) |
| `StripWolf__AdminEmail`, `StripWolf__AdminPassword` | unset | Create the first admin at start instead of the browser claim; used only while there is no user. Remove them afterwards |
| `StripWolf__ResetAdminPassword` | `false` | [A lost admin password](#a-lost-admin-password): `true` and a restart give a one-time code to set a new one. Remove it afterwards |
| `StripWolf__PublicUrl` | unset | The address apps use, put into pairing QR codes (`https://stripwolf.your-tailnet.ts.net`). Unset: the address the browser used. Also on the Settings page |
| `StripWolf__ForwardedHeaders__Enabled` | `false` | Behind a reverse proxy (TSDProxy, `tailscale serve`, Caddy, nginx, Traefik): take the client's address and `https` from the proxy's `X-Forwarded-For`/`-Proto` headers |
| `StripWolf__ForwardedHeaders__KnownNetworks__0` | none | The networks the proxy's requests come from; for a proxy in Docker `172.16.0.0/12` (Docker's default networks). Only these are believed |
| `StripWolf__ForwardedHeaders__KnownProxies__0` | none | Or the proxy's exact address |
| `StripWolf__LibraryRoots__0`, `__1`, ... | empty | Limit libraries, write and import folders (and the folder picker) to these folders |
| `StripWolf__Backup__Path` | `/data/backups` | Where the [built-in backups](#built-in-backups) go; `/backups` on another disk is better. The other backup settings are on the Settings page |
| `ASPNETCORE_HTTP_PORTS` | `25600` | The port inside the container; change the left side of `ports:` instead |

The rest (scan workers, disk reads, conversions, cache sizes, upload limits, session lengths, ISBN catalogues, OCR): the Settings
page, and the full list in [architecture.md](architecture.md#configuration). `TZ` gives the server its local time: the browser shows times in the reader's own zone whatever it is, but the time slot of the
barcode and OCR search ("Time slot with another speed", for example fast from 23:00 to 07:00) follows the server's clock, which is
UTC without `TZ`.

Behind a proxy **without** `ForwardedHeaders`, every visitor seems to come from the proxy: failed sign-ins of one visitor then
slow down everyone's sign-ins, and the admin page **Access attempts** shows only the proxy's address. With it set correctly that
page shows the real addresses (home network, Tailscale or internet), which is also the easiest way to check the setting.

## Reaching it from outside with Tailscale

The server speaks plain HTTP. At home that is fine; across the internet passwords and API keys must not travel unencrypted, and
port forwarding on your router exposes the NAS to the whole internet. [Tailscale](https://tailscale.com) solves both with
little effort:

- **Tailscale Serve** (private): the server gets an HTTPS address in your tailnet, `https://stripwolf.your-tailnet.ts.net`, with a
  real certificate. Only devices signed in to your Tailscale account (or ones you share the machine with) can reach it. Phones
  need the Tailscale app. **Start with this.**
- **Tailscale Funnel** (public): the same address is reachable from the **whole internet**, without the Tailscale app. Useful for
  family members' phones, a tablet you don't want to install Tailscale on, or a friend's server syncing from yours.

What Funnel means for the server:

- **Claim the server and add users first.** An unclaimed server published with Funnel can be claimed by anyone who finds it.
- Every page and API call needs a signed-in user except the sign-in page, the health check and redeeming a pairing code; failed
  sign-ins are slowed down per address and per account. Use **long passwords**, and look at the admin page **Access attempts**
  now and then: it shows who tried to sign in or probed the server, from where, and which accounts they tried.
- Funnel needs MagicDNS and HTTPS certificates enabled in the tailnet, and the `funnel` attribute in the tailnet policy (the
  admin console offers to add it the first time). It allows the ports 443, 8443 and 10000 only. Funnel traffic is relayed and
  its bandwidth is limited by Tailscale; devices with the Tailscale app connect directly and get full speed at the same address.
- A new Funnel address can take up to 10 minutes to appear in public DNS.

Set `StripWolf__PublicUrl` to the `https://...ts.net` address, so that pairing QR codes work from anywhere, and enable the
forwarded headers (`StripWolf__ForwardedHeaders__Enabled=true`) for the proxy that sits in front.

### Option 1: TSDProxy (one Tailscale machine per container)

[TSDProxy](https://almeidapaulopt.github.io/tsdproxy/) runs as a container of its own and creates a Tailscale machine for every
container that carries its labels. StripWolf then appears as `stripwolf.your-tailnet.ts.net`, independent of the NAS's own name.
Set TSDProxy up once by its documentation (its container with the Docker socket, an auth key or OAuth client, a Docker network
both containers join, here `tailscale-net`: `docker network create tailscale-net`). Then the labels of the
[compose example](#docker-compose-example) are all StripWolf needs:

```yaml
    labels:
      - "tsdproxy.enable=true"
      - "tsdproxy.name=stripwolf"                                  # -> stripwolf.your-tailnet.ts.net
      - "tsdproxy.port.1=443/https:25600/http, tailscale_funnel"   # HTTPS 443 -> the server's 25600; drop ", tailscale_funnel" for tailnet only
    networks:
      - tailscale-net
```

TSDProxy reaches the container over the Docker network on its **container port 25600**, not the host port. Older TSDProxy
setups use `tsdproxy.container_port=25600` and `tsdproxy.funnel=true`; those labels still work in TSDProxy 2 but are deprecated
in favour of `tsdproxy.port.<n>`. Its requests come from an address in `172.16.0.0/12`, hence
`StripWolf__ForwardedHeaders__KnownNetworks__0=172.16.0.0/12`.

### Option 2: Tailscale on the NAS or computer itself

With Tailscale installed on the machine (Synology: Package Center, "Tailscale"; Windows, macOS, Linux: the Tailscale client), let
it forward HTTPS to the server's port. The address is the machine's own name: `https://nas.your-tailnet.ts.net`. On the NAS (SSH)
or in a terminal on the computer:

```bash
tailscale serve --bg 8342     # tailnet only: https://nas.your-tailnet.ts.net -> http://127.0.0.1:8342
tailscale funnel --bg 8342    # or: the same, public on the internet
tailscale funnel status       # what is published
tailscale funnel reset        # stop publishing
```

Use the **host port** (`8342` in the compose example, `25600` for a standalone install). On a Synology run the commands with
`sudo`, and the requests reach the container from Docker's network gateway (`172.17.0.1`), so `KnownNetworks__0=172.16.0.0/12`
fits here too. For a standalone install the proxy is on the same machine (loopback), which the server always trusts: only
`ForwardedHeaders__Enabled=true` is needed. This publishes one port per machine name; for several services on a NAS, TSDProxy
is tidier.

### Other ways

Any reverse proxy with HTTPS works the same way (Synology's own reverse proxy with a Let's Encrypt certificate, Caddy, nginx,
Traefik, Cloudflare Tunnel): forward to port 25600 (or the host port), enable `ForwardedHeaders` with the proxy's address or
network, and set `PublicUrl`. Or give the server a certificate itself ([HTTPS](#https)). Do not forward the plain HTTP port on
your router.

## Backups

The comic files are your NAS's business: back up the comic shares and **`/library`** (uploaded, converted, imported and synced
books) with your usual backup. What the server adds is `/data`, and of that only two files matter: **`stripwolf.db`** and
**`secret.key`**. Keep them together: a database without its `secret.key` loses every API key, paired app and sign-in.
Thumbnails and caches are rebuilt by themselves.

### Built-in backups

The server backs itself up. Each backup is one zip in the backup folder, `stripwolf-backup-<time>-<reason>.zip`, holding the
database, `secret.key` and a `manifest.json` with versions and counts. The copy is made while the server runs (SQLite's
`VACUUM INTO`: consistent, scans and readers go on) and checked before it is kept. Details: [backup.md](backup.md).

- **When**: every 6 hours when something changed (at least once a day); before an upgrade changes the database (reason `upgrade`);
  before a library is deleted; before a restore; and with **Back up now** on the admin page **Backups** (`/admin/backups`).
- **How many**: every backup of the last 24 hours, then one a day for 7 days, one a week for 5 weeks, one a month for 6 months
  (about 20 files), the newest 3 upgrade backups. When newer backups suddenly hold less than half the books, the last normal one
  is kept whatever its age, so a wiped database cannot rotate the good backups away. Changeable on the Settings page ("Backups").

**Where.** `StripWolf__Backup__Path`, by default `backups` in the data folder (`/data/backups`). That protects against a damaged
database, but not against the disk dying. Mount a folder on **another volume or share** as `/backups`, writable by the container's
user, and set `StripWolf__Backup__Path=/backups` (as in the [compose example](#docker-compose-example)); the Backups page warns while
the backups are on the same disk as the database. Then copy that folder off the NAS with Hyper Backup, a snapshot task or rsync. The
zips contain `secret.key` and password hashes (mode 600): keep them where only you can read them.

| Setting | Default | What |
|---|---|---|
| `StripWolf__Backup__Path` | `backups` in the data folder | The backup folder (container only); better `/backups` on another disk |
| `StripWolf__Backup__Enabled` | `true` | Scheduled backups on or off |
| `StripWolf__Backup__IntervalHours` | 6 | Hours between backups (1 to 24), taken only if something changed |
| `StripWolf__Backup__CheckOnStart` | `true` | Check the database at start when the last stop did not close it cleanly (a crash, a kill, a power cut) |
| `StripWolf__Backup__RestoreFrom` | unset | `latest` or a backup's file name: restore it at start, only when the database is missing or damaged |

**Recovering.** When `stripwolf.db` is missing or damaged at start, the server does **not** quietly start over with an empty
database (which would look like a working, empty server). The apps get "unavailable", and the browser shows a **Recovery** page
instead of the library. Sign in there with the **recovery code** (12 letters and digits, in the server log and in
`/data/recovery-code.txt`) or with the admin of the container settings (`StripWolf__AdminEmail`, `StripWolf__AdminPassword`). The
page lists the backups with the newest usable one recommended, and offers **Restore**, **Restore from a file** (upload a zip) and
**Start with an empty database**. A damaged database is never deleted: it moves into `/data/damaged-<time>/`.

Other ways to restore:

- the **Backups** page, while the server runs normally: "Restore" on a backup restarts the server on it;
- put a backup zip into the data folder as **`/data/restore.zip`** (File Station is enough) and restart the container; it becomes
  `restore.done-<time>.zip` (or `restore.failed-<time>.zip`, with the reason in the log);
- set `StripWolf__Backup__RestoreFrom=latest`, used only when the database is missing or damaged.

After a restore the server scans every library, so books added since the backup are found again, and every app syncs once from
scratch. Reading progress, edits, users and API keys made after the backup are lost.

### Other copies of `/data`

The built-in backups are the easy way: copy the backup folder off the NAS. If you also copy `/data` itself:

- **Snapshots** (Synology Btrfs volumes: Snapshot Replication; ZFS on TrueNAS or Unraid): a snapshot of the share with `/data` is
  taken in one instant, so the database in it is consistent (as after a power cut, which SQLite survives). The easiest way.
- **A copy of the files**: stop the container (Container Manager: **Stop**; `docker stop stripwolf`), copy `stripwolf.db`
  (with `stripwolf.db-wal` and `-shm` if present) and `secret.key`, start it again. Hyper Backup of `/data` while the server
  runs copies files one after another and can catch the database in the middle of a write; schedule it with the container
  stopped, or back up a snapshot instead.

**Restoring by hand:** stop the container, put `stripwolf.db` and `secret.key` back into `/data` (delete any `stripwolf.db-wal`
and `-shm` left from the damaged database), start it. The scan at startup finds books added since the backup.

## Updating the Docker image

The admin page **Server** shows when a newer version is released, with its release notes: the server asks GitHub twice a day
(Settings, **Updates**; a server running a pre-release such as `latest` is offered the newer pre-releases, one on a stable version
only stable releases). A container does not update itself: replacing its own image would need the Docker socket mounted into it,
which hands the server control of the whole host. Update the image with one of these instead.

The database is upgraded automatically at start. Docker keeps the old image until you remove it, so going back is possible as
long as the new version did not change the database. Before a new version touches the database the server backs it up (reason
`upgrade`), so restoring that backup with the old image is the safe way back.

- **Synology Container Manager**: **Image**, the image shows "Update available": **Update** (it pulls the new image and recreates
  the container with the same settings).
- **Compose** (SSH, in the project folder): `docker compose pull && docker compose up -d`.
- **Watchtower** or similar can do it automatically; with `latest` that means every merge to `main`. A Watchtower container next to
  StripWolf that looks once a night and updates only containers labelled for it:

  ```yaml
  services:
    stripwolf:
      # ... as above, plus:
      labels:
        - com.centurylinklabs.watchtower.enable=true
    watchtower:
      image: containrrr/watchtower
      restart: unless-stopped
      volumes:
        - /var/run/docker.sock:/var/run/docker.sock
      environment:
        - WATCHTOWER_LABEL_ENABLE=true
        - WATCHTOWER_CLEANUP=true
        - WATCHTOWER_SCHEDULE=0 0 4 * * *
  ```

  Watchtower gets the Docker socket, not StripWolf: it is a separate, small program whose only job is this.

To stay on one version, use its tag (`ghcr.io/dapplo/stripwolf-server:0.2.0-ci.379`) instead of `latest`. The version running is
on the admin page **Server**.

## A lost admin password

Another admin can set a new password under **Users**. When there is none, or nobody knows any admin password:

1. Add `StripWolf__ResetAdminPassword=true` to the container's environment and restart it.
2. The server writes a one-time code (12 letters and digits) to its log and to `/data/password-reset-code.txt`, together with the
   email addresses of the admin accounts.
3. Open the server in a browser, choose **Lost your password?** on the sign-in page, enter the code and a new password (and the
   admin's email address when there are several admins). Every session of that admin ends; sign in with the new password.
4. Remove the setting and restart. While it is set, every start makes a new code.

The code works once and only for admin accounts. Reading it takes access to the server's log or data folder, so whoever can only
reach the web page cannot use it. Nothing else is touched: users, reading progress and API keys stay as they are.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| Container stops at once, log says "access denied" or "read-only" for `/data` | The container's user may not write the data folder: give that user read/write on it, or `chown` it to the container's uid (1654 without `user:`) |
| A folder shows "no permission" in the folder picker, or a library stays empty | The container's user may not read it: share permissions or an ACL on a sub-folder (Synology: Control Panel, Shared Folder, Edit, Permissions; or File Station, Properties, Permission) |
| Setting a write folder fails | It must be writable, outside its library, outside `/data`, not inside another library, and inside `LibraryRoots` when set |
| New files appear only after an hour | Folder watching ran out of inotify watches (the log names the setting): raise `fs.inotify.max_user_watches` ([Synology](#synology-step-by-step)). Files changed by *other* computers on a network share mounted into the container are only found by scans |
| Container Manager shows GBs of memory | File cache of the books read, counted against the container. The **Server** page shows what the server itself uses; set `mem_limit` |
| The app cannot connect after pairing | The QR code holds `PublicUrl`, else the address of the browser page: open the server by the name the phone uses (not `localhost`), or set `PublicUrl` |
| Tailscale address gives "502" or "no healthy upstream" | The proxy cannot reach port 25600: TSDProxy must be on the same Docker network and use the container port (25600), `tailscale serve` the host port |
| **Access attempts** shows only one Docker address | `ForwardedHeaders` is off, or the proxy's network is not in `KnownNetworks` |
| Pages of PDFs do not show | Run `--self-check` (above): it proves PDF rendering works on this machine |
| The start or the first pages after it are slow; the log shows "Read the database file ahead" or "Checking the database" taking minutes | On btrfs (Synology's default) the database file gets fragmented into thousands of pieces, and cold reads crawl (530 MB took 126 s). Stop the container, then over SSH: `sudo btrfs filesystem defragment -v /volume1/docker/stripwolf/data/stripwolf.db` (to compare before and after: `sync; echo 3 | sudo tee /proc/sys/vm/drop_caches`, then `time sudo cat <file> > /dev/null`; DSM has no `filefrag`). With snapshots of that shared folder the defragmented file takes its size once more in the snapshot space |
| The log says "The database file … lies in N pieces on disk" | Same cause as the row above; the server notices it at start. Prevent it: with the server stopped, in the data folder run `sudo chattr +C .` (copy-on-write off for new files in it), then `sudo cp stripwolf.db stripwolf.db.new && sudo mv stripwolf.db.new stripwolf.db` and give the file back to the container's user (`chown`). `lsattr stripwolf.db` shows a `C`. btrfs keeps no checksums for such files; StripWolf's daily check and backups still cover the database. A new installation creates its database that way by itself |
| Every start runs "Checking the database" | The last stop did not close the database (a `stripwolf.db-wal` file was left): Docker killed the container before it finished. Set `stop_grace_period: 30s` (compose) or `--stop-timeout 30` |

## Without Docker

The rest of this guide is about the standalone download: the same server as a plain executable for Windows, macOS and
Linux. The folders, Tailscale and backups above apply the same way; the data folder is `data/` next to the executable.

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
(`v1.2.0`; a suffix such as `v1.2.0-beta.1` makes a hand-made pre-release). Pull requests
make no downloads; a branch built by hand with the "Downloads and image" workflow has them on its run page (Actions tab,
"Artifacts"; signed in to GitHub). All of it is built by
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
The [setup wizard](features.md#setup-wizard) then opens: it explains the most important settings, asks for the folder with your comics, and you can skip any part of it. Further users, rights and API keys are on the administration pages; see [features.md](features.md).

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
| Back up | the server backs up `stripwolf.db` with `secret.key` itself, every 6 hours into `backups/` in the data folder; point `StripWolf__Backup__Path` at a folder on another disk. A missing or damaged database at start opens a recovery page instead of an empty server. See [Backups](#backups) |

The folder must be writable by the user running the server: on Windows, unpack it somewhere you own (not `C:\Program Files`), or
point `DataPath` to a writable folder such as `%LOCALAPPDATA%\StripWolf`. The startup log names the data folder in use.

## Listening address and hostname

By default the server listens on **port 25600 on every network interface** (IPv4 and IPv6), as the Docker image and Komga do: it
is reachable as `http://localhost:25600` on the computer itself and as `http://<computer name or IP>:25600` from phones, tablets
and other computers on the network. That is what the StripWolf app needs.

Every page and API call needs a signed-in user, except the health check, the sign-in page and its files, the first-run claim and
redeeming a pairing code (all rate limited where it matters; see [architecture.md](architecture.md#identity-and-access)). Still:

- The server speaks **plain HTTP** by default: passwords and API keys cross the network unencrypted (the sign-in page says so when
  it is not opened over HTTPS or localhost). Keep it inside your home network or a VPN ([Tailscale](#reaching-it-from-outside-with-tailscale), WireGuard), and do **not**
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

### Faster at home: the home address

Through Tailscale Funnel every page travels to the internet and back, even when the phone is next to the NAS. Give the app the
server's address in your home network as well: in the app's server settings, **Home address**, e.g. `192.168.1.20:8342` (the port on
the left side of `ports:`, or 25600 without Docker). The app uses it while it reaches the server there and the public address
everywhere else. The connection is encrypted and the app checks that it is really your server, so it is safe in other people's
networks ([how](api-auth.md#home-address)). A device with Tailscale switched on usually connects directly already and gains little.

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

## A second computer that helps

The same download on a faster computer can search the comics for barcodes and ISBNs for a server on a NAS: start it,
open <http://localhost:25600> there and choose **Help another server**. See [helpers.md](helpers.md).

## Updating

The admin page **Server** shows when a newer version is released, with its release notes (the server asks GitHub a few minutes
after it starts and then every 12 hours; Settings, **Updates** turns that off or offers pre-releases too). A standalone download can
**update itself**: **Install ... and restart** on that page

1. downloads the archive of its platform from the release and checks it against the SHA-256 the release names,
2. unpacks it into `.update/` next to the executable and starts the new version once with `--self-check` (a version that does not
   start on this machine, for example without its native libraries, is refused here and nothing changes),
3. stops the server as Ctrl+C would (scans, conversions and lookups continue after the start),
4. swaps the files: everything the new version brings replaces the old one, which moves to `.update/previous/`; `data/` and your
   `appsettings.json` stay as they are,
5. starts the new version, which migrates the database after a backup of it (reason `upgrade`, [backup.md](backup.md)). The page
   reloads when it is back and says what the update did.

On Linux and macOS the new version starts in the same process (same process id, terminal and arguments), so a terminal, systemd and
launchd simply keep it. On Windows it starts in the same console window and the old process ends. If a swap fails, every file is put
back and the old version starts again; the Server page shows why.

- **Going back**: stop the server, move the contents of `.update/previous/` back into the folder, start it. If the new version
  changed the database, restore its `upgrade` backup (made by the new version before it migrated) too. `.update/previous/` is kept
  until the next update.
- **systemd** with the unit above: `ProtectSystem=strict` makes `/opt/stripwolf-server` read-only for the server, so the page says
  it cannot update itself. To allow it, add `ReadWritePaths=/opt/stripwolf-server` and give the folder to the service user
  (`sudo chown -R stripwolf /opt/stripwolf-server`); otherwise update by hand as below.
- **NSSM** (Windows service): NSSM starts the program again whenever it exits, so let it do the start: add
  `StripWolf__Update__Relaunch=false` to its environment (`nssm set StripWolf AppEnvironmentExtra StripWolf__DataPath=C:\StripWolf\data
  StripWolf__Update__Relaunch=false`; the command replaces the whole list). The server then exits after the swap (exit code 75) and
  NSSM starts the new version.
- **By hand**: stop the server, replace the executable folder's contents with the new version (keep `data/` and your
  `appsettings.json` changes), and start it again. With a `DataPath` outside the folder, unpack the new version anywhere and point it
  at the same data folder.

| Setting | Default | |
|---|---|---|
| `StripWolf:Update:Check` | `true` | Ask GitHub for new versions (also in Settings) |
| `StripWolf:Update:PreReleases` | `false` | Offer pre-releases too; a server running a pre-release is offered newer ones either way (also in Settings) |
| `StripWolf:Update:Relaunch` | `true` | Start the new version after an update; `false`: exit with code 75 and leave it to the service manager |
| `StripWolf:Update:Repository` | `dapplo/StripWolf-Server` | The GitHub repository whose releases are the updates |
| `StripWolf:Update:ApiUrl` | `https://api.github.com` | The GitHub API (GitHub Enterprise, tests) |

The check sends GitHub one anonymous request (your address and the server version in the user agent) twice a day; nothing else.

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
