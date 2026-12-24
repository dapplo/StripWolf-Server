# API authentication

How clients sign in to StripWolf Server. Three credentials are accepted on every authenticated endpoint, checked in this order by one handler (`src/StripWolf.Server.Web/Security/AuthenticationHandler.cs`), the same for both APIs:

| Credential | Header | Used by |
|---|---|---|
| API key | `X-API-Key: <64 hex characters>` | the StripWolf app, scripts |
| Basic | `Authorization: Basic base64(email:password)` | Komga clients, the browser sign-in request |
| Session cookie | `Cookie: stripwolf_session=...` | the browser client after sign-in |

Public without credentials: `/health`, `/alive`, the static client files (and `index.html` for client routes), `GET` and `POST /api/stripwolf/v1/claim` and Komga's `GET` and `POST /api/v1/claim` (`POST` only while no user exists). Everything else answers **401** without valid credentials.

The examples use `https://comics.example` as the server and the StripWolf API (`/api/stripwolf/v1`, what the browser client uses). Komga clients do the same through the Komga API: `/api/v1/claim`, `GET /api/v2/users/me`, `POST /api/logout` (or `/api/v1/users/logout`), `/api/v2/users/...` for passwords, users and API keys.

## First start: claim

A new server has no users. Either set `StripWolf__AdminEmail` and `StripWolf__AdminPassword` (the admin is created at startup) or let the first visitor claim it, as in Komga:

```http
GET /api/stripwolf/v1/claim
```
```json
{"isClaimed":false}
```

```http
POST /api/stripwolf/v1/claim
X-Komga-Email: admin@example.com
X-Komga-Password: a-long-password
```

**200** with the new user (`UserDto`, all roles, `UPLOAD` and `BOOK_REPLACE` included). The email must be valid and the password at least `MinPasswordLength` (8) characters, otherwise **400**. Once a user exists every further claim is **400**, so claim the server right after starting it.

## Browser sign-in

The browser sends the credentials once, with Basic, to `GET /api/stripwolf/v1/users/me`, and asks for a cookie (Komga's `GET /api/v2/users/me` works the same):

```http
GET /api/stripwolf/v1/users/me?remember-me=true
Authorization: Basic YWRtaW5AZXhhbXBsZS5jb206YS1sb25nLXBhc3N3b3Jk
X-Requested-With: XMLHttpRequest
```

**200** with the `UserDto` and:

```http
Set-Cookie: stripwolf_session=v1....; expires=...; path=/; secure; samesite=strict; httponly
```

- A cookie is issued only to a Basic-authenticated request that has `remember-me=true` or `X-Requested-With: XMLHttpRequest`. A plain Komga client calling `users/me` with Basic gets no cookie.
- `remember-me=true`: persistent cookie, valid `RememberMeDays` (30). Without it: a browser-session cookie (no `expires`), valid `SessionHours` (12).
- `Secure` is set when the request is HTTPS (behind a reverse proxy, enable `StripWolf__ForwardedHeaders__Enabled` so `X-Forwarded-Proto` counts).
- The cookie is renewed automatically (new `Set-Cookie`) once more than half of its lifetime has passed.
- JavaScript cannot read it (`HttpOnly`). To know whether the user is signed in, call `GET /api/stripwolf/v1/users/me` with `X-Requested-With: XMLHttpRequest`: 200 with the user, or 401.

The value is a token signed with HMAC-SHA256 by the server secret (`DataPath/secret.key`). It names the user and is bound to the user's password hash and security stamp; nothing is stored on the server.

## The CSRF rule

A request authenticated **by the cookie** with an unsafe method (anything but GET, HEAD, OPTIONS) must carry:

```http
X-Requested-With: XMLHttpRequest
```

Without it the answer is **403**, even with a valid cookie. Cross-site forms cannot set this header, and `SameSite=Strict` already keeps the cookie off cross-site requests. Requests with an API key or Basic are not affected.

Send the header on **every** request from the browser client, GETs included: a 401 to a request with this header has no `WWW-Authenticate: Basic` header, so the browser does not pop up its own login dialog.

```http
POST /api/stripwolf/v1/admin/libraries/0SFXV8STHA79N/scan
Cookie: stripwolf_session=v1....
X-Requested-With: XMLHttpRequest
```

## Sign-out

```http
POST /api/stripwolf/v1/logout
Cookie: stripwolf_session=v1....
X-Requested-With: XMLHttpRequest
```

**204** and a `Set-Cookie` that deletes the cookie. This token is revoked in memory (until it expires or the server restarts; the cookie is deleted in the browser either way). `POST /api/stripwolf/v1/users/logout` does the same, and so do Komga's `POST /api/logout` and `POST /api/v1/users/logout`.

End **every** session of the user (all browsers and devices):

```http
POST /api/stripwolf/v1/users/me/logout-everywhere
Cookie: stripwolf_session=v1....
X-Requested-With: XMLHttpRequest
```

**204**. It rotates the user's security stamp, which invalidates all of their cookies. API keys stay valid (delete them separately).

## Password change

```http
PATCH /api/stripwolf/v1/users/me/password
Cookie: stripwolf_session=v1....
X-Requested-With: XMLHttpRequest
X-Current-Password: dGhlLW9sZC1wYXNzd29yZA==
Content-Type: application/json

{"password":"the-new-password"}
```

A browser session must prove the password again: `X-Current-Password` holds the caller's own current password, UTF-8 as base64 (as
in Basic). So a session left open on a shared device, or a stolen cookie, cannot lock the owner out, and an admin's session cannot
take other accounts: the admin endpoint asks for the **admin's own** password too. Without the header or with a wrong password the
answer is **403** (`The current password is missing or wrong`), and the attempt counts like a failed sign-in (429 with
`Retry-After` after a few). A request with Basic credentials has just proven the password and needs no header; an API key is refused
(below). The Komga paths (`/api/v2/users/.../password`) follow the same rule, a deviation from Komga only for cookie sessions.

**204**. Every other session of the user ends; when the request came with the cookie, a fresh cookie for this browser is in the response, so the user stays signed in here. Basic credentials cached by the server for the old password are dropped at once. Admins set another user's password with `PATCH /api/stripwolf/v1/admin/users/{id}/password` (same body).

## A lost admin password

Another admin sets a new password with `PATCH admin/users/{id}/password`. When no admin can sign in, whoever runs the server sets
`StripWolf__ResetAdminPassword=true` and restarts it: the start writes a one-time code (12 letters and digits) to the log and to
`password-reset-code.txt` in the data folder (mode 600, with the admins' email addresses). Then, without signing in:

```http
GET /api/stripwolf/v1/password-reset          ->  {"available":true}

POST /api/stripwolf/v1/password-reset
Content-Type: application/json

{"code":"ABCD-EFGH-JKMN","password":"the-new-password","email":"admin@example.com"}
```

**200** `{"email":"admin@example.com"}`: the password is set, every session of that admin ends, the code and its file are gone.
`email` may be left out when there is exactly one admin; only admin accounts can be reset. **403** for a wrong code (counted like
a failed sign-in for the address, and at most 20 wrong codes in 10 minutes from all addresses together, then **429**), **400**
when the account is unclear or the password too short, **404** when no reset is possible (the setting is off, or the code of this
start was used). The browser's sign-in page links to it ("Lost your password?"). The code takes access to the server itself, the
same trust as the recovery code (`docs/backup.md`); the setting is container-only and is to be removed afterwards, because every
start with it makes a new code.

## Setup links

An admin does not have to choose (or know) the password of a new user. `POST /api/stripwolf/v1/admin/users` without a password
(or with an empty one) creates the user without any: nothing can sign in to that account yet. Then the admin makes a **setup link**
for them:

```http
POST /api/stripwolf/v1/admin/users/0SFXV7V0WNQGA/setup-link
Cookie: stripwolf_session=v1....
X-Requested-With: XMLHttpRequest
Content-Type: application/json

{}
```
```json
{"userId":"0SFXV7V0WNQGA","link":"https://comics.example.org/welcome#q2Zr8x0-...43 characters...","expiresDate":"2026-12-27T09:00:00Z"}
```

The link holds a one-time code of 256 random bits in its fragment (never sent to the server, kept in its logs or passed on as a
referrer); the server stores only an HMAC of it. It is shown only in this answer (`Cache-Control: no-store`). It works **once**, for
`SetupLinkDays` days (7; 1 to 30), and only while the user's security stamp is unchanged: setting a password another way, "Sign
out everywhere" or deleting the user ends it. A user has at most one link: a new one replaces the old, `DELETE admin/users/{id}/setup-link`
cancels it. `baseUrl` in the body chooses the address (as for pairing: default `PublicUrl`, else the address the browser used).
The browser's Users page shows the link with a Copy button, a "Send by email" button (a `mailto:` link for the admin's own mail
program; the server sends no mail) and a QR code.

The same works for a user who **forgot their password**: the admin makes a link for them instead of setting a password. Because a
link then hands an existing account to whoever opens it, a browser session must prove the admin's own password again
(`X-Current-Password`, as for `PATCH admin/users/{id}/password`); for a user without a password it need not. An API key can never
make a link (**403**, "What an API key cannot do"). The old password works until the link is used.

`GET /api/stripwolf/v1/admin/users/setup-links` lists every user without a password and every user with a link:
`[{"userId":"0SFXV7V0WNQGA","passwordSet":false,"expiresDate":"2026-12-27T09:00:00Z"}]` (`expiresDate` in the past: expired;
null: no link).

The link opens the browser's page `/welcome`, which takes the code from the fragment, removes it from the address bar and asks,
without signing in:

```http
POST /api/stripwolf/v1/account-setup/check
Content-Type: application/json

{"code":"q2Zr8x0-..."}
```
```json
{"email":"reader@example.com","expiresDate":"2026-12-27T09:00:00Z","serverName":"StripWolf Server","minPasswordLength":8}
```

Then the user chooses the password:

```http
POST /api/stripwolf/v1/account-setup
Content-Type: application/json
X-Requested-With: XMLHttpRequest

{"code":"q2Zr8x0-...","password":"the-chosen-password","rememberMe":true}
```

**200** with the `UserDto` and the session cookie of a password sign-in: the password is set, the user's other sessions and unused
pairing codes end, the link is gone. A wrong, used or expired code answers **400** (`The setup link is invalid, used or has
expired`) on both endpoints and counts like a failed sign-in for the address (**429** with `Retry-After` after a few); a too short
password answers **400** and leaves the link usable. Without `X-Requested-With` the answer is **403** (login CSRF, as for
`pairing/sign-in`). Komga's `POST /api/v2/users` still needs a password.

## API keys

Create (any authenticated user, for themselves):

```http
POST /api/stripwolf/v1/users/me/api-keys
Authorization: Basic YWRtaW5AZXhhbXBsZS5jb206YS1sb25nLXBhc3N3b3Jk
Content-Type: application/json

{"comment":"StripWolf on my tablet"}
```
```json
{"id":"0SFXV7Z3W9Q1K","userId":"0SFXV7V0WNQGA","key":"4f0c...64 hex characters...","comment":"StripWolf on my tablet","createdDate":"2026-12-10T00:21:40Z","lastModifiedDate":"2026-12-10T00:21:40Z","lastUsedDate":null}
```

The StripWolf app usually gets its key by **pairing** instead: the account page shows a QR code (or a short code to type), and
the app redeems it at `POST /api/stripwolf/v1/pairing/redeem` for a key with the comment "StripWolf on <device>"
(`docs/stripwolf-api.md`, "Pairing").

## What an API key cannot do

A key is the credential most likely to leak: it sits on a phone or in a reader app. So a key cannot hand the account to someone
else: these answer **403** (`This needs the password or a browser session; ...`) to a request authenticated by `X-API-Key`, in
both APIs, and work with Basic credentials or the session cookie:

- `PATCH users/me/password` and `PATCH admin/users/{id}/password` (Komga: `/api/v2/...`)
- `POST users/me/api-keys` (a new key)
- `POST admin/helpers/code` (a code that gives another computer access, docs/helpers.md)
- `POST /api/stripwolf/v1/pairing` (an app pairing code or a browser sign-in code)
- for an admin's key: `POST` and `DELETE admin/users/{id}/setup-link` (a setup link hands out the account, "Setup links")
- for an admin's key: `POST`, `PATCH` and `DELETE admin/users[/{id}]` (Komga: `/api/v2/users`): a leaked admin key could otherwise
  make itself a second admin with a password of its choosing, or give any user every role
- for an admin's key: `GET admin/backups/{name}/download`, `POST admin/backups/upload`, `POST admin/backups/{name}/restore` and
  `DELETE admin/backups/{name}`: a backup holds the server secret and every password hash, and a restored one replaces the users

A key still reads, tracks progress, uploads (with the role), lists the user's keys and revokes one, its own included. Komga lets a
key do all of the above; this is a deliberate deviation (`docs/komga-compatibility.md`). The StripWolf app needs none of them: it
gets its key by pairing. Code: `Web/Security/AccountChanges.cs`.

## Home address

An app that reaches the server through the internet (`https://comics.example`) can use the server's address in the home network
(`192.168.1.20:8342`) while it is at home. It must not simply send its API key there: in another network the same address belongs to
somebody else's device. So the server proves who it is first, with TLS:

- Every plain HTTP address of the server **answers TLS too, on the same port**: a connection that starts with a TLS handshake gets
  it, any other gets HTTP as before. There is no port to add and nothing to configure.
- The certificate is self-signed, because no authority certifies a home address. What counts is its key: `homeKeyHash` of
  `GET /api/stripwolf/v1/capabilities` is the SHA-256 of the public key (DER `SubjectPublicKeyInfo`, 64 lowercase hex characters).
- The app reads `homeKeyHash` over the address it already trusts, keeps it, and accepts a connection to the home address only when
  the certificate's key has that hash. TLS makes the server prove that it holds the private key, and encrypts what follows, so the
  API key never reaches another device and cannot be read in the home network either. (A signed answer over plain HTTP would not
  do: a stranger's device could fetch it from the real server.)
- The key is derived from `secret.key`: it survives restarts, updates and restored backups. With a new `secret.key` it changes, and the app
  reads the new hash from the public address.
- When the server has an HTTPS address with a certificate of its own ([install.md](install.md#https)), it does not offer this
  (`homeKeyHash` is `null`), and the app accepts that certificate for the home address as usual, when the device trusts it.

```sh
# the hash, as the app computes it
openssl s_client -connect 192.168.1.20:8342 </dev/null 2>/dev/null | openssl x509 -pubkey -noout | openssl pkey -pubin -outform der | sha256sum
```

## Browser sign-in with a code

A signed-in user can sign in a browser on another device (a tablet without the app) without typing the password there: the
account page ("Sign in on another device") shows a QR code with the link `<address>/code#<code>` and a short code; the other device
opens the link (or `<address>/code` and types the short code) and the page calls:

```http
POST /api/stripwolf/v1/pairing/sign-in
Content-Type: application/json
X-Requested-With: XMLHttpRequest

{"code":"q2Zr8x0-...","rememberMe":true}
```

**200** with the `UserDto` and the same session cookie as a password sign-in (`rememberMe` as `remember-me`). Wrong, used or
expired codes answer **400**, too many attempts **429**; details in `docs/stripwolf-api.md`, "Browser sign-in with a code".

The key is shown only in this response (sent with `Cache-Control: no-store`, never compressed). The server stores only an HMAC of it. `GET /api/stripwolf/v1/users/me/api-keys` lists the keys with the secret redacted (with `lastUsedDate`, recorded at most hourly; Komga's `/api/v2/users/me/api-keys` leaves it out); `DELETE /api/stripwolf/v1/users/me/api-keys/{id}` revokes one (204).

Use it:

```http
GET /api/stripwolf/v1/series?page=0&size=20&sort=metadata.titleSort,asc
X-API-Key: 4f0c...
```

## Roles

`UserDto.roles` holds Komga's roles (`ADMIN`, `FILE_DOWNLOAD`, `PAGE_STREAMING`, `KOBO_SYNC`, `KOREADER_SYNC`; `USER` is implicit
and always reported) plus three of StripWolf's. Admins set them with `POST /api/stripwolf/v1/admin/users` and `PATCH /api/stripwolf/v1/admin/users/{id}` (`roles`,
case-insensitive; an unknown role is **400**). The Komga API (`/api/v2/users`) shows and sets only Komga's roles: a Komga `PATCH`
that sends `roles` keeps the StripWolf roles the user already has. A user created without `roles` has none of them; the claimed first admin has all.

| Role | Allows | Admins |
|---|---|---|
| `USER` | implicit, always reported; every authenticated user: browse and search the libraries they may see, read progress, own API keys and pairing | - |
| `ADMIN` | (Komga) libraries, users, scans and other tasks, metadata edits, collections and read lists, thumbnails uploads, the ignored files list and conversions view; implies `UPLOAD` and `BOOK_REPLACE` | - |
| `FILE_DOWNLOAD` | (Komga) `GET .../books/{id}/file` (both APIs), every rendition (`/api/stripwolf/v1/books/{id}/file?rendition=original|cbz`, `?format=cbz`) and `POST .../conversion` | **not** implied, as in Komga |
| `PAGE_STREAMING` | (Komga) `GET .../books/{id}/pages/{n}` (both APIs): reading pages in any client | **not** implied, as in Komga |
| `KOBO_SYNC`, `KOREADER_SYNC` | (Komga) stored and reported only; this server has no Kobo or KOReader sync | - |
| `UPLOAD` | (StripWolf) uploads of new books into writable libraries; deleting one's own uploads | always allowed |
| `BOOK_REPLACE` | (StripWolf) only together with `UPLOAD`: an upload that names a book it replaces (`replacesBookId`, any book the user can see, in any library: the upload becomes a new book and the original is only hidden, never changed or deleted; `docs/stripwolf-api.md`, "Replacing a file") | always allowed |
| `SERVER_SYNC` | (StripWolf) another StripWolf Server may copy books from this one with the user's API key: `/api/stripwolf/v1/sync-source/...`, only the libraries an admin shared for syncing that the user may see (`docs/remote-sync.md`) | always allowed |
| `PANEL_EDIT` | (StripWolf) the panel editor: `PUT /api/stripwolf/v1/books/{id}/panels/{number}`, in the books the user can see (`docs/panels.md`) | always allowed |

No StripWolf role is granted by default, and `UPLOAD` does not imply `BOOK_REPLACE`. Roles are read with the user on every request, so a
role taken away counts at once (an upload session started with `BOOK_REPLACE` is refused at `complete` once the role is gone).

## Failures

| Situation | Answer |
|---|---|
| No or wrong credentials | **401**, Komga error body `{"timestamp","status":401,"error":"Unauthorized","message","path"}`, `WWW-Authenticate: Basic realm="Realm"` unless the request has `X-Requested-With: XMLHttpRequest` |
| Too many failed sign-ins from one address or for one account | **429** with `Retry-After: <seconds>`; while blocked, credentials are not even checked. 5 attempts are free, then the delay doubles (at most 15 minutes per address, 1 minute per account) |
| Authenticated, but the role is missing (`ADMIN`, `FILE_DOWNLOAD` for `/file`, `PAGE_STREAMING` for pages, `UPLOAD` for uploads and file deletion, `UPLOAD` and `BOOK_REPLACE` for an upload that replaces a book, `SERVER_SYNC` for `sync-source`, `PANEL_EDIT` for saving panels) | **403** |
| Cookie request with an unsafe method and no `X-Requested-With` | **403** |
| An item in a library the user may not see | **404**, exactly like a missing one |
| Any unknown `/api/...` path | **401** when anonymous, **404** JSON when authenticated |

## curl

```sh
# claim, then create an API key
curl -X POST -H 'X-Komga-Email: admin@example.com' -H 'X-Komga-Password: a-long-password' https://comics.example/api/stripwolf/v1/claim
curl -u admin@example.com:a-long-password -H 'Content-Type: application/json' -d '{"comment":"cli"}' https://comics.example/api/stripwolf/v1/users/me/api-keys

# browser-style sign-in with a cookie jar, then an unsafe request
curl -c jar -u admin@example.com:a-long-password -H 'X-Requested-With: XMLHttpRequest' 'https://comics.example/api/stripwolf/v1/users/me?remember-me=true'
curl -b jar -X POST -H 'X-Requested-With: XMLHttpRequest' https://comics.example/api/stripwolf/v1/logout
```
