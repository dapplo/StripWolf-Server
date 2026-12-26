// Keeps the comics opened in the reader on this device (docs/client.md, "Reading offline"): registers the service worker and stores
// the open book's pages in the background, one at a time. The service worker answers with them when the server cannot be reached.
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

/** The worker answers this page's requests (the first time it takes over a moment after its installation) */
const inControl = () => navigator.serviceWorker.controller ? Promise.resolve()
    : new Promise(resolve => navigator.serviceWorker.addEventListener('controllerchange', resolve, { once: true }));

const download = async (book, limit, signal) => {
    // the worker keeps these two itself: whose comics these are comes first, and the client starts with them
    for (const url of ['api/stripwolf/v1/users/me', 'api/stripwolf/v1/libraries']) {
        if (!(await load(url, signal)).blob) throw new Error('Not signed in');
    }
    const cache = await store.cache();
    const known = await store.book(book.id);
    // a changed book has other page addresses: the old pages go
    if (known && known.version !== book.version) await store.forgetBook(book.id);
    await store.updateBook(book.id, kept => ({
        urls: [], bytes: 0, ...kept, id: book.id, version: book.version, seriesId: book.seriesId, pages: book.pages.length, opened: Date.now(),
    }));

    const keep = async url => {
        const { blob, response, status } = await load(url, signal);
        // a page the server cannot give (damaged): the others still count. The server is busy or starting: later.
        if (!blob) { if (status >= 500 || status === 429) throw new Error('HTTP ' + status); return true; }
        const previous = await cache.match(url);
        const before = previous ? (await previous.blob()).size : 0;
        if (!await store.makeRoom(limit, blob.size - before, book.id)) return false;
        // noted before it is stored, so nothing is ever stored that no book knows
        const noted = await store.updateBook(book.id, kept => kept && kept.version === book.version
            ? { ...kept, bytes: kept.bytes + blob.size - before, urls: kept.urls.includes(url) ? kept.urls : [...kept.urls, url] }
            : undefined);
        // forgotten meanwhile (signed out, or no room for it in another tab)
        if (!noted) return false;
        await cache.put(url, response);
        return true;
    };

    for (const url of book.answers) if (!await keep(url)) return;
    for (const url of book.pages) {
        if (signal.aborted) return;
        if (!await cache.match(url) && !await keep(url)) return;
    }
};

/**
 * Keeps a book: `answers` are the API answers the reader opens it with, `pages` its page images in the order to store them, `limit`
 * the bytes all kept books may use together. Returns at once; the download goes on until it is done or stop() is called.
 */
export async function keep(id, version, seriesId, limit, answers, pages) {
    stop();
    if (!supported() || navigator.connection?.saveData) return;
    const controller = current = new AbortController();
    const signal = controller.signal;
    try {
        await navigator.serviceWorker.register('service-worker.js', { updateViaCache: 'none' });
        await navigator.serviceWorker.ready;
        await inControl();
    } catch (error) {
        console.warn('Reading offline is not available', error);
        return;
    }
    while (!signal.aborted) {
        try {
            await download({ id, version, seriesId, answers, pages }, limit, signal);
            return;
        } catch (error) {
            if (signal.aborted) return;
            // the browser has no more room, whatever the limit says
            if (error.name === 'QuotaExceededError') { console.warn('No room to keep this comic offline'); return; }
            await pause(signal);
        }
    }
}

export function stop() {
    current?.abort();
    current = null;
}

/** Another limit: the books opened longest ago go until it fits. 0 turns reading offline off. */
export async function setLimit(limit) {
    if (!supported()) return;
    if (limit <= 0) stop();
    await store.makeRoom(limit, 0, null);
    if (limit <= 0) await (await navigator.serviceWorker.getRegistration())?.unregister();
}
