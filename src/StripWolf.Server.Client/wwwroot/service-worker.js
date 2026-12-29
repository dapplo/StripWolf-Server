// Reading offline (docs/client.md, "Reading offline"). The network always goes first and is used as if this worker was not there; only
// when the server cannot be reached does the worker answer with what js/offline.js kept: the client's own files (all of one build,
// listed with their hashes in service-worker-assets.js), the last comics opened, and a queue for the reading progress.
'use strict';

importScripts('./service-worker-assets.js', './js/offline-store.js');

const store = self.offlineStore;
const API = '/api/stripwolf/v1/';
const SHELL_PREFIX = 'stripwolf-shell-';
const SHELL_CACHE = SHELL_PREFIX + self.assetsManifest.version;
// source maps are for the developer tools; the worker's own files are the browser's business
const SHELL_FILES = self.assetsManifest.assets.filter(asset => !/\.map$|^service-worker/.test(asset.url));
const SHELL_PATHS = new Set(SHELL_FILES.map(asset => '/' + asset.url));

/** How long an answer may take when there is a kept one */
const WAIT_MS = 5000;
/** How long the server counts as out of reach after a request failed: the next ones are not tried first */
const DOWN_MS = 10000;

// ---------- the client's files ----------

self.addEventListener('install', event => event.waitUntil((async () => {
    const cache = await caches.open(SHELL_CACHE);
    // the hash makes sure they are all of this build, also while the server is being updated
    await cache.addAll(SHELL_FILES.map(asset => new Request(asset.url, { integrity: asset.hash, cache: 'no-cache' })));
    await self.skipWaiting();
})()));

self.addEventListener('activate', event => event.waitUntil((async () => {
    for (const name of await caches.keys()) {
        if (name.startsWith(SHELL_PREFIX) && name !== SHELL_CACHE) await caches.delete(name);
    }
    await self.clients.claim();
})()));

/** Tabs that were opened from the kept files: they load the rest from there, too, so one tab never mixes two builds */
const offlineTabs = new Set();

const shellFile = async path => (await caches.open(SHELL_CACHE)).match(path);

// ---------- is the server there ----------

let downUntil = 0;
const isDown = () => Date.now() < downUntil;

/** The proxy in front answers for a server that is off; the server's own starting page is an answer like any other */
const isGatewayError = response =>
    [502, 503, 504].includes(response.status) && !response.headers.has('X-StripWolf-Starting');

/** Null when the answer takes longer than WAIT_MS */
const inTime = async answer => {
    let timer;
    try {
        return await Promise.race([answer, new Promise(resolve => { timer = setTimeout(() => resolve(null), WAIT_MS); })]);
    } finally {
        clearTimeout(timer);
    }
};

/** The server's answer, or null when it cannot be reached (or, with `hurry`, not in time) */
const ask = async (request, hurry) => {
    if (isDown()) return null;
    try {
        const response = await (hurry ? inTime(fetch(request)) : fetch(request));
        if (response && !isGatewayError(response)) {
            downUntil = 0;
            return response;
        }
    } catch (error) {
        // the page gave the request up itself: that says nothing about the server
        if (request.signal.aborted) throw error;
    }
    downUntil = Date.now() + DOWN_MS;
    return null;
};

// ---------- requests ----------

self.addEventListener('fetch', event => {
    const request = event.request;
    const url = new URL(request.url);
    if (url.origin !== self.location.origin) return;
    const again = request.clone();
    const answer = request.method === 'GET' ? answerTo(event, request, url) : answerToChange(event, request, url);
    if (!answer) return;
    event.respondWith(Promise.resolve(answer).catch(error => {
        // no connection, or the page gave the request up
        if (error instanceof TypeError || error.name === 'AbortError') throw error;
        // this browser's storage does not work: the site goes on without it
        console.warn('Reading offline is not available', error);
        return fetch(again);
    }));
});

function answerTo(event, request, url) {
    const path = url.pathname;
    if (!path.startsWith('/api/')) {
        if (request.mode === 'navigate') return /\.[^/]*$/.test(path) ? null : openTab(event, request);
        return SHELL_PATHS.has(path) ? file(event, request, path) : null;
    }
    if (!path.startsWith(API)) return null;
    const route = path.slice(API.length);
    // signing in is never answered from here
    if (route === 'users/me') return request.headers.has('Authorization') || url.search ? signIn(request) : me(event, request, path);
    if (route === 'libraries') return answerAndKeep(request, path);
    // asked for on every start and on every book page: only not to wait for it
    if (route === 'admin/backups' || /^admin\/books\/[^/]+\/overview$/.test(route)) return isDown() ? Response.error() : null;
    const image = /^books\/([^/]+)\/pages\/(\d+)(\/thumbnail)?$/.exec(route);
    if (image) return image[3] ? thumbnail(request, image[1], image[2]) : pageImage(request, url);
    if (/^books\/[^/]+\/thumbnail$/.test(route)) return cover(request, path);
    const book = /^books\/([^/]+)$/.exec(route);
    if (book) return bookAnswer(request, path, book[1]);
    const overview = /^books\/([^/]+)\/overview$/.exec(route);
    if (overview) return bookOverview(request, overview[1]);
    if (/^books\/[^/]+\/(next|previous)$/.test(route)) return neighbour(request, path);
    // the page list belongs to the kept pages: js/offline.js replaces both when the book changed
    if (/^books\/[^/]+\/pages$/.test(route)) return keptAnswer(request, path, false);
    if (/^(books\/[^/]+\/(panels|bookmarks)|series\/[^/]+)$/.test(route)) return keptAnswer(request, path, true);
    return null;
}

function answerToChange(event, request, url) {
    if (!url.pathname.startsWith(API)) return null;
    const route = url.pathname.slice(API.length);
    if (route === 'pairing/sign-in') return signIn(request);
    if (route === 'logout' || route === 'users/me/logout-everywhere') return signOut(request);
    const progress = /^books\/([^/]+)\/read-progress$/.exec(route);
    if (progress && request.method === 'PATCH') return saveProgress(request, progress[1]);
    if (progress && request.method === 'DELETE') return forgetProgress(request, progress[1]);
    return null;
}

async function openTab(event, request) {
    const kept = await shellFile('/index.html');
    const response = await ask(request, !!kept);
    if (response) return response;
    if (!kept) return fetch(request);
    offlineTabs.add(event.resultingClientId);
    return kept;
}

async function file(event, request, path) {
    if (offlineTabs.has(event.clientId) || isDown()) {
        const kept = await shellFile(path);
        if (kept) return kept;
    }
    try {
        return await fetch(request);
    } catch (error) {
        const kept = await shellFile(path);
        if (kept) return kept;
        throw error;
    }
}

/** The server's answer (`renew`: which replaces a kept one), else the kept one, else the failure as it is */
async function keptAnswer(request, path, renew) {
    const cache = await store.cache();
    const kept = await cache.match(path);
    const response = await ask(request, !!kept);
    if (renew && kept && response?.ok) await cache.put(path, response.clone());
    return response ?? kept ?? unreachable(request);
}

/** The next or previous book: offline only when that book is on this device, too */
async function neighbour(request, path) {
    const response = await keptAnswer(request, path, true);
    if (!response.ok || !isDown()) return response;
    const book = await response.json();
    if (!(await store.book(book.id))?.urls.length) return Response.error();
    return json(withProgress(book, await store.progress(book.id)));
}

/** The server's cover, else the kept one, whichever version it is */
async function cover(request, path) {
    if (!isDown()) {
        const response = await fetch(request).catch(() => null);
        if (response) return response;
    }
    return await (await store.cache()).match(path, { ignoreSearch: true }) ?? Response.error();
}

const unreachable = request => isDown() ? Response.error() : fetch(request);

async function answerAndKeep(request, path) {
    const cache = await store.cache();
    const kept = await cache.match(path);
    const response = await ask(request, !!kept);
    if (response?.ok) await cache.put(path, response.clone());
    return response ?? kept ?? unreachable(request);
}

async function pageImage(request, url) {
    const cache = await store.cache();
    // the address names the version of the book, so a kept page is always the right one; "Retry" asks the server first
    const retry = url.searchParams.has('retry');
    url.searchParams.delete('retry');
    const kept = await cache.match(url.pathname + url.search);
    if (kept && !retry) return kept;
    try {
        const response = await fetch(request);
        if (response.ok || !kept) return response;
    } catch (error) {
        if (!kept) throw error;
    }
    return kept;
}

/** The server's thumbnail, else one made of the kept page */
async function thumbnail(request, bookId, number) {
    const book = await store.book(bookId);
    const page = book?.urls.find(url => url.includes(`/pages/${number}?`));
    if (!page) return fetch(request);
    if (!isDown()) {
        const response = await inTime(fetch(request)).catch(() => null);
        if (response) return response;
    }
    const kept = await (await store.cache()).match(page);
    if (!kept) return Response.error();
    try {
        const image = await createImageBitmap(await kept.clone().blob(), { resizeHeight: 200, resizeQuality: 'medium' });
        const canvas = new OffscreenCanvas(image.width, image.height);
        canvas.getContext('2d').drawImage(image, 0, 0);
        image.close();
        return new Response(await canvas.convertToBlob({ type: 'image/jpeg' }));
    } catch {
        return kept; // a browser that cannot do that here scales the page itself
    }
}

// ---------- who is signed in ----------

async function me(event, request, path) {
    const response = await answerAndKeep(request, path);
    if (response.status === 401) await (await store.cache()).delete(path); // signed in again before anything opens offline
    if (response.ok) {
        await belongsTo(response.clone());
        event.waitUntil(sendProgress().catch(() => { /* the next start or change sends it */ }));
    }
    return response;
}

async function signIn(request) {
    const response = await fetch(request);
    // the sign-in worked and cannot be repeated (a one-time code), whatever happens to the storage
    if (response.ok) await belongsTo(response.clone()).catch(error => console.warn('Reading offline is not available', error));
    return response;
}

/** What is kept belongs to one user: another one starts with nothing */
async function belongsTo(response) {
    const text = await response.text();
    const user = JSON.parse(text).id;
    const owner = await store.owner();
    if (owner === user) return;
    if (owner !== undefined) await store.clear();
    await store.setOwner(user);
    await (await store.cache()).put(API + 'users/me', new Response(text, { headers: { 'Content-Type': 'application/json' } }));
}

async function signOut(request) {
    try {
        await sendProgress().catch(() => { /* offline: signing out goes on */ });
        return await fetch(request);
    } finally {
        await store.clear();
    }
}

// ---------- books and reading progress ----------

const json = value => new Response(JSON.stringify(value), { headers: { 'Content-Type': 'application/json' } });

const withProgress = (book, progress) => {
    if (!progress || (book.readProgress && Date.parse(book.readProgress.lastModified) >= progress.timestamp)) return book;
    const time = new Date(progress.timestamp).toISOString();
    return {
        ...book,
        readProgress: {
            deviceId: '', deviceName: '', created: time, ...book.readProgress,
            page: progress.page, completed: progress.completed, readDate: time, lastModified: time,
        },
    };
};

/** The book, with the reading progress the server does not know yet */
async function bookAnswer(request, path, bookId) {
    const cache = await store.cache();
    const kept = await cache.match(path);
    const response = await ask(request, !!kept);
    if (!response) {
        if (!kept) return unreachable(request);
        return json(withProgress(await kept.json(), await store.progress(bookId)));
    }
    if (kept && (response.status === 404 || response.status === 403)) await store.forgetBook(bookId); // gone, or no longer for this user
    if (!response.ok || (!kept && !await store.progress(bookId))) return response;
    return json(await renewed(cache, path, kept, bookId, await response.json()));
}

/** What the book page shows: the server's answer, else what is kept of a book on this device */
async function bookOverview(request, bookId) {
    const cache = await store.cache();
    const path = `${API}books/${bookId}`;
    const kept = await cache.match(path);
    const response = await ask(request, !!kept);
    if (response) {
        if (kept && (response.status === 404 || response.status === 403)) await store.forgetBook(bookId);
        if (!response.ok || (!kept && !await store.progress(bookId))) return response;
        const overview = await response.json();
        return json({ ...overview, book: await renewed(cache, path, kept, bookId, overview.book) });
    }
    if (!kept) return unreachable(request);
    const book = withProgress(await kept.json(), await store.progress(bookId));
    const part = async route => (await cache.match(API + route))?.json();
    const neighbourId = async side => {
        const id = (await part(`books/${bookId}/${side}`))?.id;
        return id && (await store.book(id))?.urls.length ? id : null;
    };
    return json({
        book,
        seriesMetadata: (await part(`series/${book.seriesId}`))?.metadata ?? null,
        previousId: await neighbourId('previous'),
        nextId: await neighbourId('next'),
        readLists: [],
        bookmarks: await part(`books/${bookId}/bookmarks`) ?? [],
        marks: [],
    });
}

/** The server's current answer of a book, with the reading progress it does not know yet; the kept answer follows it */
async function renewed(cache, path, kept, bookId, book) {
    const progress = await store.progress(bookId);
    if (kept) {
        const old = await kept.json();
        // a changed book is kept anew when it is read: until then its kept pages belong to the kept answer
        if (old.lastModified === book.lastModified && old.sizeBytes === book.sizeBytes) await cache.put(path, json(book));
    }
    if (progress?.sent) {
        // the server knows it, and what happened on other devices since
        await store.updateProgress(bookId, now => now?.timestamp === progress.timestamp ? null : undefined);
        return book;
    }
    return withProgress(book, progress);
}

/** After the server took it: still needed for the kept answer of a book, which is older */
const markSent = async (bookId, timestamp) => {
    const kept = await store.book(bookId);
    await store.updateProgress(bookId, now => now?.timestamp !== timestamp ? undefined : kept ? { ...now, sent: true } : null);
};

async function saveProgress(request, bookId) {
    const { page, completed } = await request.clone().json();
    const timestamp = Date.now();
    // noted first: the browser may end this worker, or the connection, at any moment
    await store.updateProgress(bookId, () => ({ bookId, page, completed: !!completed, timestamp, sent: false }));
    const response = await ask(request, true);
    if (!response) {
        await self.registration.sync?.register('send-progress').catch(() => { /* not allowed: the next start sends it */ });
        return new Response(null, { status: 204 });
    }
    if (response.ok) await markSent(bookId, timestamp);
    else if (response.status !== 401 && response.status !== 429 && response.status < 500) {
        await store.updateProgress(bookId, now => now?.timestamp === timestamp ? null : undefined);
    }
    return response;
}

async function forgetProgress(request, bookId) {
    const response = await fetch(request);
    if (response.ok) {
        const time = Date.now();
        await store.updateProgress(bookId, now => now && now.timestamp <= time ? null : undefined);
        const cache = await store.cache();
        const kept = await cache.match(`${API}books/${bookId}`);
        if (kept) await cache.put(`${API}books/${bookId}`, json({ ...await kept.json(), readProgress: null }));
    }
    return response;
}

let sending = null;

/** Sends the progress made offline; on the server the newest change of each book wins. Throws when the server cannot be reached. */
const sendProgress = () => sending ??= (async () => {
    try {
        const waiting = (await store.allProgress()).filter(progress => !progress.sent).slice(0, 1000);
        if (waiting.length === 0) return;
        const response = await fetch(API + 'read-progress', {
            method: 'PUT',
            headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
            body: JSON.stringify({
                items: waiting.map(({ bookId, page, completed, timestamp }) =>
                    ({ bookId, ...(completed ? { completed } : { page }), timestamp: new Date(timestamp).toISOString() })),
            }),
        });
        if (!response.ok) return;
        const { results } = await response.json();
        for (const [index, { bookId, timestamp }] of waiting.entries()) {
            if (results[index]?.status === 'applied') await markSent(bookId, timestamp);
            // read on another device since, or the book is gone: what the server has counts
            else await store.updateProgress(bookId, now => now?.timestamp === timestamp ? null : undefined);
        }
    } finally {
        sending = null;
    }
})();

self.addEventListener('sync', event => {
    if (event.tag === 'send-progress') event.waitUntil(sendProgress());
});

self.addEventListener('message', event => {
    if (event.data === 'take-over') event.waitUntil(self.clients.claim());
    if (event.data !== 'send-progress') return;
    downUntil = 0;
    event.waitUntil(sendProgress().catch(() => { /* the next start or change sends it */ }));
});
