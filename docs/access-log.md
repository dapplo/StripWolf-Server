# Access log

The access log answers "who knocks on my server without being signed in?": an uptime checker that fetches `index.html` every
minute, a `Go-http-client` scanning the internet for `/wp-login.php` and `/.env`, somebody guessing passwords or API keys. It is on by
default and can be turned off (setting **Note access attempts**, `StripWolf:AccessLog:Enabled`).

## What is noted

- **Every request without a signed-in user**, after its answer: the sign-in page and the browser client's files, Komga and StripWolf API
  calls without credentials (401), wrong passwords, unknown API keys and wrong pairing codes, sign-ins refused because of earlier
  failures (429), and any path a scanner tries.
- **Never** a signed-in user's request. When an address signs in successfully, its row of that day is only marked **Also signed in**, so
  your own browser opening the sign-in page each morning is easy to tell from a stranger.
- **Not** the container's own health probes (`/health`, `/alive` from 127.0.0.1 or ::1).

## Kept small

- **One row per address and UTC day** (table `access_attempt`, `AccessAttemptRepository`), not one per request: the first and last request,
  counters (requests, visits, failed sign-ins, refused answers 401/403/429, 404s), the latest User-Agent, the latest account name a failed
  sign-in tried (never a password or key), and at most 12 paths with method, latest status and count. Requests to further paths are
  only counted. Paths are kept without the query, at most 120 characters, control characters replaced. The browser client's files
  (`/_framework/...`, `/_content/...`) are one entry.
- A **visit** is a group of requests less than 30 seconds apart (a browser loading the client makes dozens). Days with several visits give
  the address's rhythm: "about every 1 min 0 s" is a checker.
- **Written once a minute** (`AccessLogWriter`, and at shutdown): requests are counted in memory, so a scanner sending thousands of
  requests costs no database write per request. At most 5,000 addresses wait in memory; requests of further new addresses are
  dropped and logged as a warning.
- **Deleted after 30 days** (setting **Keep access attempts (days)**, `StripWolf:AccessLog:RetentionDays`, 1 to 365), checked hourly, and
  never more than 20,000 rows (the oldest go first).
- IPv6 addresses are noted per /64 network (one machine may use a whole /64), as the sign-in throttle counts them.

## The page

**Access attempts** (`/admin/access`, admins) lists the addresses of the last day, 7, 30 or 90 days, the latest first: the address, where it
is (this machine, Docker, home network, Tailscale or provider space 100.64.0.0/10, internet), whether it also signed in, whether sign-ins
from it are blocked right now, counts, rhythm, User-Agent and the paths asked for. "Never signed in" hides your own devices. An address
can be forgotten, or the whole list cleared. API: `GET`/`DELETE admin/access-attempts` (docs/stripwolf-api.md).

Blocking: the server already refuses sign-ins from an address after five failures, with a growing delay up to 15 minutes
(docs/api-auth.md); the page shows that block. Blocking addresses for good belongs in the router or firewall in front of the server.

## Which address

The address is the TCP peer of the request. Behind a reverse proxy every request has the proxy's address unless
`ForwardedHeaders:Enabled` names the proxy (docs/architecture.md). With Docker's bridge network, requests forwarded by Docker's
userland proxy (often IPv6 or the NAS connecting to itself) come from Docker's gateway (`172.17.0.1`, shown as **Docker**): that is the
NAS or something it forwards, not a container of its own. Host networking keeps the real addresses.
