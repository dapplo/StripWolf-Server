// Development-only mock of the StripWolf Server API, for working on the browser UI without the real host.
// Not part of the build or the published app (the csproj removes Mock/**).
//
//   dotnet publish src/StripWolf.Server.Client -c Release -o /tmp/pub-client
//   node src/StripWolf.Server.Client/Mock/mock-server.mjs --root /tmp/pub-client/wwwroot --port 5199 [--claimed]
//
// Serves the published static files with the production Content-Security-Policy and fakes the Komga-compatible API:
// claim, Basic sign-in -> session cookie, libraries, series, books, pages (generated SVG images), read progress,
// collections, read lists, referential lists, users, API keys. State lives in memory.
// With --claimed an admin exists: admin@example.com / stripwolf1 (and reader@example.com / stripwolf1).

import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';

const args = process.argv.slice(2);
const arg = (name, fallback) => { const i = args.indexOf('--' + name); return i >= 0 ? args[i + 1] : fallback; };
const ROOT = path.resolve(arg('root', '/tmp/pub-client/wwwroot'));
const PORT = Number(arg('port', '5199'));
const CLAIMED = args.includes('--claimed');
const BIG = Number(arg('big', '5000'));

const CSP = "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' blob: data:; connect-src 'self'; frame-ancestors 'none'";

// ---------- deterministic data ----------
let seed = 42;
const rnd = () => { seed = (seed * 1103515245 + 12345) & 0x7fffffff; return seed / 0x7fffffff; };
const pick = list => list[Math.floor(rnd() * list.length)];
let idCounter = 1000;
const newId = prefix => prefix + (idCounter++).toString(36).toUpperCase().padStart(11, '0');
const now = () => new Date().toISOString().replace(/\.\d+Z$/, 'Z');
const daysAgo = d => new Date(Date.now() - d * 86400000).toISOString().replace(/\.\d+Z$/, 'Z');

const GENRES = ['Adventure', 'Fantasy', 'Science Fiction', 'Mystery', 'Humor', 'Drama', 'Horror', 'Slice of Life', 'Action'];
const TAGS = ['dragons', 'space', 'detective', 'school', 'robots', 'pirates', 'magic', 'time travel', 'cats'];
const PUBLISHERS = ['Northwind Press', 'Lantern Comics', 'Harbor House', 'Kitsune Books'];
const LANGS = ['en', 'de', 'fr', 'ja'];
const WORDS = ['Copper', 'Lantern', 'Harbor', 'Moonlit', 'Skyline', 'Couriers', 'Iron', 'Garden', 'Silent', 'Engine', 'River', 'Atlas',
    'Ember', 'Clockwork', 'Wolves', 'Paper', 'Tide', 'Orbit', 'Velvet', 'Signal', 'Hollow', 'Comet', 'Mirror', 'Quill', 'Zephyr', 'Yonder', 'Xylo', 'Umbra', 'Nova', 'Kite', 'Jade', 'Delta', 'Bramble', 'Pebble', 'Fable'];

const libraries = [
    { id: 'LIBCOMICS0001', name: 'Comics', root: '/comics/western' },
    { id: 'LIBMANGA00001', name: 'Manga', root: '/comics/manga' },
    { id: 'LIBBIG0000001', name: 'Big Library', root: '/comics/big' },
];
const series = [];
const books = [];
const pagesOf = new Map(); // bookId -> [{number,width,height,mediaType}]

function makeSeries(libraryId, title, opts = {}) {
    const s = {
        id: newId('S'), libraryId, name: title, title, titleSort: opts.titleSort || title.replace(/^The /, ''),
        created: daysAgo(opts.age ?? Math.floor(rnd() * 400)), lastModified: daysAgo(Math.floor(rnd() * 30)),
        status: pick(['ENDED', 'ONGOING', 'ONGOING', 'HIATUS']), summary: opts.summary || '',
        readingDirection: opts.dir || '', publisher: opts.publisher ?? pick(PUBLISHERS), ageRating: opts.ageRating === undefined ? pick([null, 6, 12, 16]) : opts.ageRating,
        language: opts.language || pick(LANGS), genres: opts.genres || [pick(GENRES), pick(GENRES)].filter((v, i, a) => a.indexOf(v) === i),
        tags: opts.tags || [pick(TAGS)], links: opts.links || [], alternateTitles: opts.alternateTitles || [],
        totalBookCount: opts.total ?? null, locks: {},
    };
    series.push(s);
    const n = opts.books ?? 1 + Math.floor(rnd() * 5);
    for (let i = 1; i <= n; i++) makeBook(s, i, opts);
    return s;
}

function makeBook(s, number, opts = {}) {
    const pageCount = opts.pages ?? 18 + Math.floor(rnd() * 20);
    const b = {
        id: newId('B'), seriesId: s.id, libraryId: s.libraryId, name: `${s.title} ${String(number).padStart(3, '0')}`,
        number, title: opts.bookTitles?.[number - 1] || `Volume ${number}`, summary: number === 1 ? 'Where it all begins. A quiet town, a strange letter and a door that should not be there.' : '',
        releaseDate: `20${10 + (number % 15)}-0${1 + (number % 9)}-15`, created: daysAgo(Math.floor(rnd() * 200)), lastModified: daysAgo(Math.floor(rnd() * 20)),
        sizeBytes: 20_000_000 + Math.floor(rnd() * 80_000_000), mediaType: opts.mediaType || 'application/zip', status: opts.status || 'READY',
        pagesCount: opts.mediaType === 'application/pdf' ? 0 : pageCount, isbn: '', tags: [],
        authors: [{ name: 'Ada Ink', role: 'writer' }, { name: 'Ben Brush', role: 'penciller' }, { name: 'Cleo Color', role: 'colorist' }, { name: 'Ada Ink', role: 'cover' }],
        links: [], locks: {},
    };
    books.push(b);
    const pages = [];
    for (let p = 1; p <= b.pagesCount; p++) {
        const wide = opts.webtoon ? false : (p > 2 && p % 9 === 0);
        pages.push({ number: p, width: opts.webtoon ? 800 : wide ? 2400 : 1200, height: opts.webtoon ? 2400 + (p % 3) * 600 : 1800, mediaType: p === 5 && opts.tiff ? 'image/tiff' : 'image/jpeg' });
    }
    pagesOf.set(b.id, pages);
    return b;
}

makeSeries('LIBCOMICS0001', 'The Copper Lantern', {
    books: 6, age: 1, publisher: 'Lantern Comics', ageRating: 12, language: 'en', genres: ['Adventure', 'Mystery'], tags: ['detective', 'cats'],
    summary: 'A retired lamplighter and her talking cat solve the small mysteries of a harbor town.\nEvery case leads a little closer to the truth about the copper lantern.\n<b>not bold</b> <script>alert(1)</script>',
    links: [{ label: 'Publisher', url: 'https://example.com/copper' }, { label: 'Bad', url: 'javascript:alert(1)' }],
    alternateTitles: [{ label: 'de', title: 'Die Kupferlaterne' }], total: 8,
});
makeSeries('LIBCOMICS0001', 'Skyline Couriers', { books: 4, age: 3, genres: ['Science Fiction', 'Action'], tiff: true });
makeSeries('LIBCOMICS0001', 'Moonlit Harbor', { books: 3, age: 2, genres: ['Drama'] });
makeSeries('LIBCOMICS0001', 'Paper Wolves', { books: 2, age: 10 });
// a long series, for scrolling (back to the same place, the floating top/bottom buttons)
makeSeries('LIBCOMICS0001', 'Long Run', { books: 90, pages: 8 });
const oddities = makeSeries('LIBCOMICS0001', 'Odd Formats', { books: 0, genres: ['Humor'] });
makeBook(oddities, 1, { mediaType: 'application/pdf' });
makeBook(oddities, 2, { status: 'ERROR', pages: 0 });
makeBook(oddities, 3, { pages: 12 });
makeSeries('LIBMANGA00001', 'Kitsune Garden', { books: 8, dir: 'RIGHT_TO_LEFT', language: 'ja', publisher: 'Kitsune Books', genres: ['Fantasy', 'Slice of Life'], age: 0 });
makeSeries('LIBMANGA00001', 'Orbit Academy', { books: 5, dir: 'RIGHT_TO_LEFT', language: 'ja', publisher: 'Kitsune Books', genres: ['Science Fiction'] });
makeSeries('LIBMANGA00001', 'Endless Tide (Webtoon)', { books: 3, dir: 'WEBTOON', webtoon: true, pages: 30, language: 'en', genres: ['Drama'] });
for (let i = 0; i < BIG; i++) {
    const title = `${pick(WORDS)} ${pick(WORDS)} ${i + 1}`;
    makeSeries('LIBBIG0000001', title, { books: 1 + (i % 3), pages: 20 });
}

const users = new Map(); // id -> {id,email,password,roles,sharedAll,libraryIds}
const apiKeys = new Map(); // id -> {id,userId,comment,created}
const progress = new Map(); // `${userId}:${bookId}` -> {page,completed,readDate,created,lastModified}
const sessions = new Map(); // token -> userId
const collections = [];
const readlists = [];
let failedLogins = 0, lockedUntil = 0;

function addUser(email, password, roles, sharedAll = true, libraryIds = []) {
    const u = { id: newId('U'), email, password, roles, sharedAll, libraryIds };
    users.set(u.id, u);
    return u;
}
if (CLAIMED) {
    const admin = addUser('admin@example.com', 'stripwolf1', ['ADMIN', 'FILE_DOWNLOAD', 'PAGE_STREAMING']);
    addUser('reader@example.com', 'stripwolf1', ['PAGE_STREAMING'], false, ['LIBCOMICS0001']);
    const copper = series[0];
    const copperBooks = books.filter(b => b.seriesId === copper.id);
    setProgress(admin.id, copperBooks[0].id, copperBooks[0].pagesCount, true);
    setProgress(admin.id, copperBooks[1].id, 7, false);
    const kitsune = series.find(s => s.title === 'Kitsune Garden');
    setProgress(admin.id, books.find(b => b.seriesId === kitsune.id).id, 3, false);
    collections.push({ id: newId('C'), name: 'Favourites', ordered: true, seriesIds: [series[0].id, kitsune.id, series[1].id], created: daysAgo(5), lastModified: daysAgo(1) });
    readlists.push({ id: newId('R'), name: 'Harbor saga', summary: 'The harbor stories in reading order.', ordered: true, bookIds: [copperBooks[0].id, books.find(b => b.seriesId === series[2].id).id, copperBooks[1].id], created: daysAgo(5), lastModified: daysAgo(1) });
}

function setProgress(userId, bookId, page, completed) {
    const key = `${userId}:${bookId}`;
    const old = progress.get(key);
    progress.set(key, { page, completed, readDate: now(), created: old?.created || now(), lastModified: now() });
}

// ---------- DTOs ----------
const visibleLib = (user, libId) => user.sharedAll || user.libraryIds.includes(libId);
const bookDto = (b, user) => {
    const s = series.find(x => x.id === b.seriesId);
    const p = progress.get(`${user.id}:${b.id}`);
    return {
        id: b.id, seriesId: b.seriesId, seriesTitle: s.title, libraryId: b.libraryId, name: b.name, url: user.roles.includes('ADMIN') ? `${libraries.find(l => l.id === b.libraryId).root}/${s.name}/${b.name}.cbz` : `${b.name}.cbz`,
        number: b.number, created: b.created, lastModified: b.lastModified, fileLastModified: b.lastModified, sizeBytes: b.sizeBytes, size: (b.sizeBytes / 1048576).toFixed(1) + ' MiB',
        media: { status: b.status, mediaType: b.mediaType, pagesCount: b.pagesCount, comment: b.status === 'ERROR' ? 'ERR_1002' : '', epubDivinaCompatible: false, epubIsKepub: false, mediaProfile: b.mediaType === 'application/pdf' ? 'PDF' : 'DIVINA' },
        metadata: {
            title: b.title, titleLock: !!b.locks.title, summary: b.summary, summaryLock: !!b.locks.summary, number: String(b.number), numberLock: false, numberSort: b.number, numberSortLock: false,
            releaseDate: b.releaseDate, releaseDateLock: !!b.locks.releaseDate, authors: b.authors, authorsLock: !!b.locks.authors, notableEntities: [], notableEntitiesLock: false, tags: b.tags, tagsLock: !!b.locks.tags,
            isbn: b.isbn, isbnLock: !!b.locks.isbn, links: b.links, linksLock: !!b.locks.links, created: b.created, lastModified: b.lastModified,
        },
        readProgress: p ? { ...p, deviceId: '', deviceName: '' } : null, deleted: false, fileHash: '', oneshot: false, thumbnailId: 'T' + b.id,
    };
};
const seriesDto = (s, user) => {
    const bs = books.filter(b => b.seriesId === s.id);
    let read = 0, inProgress = 0;
    for (const b of bs) { const p = progress.get(`${user.id}:${b.id}`); if (p?.completed) read++; else if (p) inProgress++; }
    const authors = []; for (const b of bs) for (const a of b.authors) if (!authors.some(x => x.name === a.name && x.role === a.role)) authors.push(a);
    return {
        id: s.id, libraryId: s.libraryId, name: s.name, url: '', created: s.created, lastModified: s.lastModified, fileLastModified: s.lastModified,
        booksCount: bs.length, booksReadCount: read, booksUnreadCount: bs.length - read - inProgress, booksInProgressCount: inProgress,
        metadata: {
            status: s.status, statusLock: !!s.locks.status, title: s.title, titleLock: !!s.locks.title, titleSort: s.titleSort, titleSortLock: !!s.locks.titleSort, summary: s.summary, summaryLock: !!s.locks.summary,
            readingDirection: s.readingDirection, readingDirectionLock: !!s.locks.readingDirection, publisher: s.publisher, publisherLock: !!s.locks.publisher, ageRating: s.ageRating, ageRatingLock: !!s.locks.ageRating,
            language: s.language, languageLock: !!s.locks.language, genres: s.genres, genresLock: !!s.locks.genres, tags: s.tags, tagsLock: !!s.locks.tags, totalBookCount: s.totalBookCount, totalBookCountLock: !!s.locks.totalBookCount,
            sharingLabels: [], sharingLabelsLock: false, links: s.links, linksLock: !!s.locks.links, alternateTitles: s.alternateTitles, alternateTitlesLock: !!s.locks.alternateTitles, created: s.created, lastModified: s.lastModified,
        },
        booksMetadata: { authors, notableEntities: [], tags: [], releaseDate: bs[0]?.releaseDate || null, summary: bs[0]?.summary || '', summaryNumber: bs[0] ? '1' : '', created: s.created, lastModified: s.lastModified },
        deleted: false, oneshot: false, thumbnailId: 'T' + s.id,
    };
};
const libraryDto = l => ({
    id: l.id, name: l.name, root: l.root, importComicInfoBook: true, importComicInfoSeries: true, importComicInfoCollection: true, importComicInfoReadList: true, importComicInfoSeriesAppendVolume: true,
    importEpubBook: true, importEpubSeries: true, importMylarSeries: true, importLocalArtwork: true, importBarcodeIsbn: true, lookupIsbnMetadata: false, scanDiskReads: l.scanDiskReads || 0, backgroundPriority: l.backgroundPriority || 0, scanForceModifiedTime: false, scanInterval: l.scanInterval || 'EVERY_6H',
    scanOnStartup: false, scanCbx: true, scanPdf: true, scanEpub: true, scanDirectoryExclusions: l.exclusions || ['#recycle', '@eaDir'], repairExtensions: false, convertToCbz: false, emptyTrashAfterScan: false,
    seriesCover: 'FIRST', hashFiles: true, hashPages: false, hashKoreader: false, analyzeDimensions: true, oneshotsDirectory: l.oneshotsDirectory ?? null, unavailable: false,
});
const userDto = u => ({ id: u.id, email: u.email, roles: [...u.roles, 'USER'], sharedAllLibraries: u.sharedAll, sharedLibrariesIds: u.libraryIds, labelsAllow: [], labelsExclude: [] });
const collectionDto = c => ({ id: c.id, name: c.name, ordered: c.ordered, seriesIds: c.seriesIds, createdDate: c.created, lastModifiedDate: c.lastModified, filtered: false });
const readListDto = r => ({ id: r.id, name: r.name, summary: r.summary, ordered: r.ordered, bookIds: r.bookIds, createdDate: r.created, lastModifiedDate: r.lastModified, filtered: false });

// an item of a compact list (GET …/rows): a book has a series title, a series does not
const cardRow = x => 'seriesTitle' in x
    ? { id: x.id, seriesId: x.seriesId, seriesTitle: x.seriesTitle, number: x.metadata.number, title: x.metadata.title, pages: x.media.pagesCount,
        readPage: x.readProgress?.page ?? null, completed: !!x.readProgress?.completed, coverETag: x.thumbnailId ?? null }
    : { id: x.id, title: x.metadata.title, titleSort: x.metadata.titleSort, books: x.booksCount, read: x.booksReadCount, inProgress: x.booksInProgressCount,
        lastModified: x.lastModified, coverETag: x.thumbnailId ?? null, oneshot: x.oneshot };

function pageOf(list, q) {
    const unpaged = q.get('unpaged') === 'true';
    const size = unpaged ? Math.max(list.length, 20) : Math.min(Math.max(Number(q.get('size') || 20) || 20, 1), 2000);
    const number = unpaged ? 0 : Math.max(Number(q.get('page') || 0) || 0, 0);
    const content = list.slice(number * size, number * size + size);
    if (q.get('rows') === 'true') return { rows: content.map(cardRow), hasMore: (number + 1) * size < list.length, total: q.get('total') === 'false' ? null : list.length };
    const totalPages = Math.max(1, Math.ceil(list.length / size));
    const sort = { sorted: false, unsorted: true, empty: true };
    return {
        content, pageable: { sort, offset: number * size, pageNumber: number, pageSize: size, paged: true, unpaged: false }, last: number + 1 >= totalPages,
        totalElements: list.length, totalPages, first: number === 0, size, number, sort, numberOfElements: content.length, empty: content.length === 0,
    };
}

function sortList(list, q, kind) {
    const s = q.getAll('sort')[0];
    if (!s) return list;
    const [prop, dir = 'asc'] = s.split(',');
    const val = x => {
        switch (prop) {
            case 'metadata.titleSort': return x.metadata.titleSort.toLowerCase();
            case 'metadata.title': return x.metadata.title.toLowerCase();
            case 'createdDate': case 'created': return x.created;
            case 'lastModifiedDate': case 'lastModified': return x.lastModified;
            case 'booksMetadata.releaseDate': return x.booksMetadata?.releaseDate || '';
            case 'booksCount': return x.booksCount;
            case 'metadata.numberSort': return x.metadata.numberSort;
            case 'readProgress.readDate': return x.readProgress?.readDate || '';
            default: return 0;
        }
    };
    return [...list].sort((a, b) => { const va = val(a), vb = val(b); const c = va < vb ? -1 : va > vb ? 1 : 0; return dir === 'desc' ? -c : c; });
}

function matches(cond, item, kind, user) {
    if (!cond) return true;
    if (cond.allOf) return cond.allOf.every(c => matches(c, item, kind, user));
    if (cond.anyOf) return cond.anyOf.length === 0 || cond.anyOf.some(c => matches(c, item, kind, user));
    const [field, spec] = Object.entries(cond)[0];
    const op = spec.operator;
    const v = spec.value;
    const eq = (actual) => op === 'is' ? actual === v : op === 'isNot' ? actual !== v : true;
    const has = (list) => op === 'is' ? list.some(x => x.toLowerCase() === String(v).toLowerCase()) : !list.some(x => x.toLowerCase() === String(v).toLowerCase());
    const sMeta = kind === 'series' ? item : series.find(s => s.id === item.seriesId);
    switch (field) {
        case 'libraryId': return eq(item.libraryId);
        case 'seriesId': return eq(kind === 'series' ? item.id : item.seriesId);
        case 'collectionId': return collections.some(c => c.id === v && c.seriesIds.includes(kind === 'series' ? item.id : item.seriesId));
        case 'readListId': return readlists.some(r => r.id === v && r.bookIds.includes(item.id));
        case 'genre': return has(sMeta.genres);
        case 'tag': return has(sMeta.tags);
        case 'publisher': return eq(sMeta.publisher);
        case 'language': return eq(sMeta.language);
        case 'ageRating': return op === 'isNull' ? sMeta.ageRating == null : op === 'isNotNull' ? sMeta.ageRating != null : eq(sMeta.ageRating);
        case 'readStatus': {
            if (kind === 'book') {
                const p = progress.get(`${user.id}:${item.id}`);
                return eq(!p ? 'UNREAD' : p.completed ? 'READ' : 'IN_PROGRESS');
            }
            const d = seriesDto(item, user);
            const st = d.booksReadCount === d.booksCount ? 'READ' : d.booksReadCount + d.booksInProgressCount === 0 ? 'UNREAD' : 'IN_PROGRESS';
            return eq(st);
        }
        case 'deleted': return op === 'isFalse';
        default: return true;
    }
}

const fullText = (text, title) => !text || text.toLowerCase().split(/\s+/).filter(Boolean).every(w => title.toLowerCase().includes(w));

// ---------- images ----------
const esc = s => String(s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
const hue = s => [...s].reduce((h, c) => (h * 31 + c.charCodeAt(0)) % 360, 7);
function coverSvg(title, sub) {
    const h = hue(title);
    return `<svg xmlns="http://www.w3.org/2000/svg" width="300" height="400" viewBox="0 0 300 400">
<defs><linearGradient id="g" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="hsl(${h},55%,45%)"/><stop offset="1" stop-color="hsl(${(h + 40) % 360},60%,22%)"/></linearGradient></defs>
<rect width="300" height="400" fill="url(#g)"/><circle cx="230" cy="90" r="60" fill="hsl(${(h + 180) % 360},70%,70%)" opacity=".35"/>
<rect x="18" y="250" width="264" height="120" rx="8" fill="rgba(0,0,0,.35)"/>
<text x="30" y="295" font-family="sans-serif" font-size="26" font-weight="700" fill="#fff">${esc(title.slice(0, 18))}</text>
<text x="30" y="330" font-family="sans-serif" font-size="18" fill="#ffe">${esc(sub)}</text></svg>`;
}
function pageSvg(bookTitle, n, w, h, outW) {
    const hh = hue(bookTitle + n);
    let panels = '';
    if (w <= h) {
        const rows = 3;
        for (let r = 0; r < rows; r++) {
            const y = 60 + r * (h - 120) / rows;
            const ph = (h - 120) / rows - 30;
            if (r === 1) { panels += `<rect x="60" y="${y}" width="${(w - 150) / 2}" height="${ph}" fill="hsl(${hh},40%,85%)" stroke="#111" stroke-width="6"/><rect x="${90 + (w - 150) / 2}" y="${y}" width="${(w - 150) / 2}" height="${ph}" fill="hsl(${(hh + 60) % 360},40%,80%)" stroke="#111" stroke-width="6"/>`; }
            else panels += `<rect x="60" y="${y}" width="${w - 120}" height="${ph}" fill="hsl(${(hh + r * 30) % 360},45%,82%)" stroke="#111" stroke-width="6"/>`;
        }
    } else {
        panels = `<rect x="60" y="60" width="${w - 120}" height="${h - 120}" fill="hsl(${hh},50%,75%)" stroke="#111" stroke-width="8"/><text x="${w / 2}" y="${h - 140}" text-anchor="middle" font-family="sans-serif" font-size="70" fill="#222">DOUBLE SPREAD</text>`;
    }
    return `<svg xmlns="http://www.w3.org/2000/svg" width="${outW || w}" height="${outW ? Math.round(outW * h / w) : h}" viewBox="0 0 ${w} ${h}"><rect width="${w}" height="${h}" fill="#fbf8f0"/>${panels}
<text x="${w / 2}" y="${h / 2 + 90}" text-anchor="middle" font-family="sans-serif" font-size="260" font-weight="800" fill="#111" opacity=".8">${n}</text>
<text x="${w / 2}" y="${h - 25}" text-anchor="middle" font-family="sans-serif" font-size="34" fill="#555">${esc(bookTitle)} · page ${n}</text></svg>`;
}

// ---------- HTTP ----------
const TYPES = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript', '.mjs': 'text/javascript', '.css': 'text/css', '.json': 'application/json', '.wasm': 'application/wasm',
    '.png': 'image/png', '.svg': 'image/svg+xml', '.ico': 'image/x-icon', '.webmanifest': 'application/manifest+json', '.dat': 'application/octet-stream', '.blat': 'application/octet-stream', '.pdb': 'application/octet-stream' };

function baseHeaders(res) {
    res.setHeader('Content-Security-Policy', CSP);
    res.setHeader('X-Content-Type-Options', 'nosniff');
    res.setHeader('Referrer-Policy', 'no-referrer');
    res.setHeader('X-Frame-Options', 'DENY');
}
function json(res, status, body, extra = {}) {
    res.writeHead(status, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store', ...extra });
    res.end(body === undefined ? '' : JSON.stringify(body));
}
function error(res, status, message, p) {
    json(res, status, { timestamp: now(), status, error: http.STATUS_CODES[status], message: message || '', path: p });
}
function svg(res, body, delay = 0) {
    setTimeout(() => { res.writeHead(200, { 'Content-Type': 'image/svg+xml', 'Cache-Control': 'private, max-age=3600' }); res.end(body); }, delay);
}
function serveStatic(req, res, urlPath) {
    let file = path.join(ROOT, decodeURIComponent(urlPath));
    if (!file.startsWith(ROOT)) { res.writeHead(400); res.end(); return; }
    if (!fs.existsSync(file) || fs.statSync(file).isDirectory()) {
        if (path.extname(urlPath)) { res.writeHead(404); res.end(); return; }
        file = path.join(ROOT, 'index.html');
    }
    const ext = path.extname(file);
    const headers = { 'Content-Type': TYPES[ext] || 'application/octet-stream', 'Cache-Control': ext === '.html' ? 'no-cache' : 'public, max-age=600' };
    if ((req.headers['accept-encoding'] || '').includes('br') && fs.existsSync(file + '.br')) {
        headers['Content-Encoding'] = 'br';
        headers['Vary'] = 'Accept-Encoding';
        file += '.br';
    }
    res.writeHead(200, headers);
    fs.createReadStream(file).pipe(res);
}
async function readBody(req) {
    const chunks = [];
    for await (const c of req) chunks.push(c);
    const text = Buffer.concat(chunks).toString('utf8');
    return text ? JSON.parse(text) : {};
}
const cookieUser = req => {
    const m = /(?:^|;\s*)SWSESSION=([^;]+)/.exec(req.headers.cookie || '');
    const id = m && sessions.get(m[1]);
    return id ? users.get(id) : null;
};
const isAdmin = u => u.roles.includes('ADMIN');
const log = [];

const server = http.createServer(async (req, res) => {
    baseHeaders(res);
    const url = new URL(req.url, 'http://localhost');
    const q = url.searchParams;
    // the compact form of a list answers from the list itself (cardRow)
    const rows = url.pathname.endsWith('/rows');
    if (rows) q.set('rows', 'true');
    const p = rows ? url.pathname.slice(0, -'/rows'.length) : url.pathname;
    if (!p.startsWith('/api/')) return serveStatic(req, res, p === '/' ? '/index.html' : p);
    log.push(`${req.method} ${p}${url.search}`);
    try {
        // public
        if (p === '/api/stripwolf/v1/claim' && req.method === 'GET') return json(res, 200, { isClaimed: users.size > 0 });
        if (p === '/api/stripwolf/v1/claim' && req.method === 'POST') {
            if (users.size > 0) return error(res, 400, 'This server has already been claimed', p);
            const email = req.headers['x-komga-email'], password = req.headers['x-komga-password'];
            if (!email || !password) return error(res, 400, 'Email and password required', p);
            return json(res, 200, userDto(addUser(email, password, ['ADMIN', 'FILE_DOWNLOAD', 'PAGE_STREAMING'])));
        }
        // CSRF guard for cookie-authenticated writes
        if (!['GET', 'HEAD'].includes(req.method) && req.headers['x-requested-with'] !== 'XMLHttpRequest') return error(res, 403, 'Missing X-Requested-With', p);

        let user = cookieUser(req);
        const auth = req.headers.authorization;
        if (auth?.startsWith('Basic ')) {
            if (Date.now() < lockedUntil) return json(res, 429, { status: 429, message: 'Too many failed attempts' }, { 'Retry-After': String(Math.ceil((lockedUntil - Date.now()) / 1000)) });
            const [email, ...rest] = Buffer.from(auth.slice(6), 'base64').toString('utf8').split(':');
            const found = [...users.values()].find(u => u.email.toLowerCase() === email.toLowerCase() && u.password === rest.join(':'));
            if (!found) {
                if (++failedLogins >= 5) { lockedUntil = Date.now() + 30000; failedLogins = 0; }
                return error(res, 401, 'Bad credentials', p);
            }
            failedLogins = 0;
            user = found;
            if (p === '/api/stripwolf/v1/users/me') {
                const token = crypto.randomBytes(24).toString('base64url');
                sessions.set(token, user.id);
                res.setHeader('Set-Cookie', `SWSESSION=${token}; Path=/; HttpOnly; SameSite=Strict${q.get('remember-me') === 'true' ? '; Max-Age=2592000' : ''}`);
            }
        }
        if (!user) return error(res, 401, 'Unauthorized', p);
        if (p === '/api/stripwolf/v1/logout' && req.method === 'POST') {
            const m = /(?:^|;\s*)SWSESSION=([^;]+)/.exec(req.headers.cookie || '');
            if (m) sessions.delete(m[1]);
            res.setHeader('Set-Cookie', 'SWSESSION=; Path=/; Max-Age=0; HttpOnly; SameSite=Strict');
            return json(res, 204);
        }
        return await route(req, res, p, q, user);
    } catch (e) {
        console.error(e);
        return error(res, 500, String(e.message), p);
    }
});

async function route(req, res, p, q, user) {
    const M = req.method;
    let m;
    const visSeries = () => series.filter(s => visibleLib(user, s.libraryId));
    const visBooks = () => books.filter(b => visibleLib(user, b.libraryId));
    const findBook = id => books.find(b => b.id === id && visibleLib(user, b.libraryId));
    const findSeries = id => series.find(s => s.id === id && visibleLib(user, s.libraryId));
    const adminOnly = () => { if (!isAdmin(user)) { error(res, 403, 'Forbidden', p); return false; } return true; };

    // users
    if (p === '/api/stripwolf/v1/users/me' && M === 'GET') return json(res, 200, userDto(user));
    if (p === '/api/stripwolf/v1/users/me/password' && M === 'PATCH') { user.password = (await readBody(req)).password; return json(res, 204); }
    if (p === '/api/stripwolf/v1/users/me/api-keys' && M === 'GET') return json(res, 200, [...apiKeys.values()].filter(k => k.userId === user.id).map(k => ({ id: k.id, userId: k.userId, key: '******', comment: k.comment, createdDate: k.created, lastModifiedDate: k.created })));
    if (p === '/api/stripwolf/v1/users/me/api-keys' && M === 'POST') {
        const body = await readBody(req);
        if (!body.comment) return error(res, 400, 'Comment required', p);
        const k = { id: newId('K'), userId: user.id, comment: body.comment, created: now() };
        apiKeys.set(k.id, k);
        return json(res, 200, { id: k.id, userId: user.id, key: crypto.randomBytes(32).toString('hex'), comment: k.comment, createdDate: k.created, lastModifiedDate: k.created });
    }
    if ((m = /^\/api\/stripwolf\/v1\/users\/me\/api-keys\/([^/]+)$/.exec(p)) && M === 'DELETE') { apiKeys.delete(m[1]); return json(res, 204); }
    if (p === '/api/stripwolf/v1/users' && M === 'GET') { if (!adminOnly()) return; return json(res, 200, [...users.values()].map(userDto)); }
    if (p === '/api/stripwolf/v1/users' && M === 'POST') {
        if (!adminOnly()) return;
        const b = await readBody(req);
        if ([...users.values()].some(u => u.email === b.email)) return error(res, 400, 'Email already exists', p);
        return json(res, 201, userDto(addUser(b.email, b.password, b.roles || [], b.sharedLibraries?.all ?? true, b.sharedLibraries?.libraryIds || [])));
    }
    if ((m = /^\/api\/stripwolf\/v1\/users\/([^/]+)$/.exec(p))) {
        if (!adminOnly()) return;
        const u = users.get(m[1]);
        if (!u) return error(res, 404, 'Not found', p);
        if (M === 'DELETE') { users.delete(u.id); return json(res, 204); }
        if (M === 'PATCH') {
            const b = await readBody(req);
            if (b.roles) u.roles = b.roles;
            if (b.sharedLibraries) { u.sharedAll = b.sharedLibraries.all; u.libraryIds = b.sharedLibraries.libraryIds; }
            return json(res, 204);
        }
    }
    if ((m = /^\/api\/stripwolf\/v1\/users\/([^/]+)\/password$/.exec(p)) && M === 'PATCH') { if (!adminOnly()) return; users.get(m[1]).password = (await readBody(req)).password; return json(res, 204); }

    if (p === '/api/stripwolf/v1/actuator/info') return json(res, 200, { build: { version: '0.1.0-mock' } });
    if (p === '/api/stripwolf/v1/capabilities') return json(res, 200, { server: 'StripWolf', version: '0.1.0-mock', api: 1, features: ['sync', 'librarySeries', 'thumbnailBatch', 'readProgressBatch'] });

    // libraries
    if (p === '/api/stripwolf/v1/libraries' && M === 'GET') return json(res, 200, libraries.filter(l => visibleLib(user, l.id)).map(libraryDto));
    if (p === '/api/stripwolf/v1/libraries' && M === 'POST') {
        if (!adminOnly()) return;
        const b = await readBody(req);
        if (!b.name || !b.root?.startsWith('/')) return error(res, 400, 'Root must be an absolute path', p);
        const l = { id: newId('L'), name: b.name, root: b.root, scanInterval: b.scanInterval, exclusions: b.scanDirectoryExclusions, oneshotsDirectory: b.oneshotsDirectory };
        libraries.push(l);
        return json(res, 200, libraryDto(l));
    }
    if ((m = /^\/api\/stripwolf\/v1\/libraries\/([^/]+)$/.exec(p))) {
        const l = libraries.find(x => x.id === m[1]);
        if (!l) return error(res, 404, '', p);
        if (M === 'GET') return json(res, 200, libraryDto(l));
        if (!adminOnly()) return;
        if (M === 'DELETE') { libraries.splice(libraries.indexOf(l), 1); return json(res, 204); }
        if (M === 'PATCH') {
            const b = await readBody(req);
            if (b.name) l.name = b.name; if (b.root) l.root = b.root; if (b.scanInterval) l.scanInterval = b.scanInterval;
            if ('scanDirectoryExclusions' in b) l.exclusions = b.scanDirectoryExclusions || [];
            if ('oneshotsDirectory' in b) l.oneshotsDirectory = b.oneshotsDirectory;
            return json(res, 204);
        }
    }
    if ((m = /^\/api\/stripwolf\/v1\/libraries\/([^/]+)\/(scan|analyze|metadata\/refresh|empty-trash)$/.exec(p)) && M === 'POST') { if (!adminOnly()) return; return json(res, 202); }

    // referential
    if ((m = /^\/api\/stripwolf\/v1\/(genres|tags\/series|tags|publishers|languages|age-ratings)$/.exec(p))) {
        const lib = q.get('library_id');
        const ss = visSeries().filter(s => !lib || s.libraryId === lib);
        const set = new Set();
        for (const s of ss) {
            if (m[1] === 'genres') s.genres.forEach(g => set.add(g));
            else if (m[1].startsWith('tags')) s.tags.forEach(t => set.add(t));
            else if (m[1] === 'publishers') set.add(s.publisher);
            else if (m[1] === 'languages') set.add(s.language);
            else set.add(s.ageRating == null ? 'None' : String(s.ageRating));
        }
        return json(res, 200, [...set].filter(Boolean).sort());
    }

    // series
    if (p === '/api/stripwolf/v1/series/list' && M === 'POST') {
        const b = await readBody(req);
        let list = visSeries().filter(s => matches(b.condition, s, 'series', user) && fullText(b.fullTextSearch, s.title)).map(s => seriesDto(s, user));
        list = sortList(list, q.getAll('sort').length ? q : new URLSearchParams('sort=metadata.titleSort,asc'), 'series');
        return json(res, 200, pageOf(list, q));
    }
    if (p === '/api/stripwolf/v1/series/list/alphabetical-groups' && M === 'POST') {
        const b = await readBody(req);
        const counts = new Map();
        for (const s of visSeries().filter(s => matches(b.condition, s, 'series', user) && fullText(b.fullTextSearch, s.title))) {
            const g = s.titleSort[0].toLowerCase();
            counts.set(g, (counts.get(g) || 0) + 1);
        }
        return json(res, 200, [...counts.entries()].sort((a, b) => a[0] < b[0] ? -1 : 1).map(([group, count]) => ({ group, count })));
    }
    if (p === '/api/stripwolf/v1/series/new' || p === '/api/stripwolf/v1/series/updated' || p === '/api/stripwolf/v1/series/latest') {
        const key = p.endsWith('new') ? 'created' : 'lastModified';
        const list = visSeries().map(s => seriesDto(s, user)).sort((a, b) => a[key] < b[key] ? 1 : -1);
        return json(res, 200, pageOf(list, q));
    }
    if ((m = /^\/api\/stripwolf\/v1\/series\/([^/]+)$/.exec(p)) && M === 'GET') { const s = findSeries(m[1]); return s ? json(res, 200, seriesDto(s, user)) : error(res, 404, '', p); }
    if ((m = /^\/api\/stripwolf\/v1\/series\/([^/]+)\/book-rows$/.exec(p))) {
        const rows = visBooks().filter(b => b.seriesId === m[1]).map(b => bookDto(b, user)).sort((a, b) => a.number - b.number).map(b => ({
            id: b.id, number: b.metadata.number, numberSort: b.metadata.numberSort, title: b.metadata.title, pages: b.media.pagesCount, mediaStatus: b.media.status,
            releaseDate: b.metadata.releaseDate, readPage: b.readProgress?.page ?? null, completed: !!b.readProgress?.completed, deleted: false, coverETag: b.thumbnailId }));
        return json(res, 200, { seriesId: m[1], books: rows });
    }
    if ((m = /^\/api\/stripwolf\/v1\/series\/([^/]+)\/books$/.exec(p))) {
        const list = visBooks().filter(b => b.seriesId === m[1]).map(b => bookDto(b, user)).sort((a, b) => a.number - b.number);
        return json(res, 200, pageOf(list, q));
    }
    if ((m = /^\/api\/stripwolf\/v1\/series\/([^/]+)\/collections$/.exec(p))) return json(res, 200, collections.filter(c => c.seriesIds.includes(m[1])).map(collectionDto));
    if ((m = /^\/api\/stripwolf\/v1\/series\/([^/]+)\/thumbnail$/.exec(p))) { const s = findSeries(m[1]); return s ? svg(res, coverSvg(s.title, s.publisher)) : error(res, 404, '', p); }
    if ((m = /^\/api\/stripwolf\/v1\/series\/([^/]+)\/read-progress$/.exec(p))) {
        for (const b of visBooks().filter(b => b.seriesId === m[1])) {
            if (M === 'POST') setProgress(user.id, b.id, b.pagesCount, true); else progress.delete(`${user.id}:${b.id}`);
        }
        return json(res, 204);
    }
    if ((m = /^\/api\/stripwolf\/v1\/series\/([^/]+)\/metadata$/.exec(p)) && M === 'PATCH') {
        if (!adminOnly()) return;
        const s = findSeries(m[1]);
        const b = await readBody(req);
        for (const k of ['status', 'title', 'titleSort', 'summary', 'publisher', 'language']) if (b[k] != null) s[k] = b[k];
        for (const k of ['readingDirection', 'ageRating', 'genres', 'tags', 'totalBookCount', 'links', 'alternateTitles']) if (k in b) s[k] = b[k] ?? (Array.isArray(s[k]) ? [] : k === 'readingDirection' ? '' : null);
        for (const k of Object.keys(b)) if (k.endsWith('Lock') && b[k] != null) s.locks[k.slice(0, -4)] = b[k];
        s.lastModified = now();
        return json(res, 204);
    }

    // books
    if (p === '/api/stripwolf/v1/books/list' && M === 'POST') {
        const b = await readBody(req);
        let list = visBooks().filter(x => matches(b.condition, x, 'book', user) && fullText(b.fullTextSearch, x.title + ' ' + series.find(s => s.id === x.seriesId).title)).map(x => bookDto(x, user));
        list = sortList(list, q, 'book');
        return json(res, 200, pageOf(list, q));
    }
    if (p === '/api/stripwolf/v1/books/latest') return json(res, 200, pageOf(visBooks().map(b => bookDto(b, user)).sort((a, b) => a.created < b.created ? 1 : -1), q));
    if (p === '/api/stripwolf/v1/books/ondeck') {
        // first unread book of series where the previous book is completed and nothing is in progress
        const out = [];
        for (const s of visSeries()) {
            const bs = books.filter(b => b.seriesId === s.id).sort((a, b) => a.number - b.number);
            const prog = bs.map(b => progress.get(`${user.id}:${b.id}`));
            if (prog.some(x => x && !x.completed) || !prog.some(x => x?.completed)) continue;
            const idx = prog.findIndex(x => !x);
            if (idx > 0 && prog[idx - 1]?.completed) out.push(bookDto(bs[idx], user));
        }
        return json(res, 200, pageOf(out, q));
    }
    if ((m = /^\/api\/stripwolf\/v1\/books\/([^/]+)$/.exec(p)) && M === 'GET') { const b = findBook(m[1]); return b ? json(res, 200, bookDto(b, user)) : error(res, 404, '', p); }
    if ((m = /^\/api\/stripwolf\/v1\/books\/([^/]+)\/overview$/.exec(p))) {
        const b = findBook(m[1]);
        if (!b) return error(res, 404, '', p);
        const list = readlists.find(r => r.id === q.get('readlist_id'));
        const order = list ? list.bookIds : books.filter(x => x.seriesId === b.seriesId).sort((x, y) => x.number - y.number).map(x => x.id);
        const at = order.indexOf(b.id);
        return json(res, 200, {
            book: bookDto(b, user), seriesMetadata: seriesDto(series.find(s => s.id === b.seriesId), user).metadata,
            previousId: order[at - 1] ?? null, nextId: order[at + 1] ?? null,
            readLists: readlists.filter(r => r.bookIds.includes(b.id)).map(r => ({ id: r.id, name: r.name })), bookmarks: [], marks: [],
            cover: { page: 1, mode: 'AUTOMATIC', crop: null, automaticCrop: null }, conversion: null, file: null, supersedesTitle: null, supersededByTitle: null,
        });
    }
    if (/^\/api\/stripwolf\/v1\/admin\/books\/[^/]+\/overview$/.test(p)) return json(res, 200, { isbnLookup: null, barcode: null, ocr: null, fileDetails: null });
    if ((m = /^\/api\/stripwolf\/v1\/books\/([^/]+)\/(next|previous)$/.exec(p))) {
        const b = findBook(m[1]);
        if (!b) return error(res, 404, '', p);
        const sib = books.find(x => x.seriesId === b.seriesId && x.number === b.number + (m[2] === 'next' ? 1 : -1));
        return sib ? json(res, 200, bookDto(sib, user)) : error(res, 404, '', p);
    }
    if ((m = /^\/api\/stripwolf\/v1\/books\/([^/]+)\/pages$/.exec(p))) {
        const b = findBook(m[1]);
        if (!b) return error(res, 404, '', p);
        if (b.status !== 'READY') return error(res, 400, 'Book is not ready', p);
        return json(res, 200, pagesOf.get(b.id).map(x => ({ number: x.number, fileName: `${String(x.number).padStart(3, '0')}.jpg`, mediaType: x.mediaType, width: x.width, height: x.height, sizeBytes: 400000, size: '390.6 KiB' })));
    }
    if ((m = /^\/api\/stripwolf\/v1\/books\/([^/]+)\/pages\/(\d+)(\/thumbnail)?$/.exec(p))) {
        const b = findBook(m[1]);
        const n = Number(m[2]);
        const pg = b && pagesOf.get(b.id)[n - 1];
        if (!pg) return error(res, 404, '', p);
        if (pg.mediaType === 'image/tiff' && !m[3] && q.get('convert') !== 'jpeg') return error(res, 400, 'TIFF needs convert=jpeg in a browser', p);
        // page 13 of every book fails on the first try (exercises the retry button)
        if (n === 13 && !m[3] && !q.get('retry')) return error(res, 500, 'simulated failure', p);
        if (m[3]) return svg(res, pageSvg(b.title, n, pg.width, pg.height, 150));
        return svg(res, pageSvg(b.title, n, pg.width, pg.height), 60);
    }
    if ((m = /^\/api\/stripwolf\/v1\/books\/([^/]+)\/thumbnails$/.exec(p))) {
        // every mock cover is generated from page 1 (the book page shows that page full size)
        const b = findBook(m[1]);
        return b ? json(res, 200, [{ id: 'T' + b.id, bookId: b.id, type: 'GENERATED', selected: true, mediaType: 'image/jpeg', fileSize: 20000, width: 300, height: 450 }]) : error(res, 404, '', p);
    }
    if ((m = /^\/api\/stripwolf\/v1\/books\/([^/]+)\/thumbnail$/.exec(p))) { const b = findBook(m[1]); return b ? svg(res, coverSvg(series.find(s => s.id === b.seriesId).title, b.title)) : error(res, 404, '', p); }
    if ((m = /^\/api\/stripwolf\/v1\/books\/([^/]+)\/file$/.exec(p))) {
        if (!user.roles.includes('FILE_DOWNLOAD')) return error(res, 403, '', p);
        res.writeHead(200, { 'Content-Type': 'application/zip', 'Content-Disposition': 'attachment; filename="mock.cbz"' });
        return res.end('PK mock');
    }
    if ((m = /^\/api\/stripwolf\/v1\/books\/([^/]+)\/read-progress$/.exec(p))) {
        const b = findBook(m[1]);
        if (!b) return error(res, 404, '', p);
        if (M === 'DELETE') { progress.delete(`${user.id}:${b.id}`); return json(res, 204); }
        const body = await readBody(req);
        if (!((body.page > 0) || body.completed === true)) return error(res, 400, 'page must be specified if completed is false or null', p);
        setProgress(user.id, b.id, body.completed && !body.page ? b.pagesCount : body.page, !!body.completed);
        console.log(`progress ${b.title}: page ${body.page} completed ${body.completed}`);
        return json(res, 204);
    }
    if ((m = /^\/api\/stripwolf\/v1\/books\/([^/]+)\/readlists$/.exec(p))) return json(res, 200, readlists.filter(r => r.bookIds.includes(m[1])).map(readListDto));
    if ((m = /^\/api\/stripwolf\/v1\/books\/([^/]+)\/metadata$/.exec(p)) && M === 'PATCH') {
        if (!adminOnly()) return;
        const b = findBook(m[1]);
        const body = await readBody(req);
        if (body.title != null) b.title = body.title;
        for (const k of ['summary', 'releaseDate', 'authors', 'tags', 'isbn', 'links']) if (k in body) b[k] = body[k] ?? (k === 'summary' || k === 'isbn' ? '' : k === 'releaseDate' ? null : []);
        for (const k of Object.keys(body)) if (k.endsWith('Lock') && body[k] != null) b.locks[k.slice(0, -4)] = body[k];
        return json(res, 204);
    }

    // collections
    if (p === '/api/stripwolf/v1/collections' && M === 'GET') {
        const s = (q.get('search') || '').toLowerCase();
        return json(res, 200, pageOf(collections.filter(c => c.name.toLowerCase().includes(s)).sort((a, b) => a.name.localeCompare(b.name)).map(collectionDto), q));
    }
    if (p === '/api/stripwolf/v1/collections' && M === 'POST') {
        const b = await readBody(req);
        if (collections.some(c => c.name === b.name)) return error(res, 400, 'Collection name already exists', p);
        const c = { id: newId('C'), name: b.name, ordered: !!b.ordered, seriesIds: b.seriesIds || [], created: now(), lastModified: now() };
        collections.push(c);
        return json(res, 200, collectionDto(c));
    }
    if ((m = /^\/api\/stripwolf\/v1\/collections\/([^/]+)(\/series|\/thumbnail)?$/.exec(p))) {
        const c = collections.find(x => x.id === m[1]);
        if (!c) return error(res, 404, '', p);
        if (m[2] === '/thumbnail') return svg(res, coverSvg(c.name, `${c.seriesIds.length} series`));
        if (m[2] === '/series') return json(res, 200, pageOf(c.seriesIds.map(id => findSeries(id)).filter(Boolean).map(s => seriesDto(s, user)), q));
        if (M === 'GET') return json(res, 200, collectionDto(c));
        if (M === 'DELETE') { collections.splice(collections.indexOf(c), 1); return json(res, 204); }
        if (M === 'PATCH') { const b = await readBody(req); if (b.name != null) c.name = b.name; if (b.ordered != null) c.ordered = b.ordered; if (b.seriesIds != null) c.seriesIds = b.seriesIds; c.lastModified = now(); return json(res, 204); }
    }
    // read lists
    if (p === '/api/stripwolf/v1/readlists' && M === 'GET') {
        const s = (q.get('search') || '').toLowerCase();
        return json(res, 200, pageOf(readlists.filter(r => r.name.toLowerCase().includes(s)).map(readListDto), q));
    }
    if (p === '/api/stripwolf/v1/readlists' && M === 'POST') {
        const b = await readBody(req);
        const r = { id: newId('R'), name: b.name, summary: b.summary || '', ordered: b.ordered ?? true, bookIds: b.bookIds || [], created: now(), lastModified: now() };
        readlists.push(r);
        return json(res, 200, readListDto(r));
    }
    if ((m = /^\/api\/stripwolf\/v1\/readlists\/([^/]+)\/books\/([^/]+)\/(next|previous)$/.exec(p))) {
        const r = readlists.find(x => x.id === m[1]);
        const i = r ? r.bookIds.indexOf(m[2]) : -1;
        const id = i < 0 ? null : r.bookIds[i + (m[3] === 'next' ? 1 : -1)];
        return id ? json(res, 200, bookDto(findBook(id), user)) : error(res, 404, '', p);
    }
    if ((m = /^\/api\/stripwolf\/v1\/readlists\/([^/]+)(\/books|\/thumbnail)?$/.exec(p))) {
        const r = readlists.find(x => x.id === m[1]);
        if (!r) return error(res, 404, '', p);
        if (m[2] === '/thumbnail') return svg(res, coverSvg(r.name, `${r.bookIds.length} books`));
        if (m[2] === '/books') return json(res, 200, pageOf(r.bookIds.map(id => findBook(id)).filter(Boolean).map(b => bookDto(b, user)), q));
        if (M === 'GET') return json(res, 200, readListDto(r));
        if (M === 'DELETE') { readlists.splice(readlists.indexOf(r), 1); return json(res, 204); }
        if (M === 'PATCH') { const b = await readBody(req); for (const k of ['name', 'summary', 'ordered', 'bookIds']) if (b[k] != null) r[k] = b[k]; r.lastModified = now(); return json(res, 204); }
    }
    return error(res, 404, 'Mock: no such route', p);
}

server.listen(PORT, () => console.log(`StripWolf mock on http://localhost:${PORT} (root ${ROOT}, ${series.length} series, ${books.length} books, claimed=${CLAIMED})`));
process.on('SIGTERM', () => { fs.writeFileSync('/tmp/mock-requests.log', log.join('\n')); process.exit(0); });
