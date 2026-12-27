// Keeps comics on this device (docs/client.md, "Reading offline"): registers the service worker and stores the pages of the open book, or
// of one the user chose to keep, in the background, one at a time. The service worker answers with them when the server cannot be reached.
import './offline-store.js';

const RETRY_MS = 30000;
const store = self.offlineStore;

/** The download running in this tab; another book, or leaving the reader, ends it */
let current = null;

const supported = () => self.isSecureContext && 'serviceWorker' in navigator && 'caches' in self && 'indexedDB' in self;

const pause = signal => new Promise(resolve => {
    const done = () => {
        clearTimeout(timer);
        self.removeEventListener('online', done);
        signal.removeEventListener('abort', done);
        resolve();
    };
    const timer = setTimeout(done, RETRY_MS);
    self.addEventListener('online', done);
    signal.addEventListener('abort', done);
});

// back online: the progress made meanwhile goes to the server
self.addEventListener('online', () => navigator.serviceWorker?.controller?.postMessage('send-progress'));

const load = async (url, signal) => {
    const response = await fetch(url, {
        signal,
        priority: 'low',
        credentials: 'same-origin',
        // nobody waits for these: a running scan keeps its workers
        headers: { 'X-Requested-With': 'XMLHttpRequest', 'X-StripWolf-Refresh': 'live' },
    });
    if (!response.ok) return { status: response.status };
    const blob = await response.blob();
    return { blob, response: new Response(blob, { headers: { 'Content-Type': response.headers.get('Content-Type') || blob.type } }) };
};

/**
 * The worker answers this page's requests. The first time it takes over by itself after its installation; a page loaded with a forced
 * reload (Ctrl+F5) stays without it until the worker is asked to take over.
 */
const inControl = worker => navigator.serviceWorker.controller ? Promise.resolve() : new Promise(resolve => {
    navigator.serviceWorker.addEventListener('controllerchange', resolve, { once: true });
    worker.postMessage('take-over');
});

/** Tidies up what a changed book leaves and notes the book; its description stays when it is already known */
const note = async book => {
    const known = await store.book(book.id);
    if (!known && !book.opened) throw new Forgotten(); // removed from the list before its turn came
    const changed = known?.version && known.version !== book.version;
    const { description, ...facts } = book;
    await store.updateBook(book.id, kept => ({
        pinned: false, ...kept, ...description, ...facts, full: false, opened: facts.opened ?? kept?.opened ?? Date.now(),
        ...(changed || !kept?.urls ? { urls: [], bytes: 0, complete: false } : {}),
    }));
    // a changed book has other page addresses: the old pages go
    if (changed) await store.dropAnswers(known.urls);
};

const download = async (book, answers, pages, limit, signal) => {
    // the worker keeps these two itself: whose comics these are comes first, and the client starts with them
    for (const url of ['api/stripwolf/v1/users/me', 'api/stripwolf/v1/libraries']) {
        if (!(await load(url, signal)).blob) throw new Error('Not signed in');
    }
    const cache = await store.cache();
    await note(book);

    const keep = async url => {
        const { blob, response, status } = await load(url, signal);
        // a page the server cannot give (damaged): the others still count. The server is busy or starting: later.
        if (!blob) { if (status >= 500 || status === 429) throw new Error('HTTP ' + status); return; }
        const previous = await cache.match(url);
        const more = blob.size - (previous ? (await previous.blob()).size : 0);
        const kept = await store.book(book.id);
        if (!kept) throw new Forgotten();
        if (!kept.pinned && !await store.makeRoom(limit, more, book.id)) throw new NoRoom();
        // noted before it is stored, so nothing is ever stored that no book knows
        const noted = await store.updateBook(book.id, now => now?.version === book.version
            ? { ...now, bytes: now.bytes + more, urls: now.urls.includes(url) ? now.urls : [...now.urls, url] }
            : undefined);
        if (!noted) throw new Forgotten();
        const put = () => cache.put(url, response.clone());
        try {
            await put();
        } catch (error) {
            if (error.name !== 'QuotaExceededError') throw error;
            // the browser has no more room, whatever the limit says: only opened comics make way for a kept one
            if (kept.pinned) await store.makeRoom(0, 0, null);
            await put().catch(async () => {
                await store.updateBook(book.id, now => now && { ...now, bytes: now.bytes - more, urls: now.urls.filter(other => other !== url) });
                throw new NoRoom();
            });
        }
    };

    for (const url of answers) await keep(url);
    for (const url of pages) {
        signal.throwIfAborted();
        if (!await cache.match(url)) await keep(url);
    }
    await store.updateBook(book.id, now => now?.version === book.version ? { ...now, complete: true } : undefined);
};

/** Signed out, or removed from this device while it was being stored */
class Forgotten extends Error { }
class NoRoom extends Error { }

/** The service worker runs and answers this page; false when this browser cannot do that */
const prepare = async () => {
    try {
        await navigator.serviceWorker.register('service-worker.js', { updateViaCache: 'none' });
        await inControl((await navigator.serviceWorker.ready).active);
        return true;
    } catch (error) {
        console.warn('Reading offline is not available', error);
        return false;
    }
};

export const isSupported = () => supported();

/**
 * Stores a book: `description` (JSON) is what the list of kept comics shows, `answers` are the API answers the reader opens it with,
 * `pages` its page images in the order to store them, `limit` the bytes all opened books may use together, `opened` whether it is being
 * read. Goes on until the book is complete ("done"), there is no room ("full"), it was removed ("gone"), stop() is called ("stopped"),
 * opened books are not to be stored ("off") or the browser cannot do it ("unsupported"); without a connection it waits for one.
 */
export async function keep(id, version, description, limit, opened, answers, pages) {
    stop();
    if (!supported()) return 'unsupported';
    const controller = current = new AbortController();
    const signal = controller.signal;
    // the limit and the browser's data saver are about books that are stored just because they are read
    if (opened && (limit <= 0 || navigator.connection?.saveData) && !(await store.book(id))?.pinned) return 'off';
    if (!await prepare()) return 'unsupported';
    const book = { id, version, pages: pages.length, description: JSON.parse(description), ...(opened ? { opened: Date.now() } : {}) };
    while (!signal.aborted) {
        try {
            // one tab at a time stores a book; the other one then finds everything there
            const work = () => download(book, answers, pages, limit, signal);
            await (navigator.locks ? navigator.locks.request('stripwolf-offline-' + id, { signal }, work) : work());
            return 'done';
        } catch (error) {
            if (signal.aborted) break;
            if (error instanceof Forgotten) return 'gone';
            if (error instanceof NoRoom) {
                await store.updateBook(id, now => now && { ...now, full: true });
                return 'full';
            }
            await pause(signal);
        }
    }
    return 'stopped';
}

export function stop() {
    current?.abort();
    current = null;
}

/** Waits for the connection (or half a minute): the next try may work */
export const waitForConnection = () => pause(new AbortController().signal);

/** Books (JSON) the user keeps from now on; they are stored one after the other with keep() */
export async function pin(books) {
    if (!supported()) return;
    // the user asked for it, so the browser may ask the user: not to clear these when the device runs low on space
    navigator.storage?.persist?.().catch(() => { });
    let order = Date.now();
    for (const book of JSON.parse(books)) {
        await store.updateBook(book.id, kept => ({
            urls: [], bytes: 0, complete: false, version: null, opened: order++, ...kept, ...book, pinned: true, full: false,
        }));
    }
}

/** Removes books from this device; the ones there was no room for may fit now */
export async function remove(ids) {
    if (!supported()) return;
    for (const id of ids) await store.forgetBook(id);
    for (const book of await store.books()) if (book.full) await store.updateBook(book.id, now => now && { ...now, full: false });
}

/** What is on this device, as JSON */
export async function list() {
    if (!supported()) return '[]';
    const books = (await store.books()).sort((a, b) => a.opened - b.opened);
    return JSON.stringify(books.map(({ urls, ...book }) => ({ ...book, stored: urls.filter(url => /\/pages\/\d/.test(url)).length })));
}

/** The numbers of a book's pages on this device; none when they are of another version of the book */
export async function storedPages(id, version) {
    if (!supported()) return [];
    const book = await store.book(id);
    return book?.version === version ? book.urls.flatMap(url => /\/pages\/(\d+)/.exec(url)?.[1] ?? []).map(Number) : [];
}

/** The bytes this site may still store, as far as the browser tells */
export async function free() {
    const { quota, usage } = await navigator.storage?.estimate?.() ?? {};
    return quota ? Math.max(0, quota - usage) : -1;
}

/** Another limit for the opened books: the ones opened longest ago go until it fits; 0 keeps only what the user chose */
export async function setLimit(limit) {
    if (!supported()) return;
    await store.makeRoom(limit, 0, null);
    if (limit <= 0 && (await store.books()).length === 0) await (await navigator.serviceWorker.getRegistration())?.unregister();
}
