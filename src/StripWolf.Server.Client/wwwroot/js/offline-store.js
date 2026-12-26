// What this browser keeps for reading offline (docs/client.md, "Reading offline"): the pages of the last comics opened and the
// answers the reader needs in Cache Storage, and in IndexedDB which books these are and the reading progress made offline.
// Shared by the page (js/offline.js) and the service worker, so it is a classic script (importScripts) that sets self.offlineStore.
(function () {
    'use strict';

    const DATABASE = 'stripwolf-offline';
    const BOOKS_CACHE = 'stripwolf-books';

    let opening = null;

    const promised = request => new Promise((resolve, reject) => {
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error);
    });

    const database = () => opening ??= new Promise((resolve, reject) => {
        const request = indexedDB.open(DATABASE, 1);
        request.onupgradeneeded = () => {
            request.result.createObjectStore('books', { keyPath: 'id' });
            request.result.createObjectStore('progress', { keyPath: 'bookId' });
            request.result.createObjectStore('state');
        };
        request.onsuccess = () => {
            // the browser may close it (storage cleared, another version): the next use opens it again
            request.result.onclose = () => { opening = null; };
            request.result.onversionchange = () => { request.result.close(); opening = null; };
            resolve(request.result);
        };
        request.onerror = () => { opening = null; reject(request.error); };
    });

    const read = async (store, action) => promised(action((await database()).transaction(store).objectStore(store)));

    /** One read-modify-write: change(current) gives the new value, null deletes it, undefined leaves it */
    const update = async (store, key, change) => {
        const transaction = (await database()).transaction(store, 'readwrite');
        const objects = transaction.objectStore(store);
        const next = change(await promised(objects.get(key)));
        if (next === null) objects.delete(key);
        else if (next !== undefined) objects.put(next);
        await new Promise((resolve, reject) => {
            transaction.oncomplete = resolve;
            transaction.onerror = transaction.onabort = () => reject(transaction.error);
        });
        return next;
    };

    const store = {
        cache: () => caches.open(BOOKS_CACHE),

        // ---------- books: { id, version, seriesId, urls, bytes, pages, opened } ----------

        book: id => read('books', s => s.get(id)),
        books: () => read('books', s => s.getAll()),
        updateBook: (id, change) => update('books', id, change),

        /** Removes a book's pages and answers; the series' answer stays while another kept book needs it */
        async forgetBook(id) {
            const book = await store.book(id);
            if (!book) return;
            await update('books', id, () => null);
            const others = await store.books();
            const cache = await store.cache();
            for (const url of book.urls) {
                if (!others.some(other => other.urls.includes(url))) await cache.delete(url);
            }
        },

        /** Forgets the books opened longest ago until `limit` bytes hold the rest and `extra` more; false when that is not possible */
        async makeRoom(limit, extra, keepId) {
            const books = (await store.books()).sort((a, b) => a.opened - b.opened);
            // a book that is too large by itself pushes nothing else out
            if ((books.find(book => book.id === keepId)?.bytes ?? 0) + extra > limit) return false;
            let bytes = books.reduce((sum, book) => sum + book.bytes, 0);
            for (const book of books) {
                if (bytes + extra <= limit) break;
                if (book.id === keepId) continue;
                await store.forgetBook(book.id);
                bytes -= book.bytes;
            }
            return bytes + extra <= limit;
        },

        // ---------- reading progress: { bookId, page, completed, timestamp, sent } ----------

        progress: bookId => read('progress', s => s.get(bookId)),
        allProgress: () => read('progress', s => s.getAll()),
        updateProgress: (bookId, change) => update('progress', bookId, change),

        // ---------- whose data this is ----------

        owner: () => read('state', s => s.get('owner')),
        async setOwner(userId) {
            const transaction = (await database()).transaction('state', 'readwrite');
            await promised(transaction.objectStore('state').put(userId, 'owner'));
        },

        /** Another user, or signed out: nothing of the last user stays */
        async clear() {
            await caches.delete(BOOKS_CACHE);
            const transaction = (await database()).transaction(['books', 'progress', 'state'], 'readwrite');
            for (const name of ['books', 'progress', 'state']) transaction.objectStore(name).clear();
            await new Promise((resolve, reject) => {
                transaction.oncomplete = resolve;
                transaction.onerror = transaction.onabort = () => reject(transaction.error);
            });
        },
    };

    self.offlineStore = store;
})();
