// Small browser helpers for the Blazor UI (imported as an ES module through JS interop).

/* The full-size view shows its cover (.book-front, .viewer-fit) as large as the screen allows, also a small thumbnail before the page
   is there. CSS can only shrink a picture into a space, so its width / height goes into --aspect on the picture's parent. */
function fitAspect(element, width, height) {
    if (width > 0 && height > 0) element.parentElement?.style.setProperty('--aspect', String(width / height));
}

/* A book's covers are the same size, their scans seldom: one is cropped tighter or holds the spine. A back cover of about the front's
   shape fills the back (data-fills: its edges beyond the front's shape are cut, at most this share of it), so it is as large as the
   book's sides. A picture of quite another shape stays whole on the plain back. */
const backCutShare = 0.15;
function fitBack(img) {
    const front = Number(img.closest('.viewer-book')?.style.getPropertyValue('--aspect'));
    const ratio = front * img.naturalHeight / img.naturalWidth;
    img.toggleAttribute('data-fills', ratio > 0 && 1 - Math.min(ratio, 1 / ratio) <= backCutShare);
}

/* The book page's 3D book (.book-3d, and the full-size one in ImageViewer: .book-front) needs the cover's shape, which only the loaded image knows: an upright cover becomes a book,
   a wide one (a wrap-around scan of back and front, a landscape album) stays flat. Load events don't bubble, so one capturing
   listener sees every cover; the attribute is the browser's own, Blazor never renders it, so a re-render keeps it and a new src
   sets it again. The module is loaded before the book page renders (the page reads its preferences through it first). */
document.addEventListener('load', e => {
    const img = e.target;
    if (img instanceof HTMLImageElement && img.matches('.book-front, .viewer-fit')) {
        fitAspect(img, img.naturalWidth, img.naturalHeight);
    }
    if (img instanceof HTMLImageElement && img.matches('.book-back > img')) {
        fitBack(img);
    }
    if (img instanceof HTMLImageElement
        && (img.parentElement?.parentElement?.classList.contains('book-3d') || img.classList.contains('book-front'))) {
        img.dataset.shape = img.naturalHeight >= img.naturalWidth ? 'upright' : 'wide';
        sideColour(img.parentElement, img, 0, 0, img.naturalWidth, img.naturalHeight);
    }
}, true);

/* A 3D book without a scanned spine closes that side (.cover-side, .book-side) in the colour of the front cover's edge next to it
   (the left edge, the right one for a right-to-left book: .rtl): the average of a strip 3 % wide, a little darker, into
   --side-colour on the book through the CSSOM. The cover is drawn into a tiny canvas; a failure keeps the dark grey. */
function sideColour(book, source, sx, sy, sw, sh) {
    if (!book || sw < 4 || sh < 4) return;
    try {
        const strip = Math.max(1, sw * 0.03);
        const left = book.closest('.rtl') ? sx + sw - strip : sx;
        const canvas = document.createElement('canvas');
        canvas.width = 1; canvas.height = 24;
        const context = canvas.getContext('2d', { willReadFrequently: true });
        context.drawImage(source, left, sy, strip, sh, 0, 0, 1, 24);
        const data = context.getImageData(0, 0, 1, 24).data;
        let r = 0, g = 0, b = 0;
        for (let i = 0; i < data.length; i += 4) { r += data[i]; g += data[i + 1]; b += data[i + 2]; }
        const n = data.length / 4, shade = 0.8;
        book.style.setProperty('--side-colour', `rgb(${Math.round(r / n * shade)} ${Math.round(g / n * shade)} ${Math.round(b / n * shade)})`);
    } catch {
        // a picture the canvas may not read: the side stays dark grey
    }
}

/* Parts of a page drawn into canvases: a wrap-around cover scan's front, spine and back for the 3D book (Components/PagePart).
   A canvas and not a cropped img, because the CSP allows no style attributes and a canvas keeps an image's sizing (its width and
   height attributes are the part's pixel size). Each page is fetched once for its parts: the last few stay decoded (a page and its thumbnail each). */
const partImages = new Map();
function partImage(src) {
    let image = partImages.get(src);
    if (!image) {
        image = new Promise((resolve, reject) => {
            const img = new Image();
            img.onload = () => resolve(img);
            img.onerror = () => reject(new Error('page'));
            img.src = src;
        });
        partImages.set(src, image);
        image.catch(() => partImages.delete(src));
        while (partImages.size > 6) partImages.delete(partImages.keys().next().value);
    }
    return image;
}

/** Draws the part (fractions of the page) of the image at src into the canvas, scaled to its size; false when the page failed. With
    a preview (a small picture of the same page, such as its thumbnail) the part is drawn from it first, when it comes before the
    page, so a large scan shows at once, sharper once it is loaded. partPreview is a small picture of the part alone (the cover
    thumbnail for the front), drawn when it comes before both. */
export async function paintPart(canvas, src, left, top, width, height, preview, partPreview) {
    if (canvas.classList.contains('book-front')) fitAspect(canvas, canvas.width, canvas.height);
    const draw = (img, left, top, width, height) => {
        const w = img.naturalWidth, h = img.naturalHeight;
        const context = canvas.getContext('2d');
        context.clearRect(0, 0, canvas.width, canvas.height);
        context.drawImage(img, left * w, top * h, Math.max(1, width * w), Math.max(1, height * h), 0, 0, canvas.width, canvas.height);
        if (canvas.classList.contains('book-front')) sideColour(canvas.parentElement, canvas, 0, 0, canvas.width, canvas.height);
    };
    const page = partImage(src);
    let previewed = false, done = false;
    if (partPreview) {
        partImage(partPreview).then(img => { if (!done && !previewed) draw(img, 0, 0, 1, 1); }, () => { });
    }
    if (preview && preview !== src) {
        partImage(preview).then(img => {
            if (done) return;
            previewed = true;
            draw(img, left, top, width, height);
        }, () => { });
    }
    try {
        draw(await page, left, top, width, height);
        return true;
    } catch {
        return false;
    } finally {
        done = true;
    }
}

/* The full-size view's turning book (ImageViewer) is sized by the Formats package's BookCovers rules, shared with the StripWolf app:
   the cover at rest takes at most --fit-w of the width and --fit-h of the height, and it is seen from --view-distance book widths.
   The book's width is the shown cover's, which only the layout knows: a ResizeObserver puts it into --book-w on the stage (the
   perspective and the thickness use it). Blazor renders no style, so a re-render keeps these. */
export function turningBook(root) {
    const sizer = new ResizeObserver(entries => {
        for (const entry of entries) {
            entry.target.parentElement?.style.setProperty('--book-w', entry.target.offsetWidth + 'px');
        }
    });
    const observed = new Set();
    const find = () => {
        for (const book of root.querySelectorAll('.viewer-book')) {
            if (!observed.has(book)) {
                observed.add(book);
                sizer.observe(book);
            }
        }
    };
    const changes = new MutationObserver(find);
    changes.observe(root, { childList: true, subtree: true });
    find();
    return {
        fit(widthShare, heightShare, viewDistance) {
            root.style.setProperty('--fit-w', String(widthShare));
            root.style.setProperty('--fit-h', String(heightShare));
            root.style.setProperty('--view-distance', String(viewDistance));
        },
        dispose() {
            changes.disconnect();
            sizer.disconnect();
        }
    };
}

/* The 3D book turns with the pointer (.book-3d .cover-art on the book page, .viewer-book in the full-size view): the mouse's place
   over it turns the side it is nearest to towards the reader (the middle faces the front, the left edge shows the left side: the
   spine of a wrap-around scan), leaving it lets the book rest again; a finger or pen dragged sideways turns it and it stays where
   it was left, and such a drag is no click (it neither opens the cover nor turns the book over). The angle goes into --turn
   through the CSSOM (the CSP allows no style attributes); Blazor never renders style or data-turning, so a re-render keeps them. */
const bookSelector = '.book-3d .cover-art, .viewer-book';
// the mouse turns the book while it is over the book's box, which does not turn (the turning book would slip away under a resting
// mouse and end the turn)
const bookAreaSelector = '.book-3d, .viewer-stage';
function bookIn(area) {
    return area ? area.querySelector(':scope > .cover-art, :scope > .viewer-book') : null;
}
const mouseTurn = 55, dragDegreesPerPixel = 0.6, dragTurn = 75;
let hovered = null, drag = null, swallowClick = false, slowUntil = 0;
function bookCentre(book) {
    const box = book.parentElement.getBoundingClientRect();
    return { x: box.left + box.width / 2, half: Math.max(1, book.offsetWidth / 2) };
}
function setTurn(book, degrees) {
    book.style.setProperty('--turn', degrees.toFixed(1) + 'deg');
    // while the book turns over (a click) it keeps its slow turn, so the pointer does not rush it
    if (Date.now() >= slowUntil) book.dataset.turning = '';
}
function restBook(book) {
    book.style.removeProperty('--turn');
    delete book.dataset.turning;
}
function currentTurn(book) {
    const value = parseFloat(book.style.getPropertyValue('--turn'));
    return Number.isFinite(value) ? value : parseFloat(getComputedStyle(book).getPropertyValue('--tilt')) || 0;
}
document.addEventListener('pointermove', e => {
    if (e.pointerType === 'mouse') {
        const book = bookIn(e.target instanceof Element ? e.target.closest(bookAreaSelector) : null);
        if (hovered && hovered !== book) restBook(hovered);
        hovered = book;
        if (book) {
            const { x, half } = bookCentre(book);
            setTurn(book, Math.max(-1, Math.min(1, (e.clientX - x) / half)) * -mouseTurn);
        }
    } else if (drag && drag.id === e.pointerId) {
        const dx = e.clientX - drag.x;
        if (Math.abs(dx) > 8) drag.moved = true;
        if (drag.moved) setTurn(drag.book, Math.max(-dragTurn, Math.min(dragTurn, drag.start + dx * dragDegreesPerPixel)));
    }
}, { passive: true });
document.addEventListener('pointerdown', e => {
    const book = e.pointerType !== 'mouse' && e.target instanceof Element ? e.target.closest(bookSelector) : null;
    drag = book ? { id: e.pointerId, book, x: e.clientX, start: currentTurn(book), moved: false } : null;
}, { passive: true });
function endDrag(e) {
    if (drag && drag.id === e.pointerId) {
        if (drag.moved) {
            delete drag.book.dataset.turning;
            swallowClick = true;
            setTimeout(() => { swallowClick = false; }, 400);
        }
        drag = null;
    }
}
document.addEventListener('pointerup', endDrag, { passive: true });
document.addEventListener('pointercancel', endDrag, { passive: true });
document.addEventListener('pointerout', e => {
    if (e.pointerType === 'mouse' && hovered && !(e.relatedTarget instanceof Node && hovered.parentElement.contains(e.relatedTarget))) {
        restBook(hovered);
        hovered = null;
    }
}, { passive: true });
window.addEventListener('click', e => {
    if (!(e.target instanceof Element)) return;
    if (swallowClick && e.target.closest(bookSelector)) {
        swallowClick = false;
        e.preventDefault();
        e.stopPropagation();
    } else if (e.target.closest('.viewer-book, .viewer-turn')) {
        slowUntil = Date.now() + 900;
        document.querySelectorAll('.viewer-book').forEach(book => delete book.dataset.turning);
    }
}, true);

export function getItem(key) {
    try { return localStorage.getItem(key); } catch { return null; }
}

export function setItem(key, value) {
    try { localStorage.setItem(key, value); } catch { /* full or blocked: preferences are optional */ }
}

/** "light" or "dark": the explicit choice, else the system preference */
export function getTheme() {
    const explicit = document.documentElement.getAttribute('data-theme');
    if (explicit === 'light' || explicit === 'dark') return explicit;
    return window.matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark';
}

export function setTheme(theme) {
    document.documentElement.setAttribute('data-theme', theme);
    setItem('sw.theme', theme);
    const meta = document.querySelector('meta[name="theme-color"]');
    if (meta) meta.setAttribute('content', theme === 'light' ? '#f6f6f8' : '#121216');
}

// The names of languages ('nl', 'pt-BR') in the UI language; a code without a name stays as it is
export function languageNames(ui, codes) {
    const names = new Intl.DisplayNames([ui], { type: 'language', fallback: 'none' });
    return codes.map(code => {
        try {
            return names.of(code.replace('_', '-')) || code;
        } catch (e) {
            return code; // not a language code
        }
    });
}

// Stores the UI language for this device ('' = the browser's) and reloads: Blazor starts in it (js/language.js)
export function setLanguage(code) {
    try {
        if (code) localStorage.setItem('sw.language', code); else localStorage.removeItem('sw.language');
    } catch (e) {
        // storage blocked: nothing to remember
    }
    location.reload();
}

export async function copyText(text) {
    try {
        await navigator.clipboard.writeText(text);
        return true;
    } catch {
        // navigator.clipboard needs a secure context (HTTPS, localhost): on http://nas:25600 fall back to the old copy command
        return copyWithSelection(text);
    }
}

function copyWithSelection(text) {
    const area = document.createElement('textarea');
    area.value = text;
    area.setAttribute('readonly', '');
    area.style.position = 'fixed';
    area.style.opacity = '0';
    document.body.appendChild(area);
    const active = document.activeElement;
    try {
        area.select();
        return document.execCommand('copy');
    } catch {
        return false;
    } finally {
        area.remove();
        if (active && active.focus) active.focus({ preventScroll: true });
    }
}

/** False on plain HTTP other than localhost: what the browser sends there (passwords, session cookie) is not encrypted */
export function isSecureContext() {
    return window.isSecureContext === true;
}

/** Scrolls an option of a list (pill input) into view inside its list, without moving the focus */
export function scrollOptionIntoView(id) {
    const el = document.getElementById(id);
    if (el) el.scrollIntoView({ block: 'nearest' });
}

/** Scrolls a horizontal shelf by most of its width */
export function scrollShelf(el, direction) {
    if (el) el.scrollBy({ left: direction * el.clientWidth * 0.85, behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth' });
}

/** Calls dotnet.LoadMore() whenever the sentinel element comes near the viewport (infinite scroll), or, sideways, near the right end
    of what its parent (a row that scrolls sideways) shows */
export function observeSentinel(el, dotnet, sideways) {
    const observer = new IntersectionObserver(entries => {
        if (entries.some(e => e.isIntersecting)) {
            dotnet.invokeMethodAsync('LoadMore').catch(() => { });
        }
    }, sideways ? { root: el.parentElement, rootMargin: '0px 1200px' } : { rootMargin: '1200px 0px' });
    observer.observe(el);
    return {
        dispose() { observer.disconnect(); },
        // re-check after new content: the sentinel may still be visible
        recheck() { observer.unobserve(el); observer.observe(el); }
    };
}

/** Closes on Escape and keeps Tab inside a dialog while it is open */
export function trapFocus(el, dotnet) {
    const previous = document.activeElement;
    const selector = 'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';
    const first = el.querySelector('[autofocus]') || el.querySelector(selector);
    if (first) first.focus();
    const onKey = e => {
        if (e.key === 'Escape') {
            if (e.defaultPrevented) return; // a control inside used it, such as an open pill list
            e.preventDefault();
            dotnet.invokeMethodAsync('Close').catch(() => { });
            return;
        }
        if (e.key !== 'Tab') return;
        const items = [...el.querySelectorAll(selector)].filter(i => i.offsetParent !== null);
        if (items.length === 0) return;
        const a = items[0], b = items[items.length - 1];
        if (e.shiftKey && document.activeElement === a) { e.preventDefault(); b.focus(); }
        else if (!e.shiftKey && document.activeElement === b) { e.preventDefault(); a.focus(); }
    };
    el.addEventListener('keydown', onKey);
    return {
        dispose() {
            el.removeEventListener('keydown', onKey);
            if (previous && previous.focus) previous.focus();
        }
    };
}

/** Global "/" shortcut focuses the search box */
export function installSearchShortcut(selector) {
    document.addEventListener('keydown', e => {
        if (e.key !== '/' || e.ctrlKey || e.metaKey || e.altKey) return;
        const t = e.target;
        if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
        if (document.querySelector('.reader')) return;
        const el = document.querySelector(selector);
        if (el) { e.preventDefault(); el.focus(); }
    });
}

/**
 * Selection mode of a grid page: a long press (touch or pen) on a card with data-select-id calls dotnet.LongPress(id) instead of
 * opening the card or its context menu; Escape calls dotnet.Escape() unless a dialog is open.
 */
export function installSelection(dotnet) {
    let timer = 0, startX = 0, startY = 0, swallowUntil = 0;
    // the card or row last pressed and where it was: the selection bar opens above it and must not push it away
    let pressed = null, pressedTop = 0;
    const cancel = () => { if (timer) { clearTimeout(timer); timer = 0; } };
    const onDown = e => {
        // a new touch: the click of an earlier long press can no longer come
        swallowUntil = 0;
        pressed = e.target.closest && e.target.closest('[data-select-id], .book-search-table tr');
        pressedTop = pressed ? pressed.getBoundingClientRect().top : 0;
        if (e.pointerType === 'mouse' || !e.isPrimary) return;
        const card = e.target.closest && e.target.closest('[data-select-id]');
        if (!card) return;
        cancel();
        startX = e.clientX; startY = e.clientY;
        const id = card.getAttribute('data-select-id');
        timer = setTimeout(() => {
            timer = 0;
            swallowUntil = Date.now() + 1500;
            if (navigator.vibrate) { try { navigator.vibrate(12); } catch { } }
            dotnet.invokeMethodAsync('LongPress', id).catch(() => { });
        }, 450);
    };
    const onMove = e => { if (timer && Math.hypot(e.clientX - startX, e.clientY - startY) > 10) cancel(); };
    const swallow = e => {
        if (Date.now() < swallowUntil) {
            e.preventDefault();
            e.stopImmediatePropagation();
            if (e.type === 'click') swallowUntil = 0;
        }
    };
    const onContext = e => { if (timer || Date.now() < swallowUntil) { e.preventDefault(); } };
    const onKey = e => {
        pressed = null;
        if (e.key !== 'Escape' || document.querySelector('.modal')) return;
        dotnet.invokeMethodAsync('Escape').catch(() => { });
    };
    window.addEventListener('pointerdown', onDown, true);
    window.addEventListener('pointermove', onMove, true);
    window.addEventListener('pointerup', cancel, true);
    window.addEventListener('pointercancel', cancel, true);
    window.addEventListener('scroll', cancel, true);
    window.addEventListener('click', swallow, true);
    window.addEventListener('contextmenu', onContext, true);
    document.addEventListener('keydown', onKey);
    return {
        // the bar just opened: scroll by what it moved the pressed card, so the next click lands on the card the user sees there
        keepCardInPlace() {
            if (pressed && pressed.isConnected) {
                window.scrollBy({ top: pressed.getBoundingClientRect().top - pressedTop, behavior: 'instant' });
            }
            pressed = null;
        },
        dispose() {
            cancel();
            window.removeEventListener('pointerdown', onDown, true);
            window.removeEventListener('pointermove', onMove, true);
            window.removeEventListener('pointerup', cancel, true);
            window.removeEventListener('pointercancel', cancel, true);
            window.removeEventListener('scroll', cancel, true);
            window.removeEventListener('click', swallow, true);
            window.removeEventListener('contextmenu', onContext, true);
            document.removeEventListener('keydown', onKey);
        }
    };
}

// ---------- scroll memory (back to where you were) and the floating scroll buttons ----------

const reduceMotion = () => matchMedia('(prefers-reduced-motion: reduce)').matches;
/**
 * Where the window was scrolled when the user last left each page (path + query), the newest 100 pages: the scroll position and
 * the anchor, the first item of the page's list ([data-anchor], e.g. a series or book card) still on screen with its distance from
 * the top of the window. Coming back, the anchor puts the user back at the same item even when the page above it is not laid out
 * as it was: cards use content-visibility:auto, so cards that were never on screen since the page was drawn again only have an
 * estimated height.
 */
const leftAt = new Map();
let currentKey = location.pathname + location.search;
let currentY = window.scrollY;
let currentAnchor = null;
let anchorFrame = 0;

/** The first [data-anchor] element on screen, as { id, top }, or null when the page has none */
function findAnchor() {
    for (const el of document.querySelectorAll('[data-anchor]')) {
        const rect = el.getBoundingClientRect();
        if (rect.height > 0 && rect.bottom > 0) return { id: el.dataset.anchor, top: rect.top };
    }
    return null;
}

/**
 * Notes a page change: the position on the page that is left is remembered. Called on every scroll and by the app on every
 * location change, before the new page is drawn (the window still shows the old page then).
 */
export function notePage() {
    const key = location.pathname + location.search;
    if (key !== currentKey) {
        leftAt.delete(currentKey);
        leftAt.set(currentKey, { y: currentY, anchor: currentAnchor });
        if (leftAt.size > 100) leftAt.delete(leftAt.keys().next().value);
        currentKey = key;
        // the window may still show the page that was left: its items are no anchor for this page
        currentAnchor = null;
        if (anchorFrame) cancelAnimationFrame(anchorFrame);
        anchorFrame = 0;
        currentY = window.scrollY;
        return;
    }
    currentY = window.scrollY;
    if (!anchorFrame) anchorFrame = requestAnimationFrame(() => { anchorFrame = 0; currentAnchor = findAnchor(); });
}
window.addEventListener('scroll', notePage, { passive: true });
window.addEventListener('popstate', notePage);

/**
 * Puts the window back where it was when the user left this page (a return with the back button or a back link): the anchor item
 * at the same distance from the top, or the same scroll position when the item is gone. Called once the page has drawn its
 * content; the position is set again a few times as cards and images get their real sizes, unless the user scrolls first.
 */
export function restoreScroll() {
    const left = leftAt.get(location.pathname + location.search);
    if (!left?.y) return;
    let stopped = false;
    const stop = () => { stopped = true; };
    const input = ['wheel', 'touchstart', 'keydown', 'pointerdown'];
    input.forEach(e => window.addEventListener(e, stop, { once: true, passive: true }));
    let n = 0;
    const go = () => {
        if (stopped) return;
        const el = left.anchor && document.querySelector(`[data-anchor="${CSS.escape(left.anchor.id)}"]`);
        const top = el ? el.getBoundingClientRect().top + window.scrollY - left.anchor.top : left.y;
        window.scrollTo({ top, behavior: 'instant' });
        if (++n < 5) setTimeout(go, 100);
        else input.forEach(e => window.removeEventListener(e, stop));
    };
    go();
}

/**
 * The floating buttons (ScrollButtons): sets data-up on the element once the window is scrolled down a screen (to the top, back),
 * data-down while more than a screen is left below (to the bottom).
 */
export function installScrollButtons(el) {
    let frame = 0;
    const update = () => {
        frame = 0;
        const screen = window.innerHeight;
        const below = document.documentElement.scrollHeight - window.scrollY - screen;
        // back as soon as a page's own back link (in its first row) has scrolled away; to the top only once that is a long way
        el.toggleAttribute('data-scrolled', window.scrollY > 80);
        el.toggleAttribute('data-up', window.scrollY > screen * 0.8);
        el.toggleAttribute('data-down', below > screen * 0.8);
    };
    const schedule = () => { if (!frame) frame = requestAnimationFrame(update); };
    window.addEventListener('scroll', schedule, { passive: true });
    window.addEventListener('resize', schedule);
    const observer = new ResizeObserver(schedule);
    observer.observe(document.body);
    update();
    return {
        dispose() {
            window.removeEventListener('scroll', schedule);
            window.removeEventListener('resize', schedule);
            observer.disconnect();
            if (frame) cancelAnimationFrame(frame);
        }
    };
}

/** Moves the focus to an element that took the place of a longer list, and the window so that it starts there */
export function startAt(el) {
    if (!el) return;
    el.focus({ preventScroll: true });
    el.scrollIntoView({ block: 'start', behavior: 'instant' });
}

export function scrollToTop() {
    window.scrollTo({ top: 0, behavior: reduceMotion() ? 'instant' : 'smooth' });
}

/**
 * Scrolls to the end of the page. A list that renders more as it scrolls (a series' books, a library) grows when its end comes
 * into view, so the window follows that growth for a moment (at most two seconds, stopped by any user input).
 */
export function scrollToBottom() {
    const until = Date.now() + 2000;
    let stopped = false;
    const stop = () => { stopped = true; };
    const input = ['wheel', 'touchstart', 'keydown', 'pointerdown'];
    // the click on the button itself is over: listen from the next turn on
    setTimeout(() => input.forEach(e => window.addEventListener(e, stop, { once: true, passive: true })), 0);
    let height = 0;
    const follow = () => {
        const now = document.documentElement.scrollHeight;
        if (stopped || Date.now() > until) {
            input.forEach(e => window.removeEventListener(e, stop));
            return;
        }
        if (now !== height) {
            height = now;
            window.scrollTo({ top: now, behavior: 'instant' });
        }
        setTimeout(follow, 100);
    };
    follow();
}

/** Ends full screen, when the page has it */
export function exitFullscreen() {
    if (document.fullscreenElement) document.exitFullscreen().catch(() => { });
}

export function goBack() {
    history.back();
}

/**
 * Keys of a pill input that Blazor cannot cancel by itself: Enter adds the typed value instead of saving the form, Escape and the
 * arrow keys work the open list instead of closing the dialog or moving the caret. Enter in an empty input still saves the form.
 */
export function installPillInput(input) {
    const onKey = e => {
        // a key that confirms an IME composition (Japanese, Chinese ...) belongs to the composition: Blazor must not see it as a shortcut
        if (e.isComposing || e.keyCode === 229) { e.stopPropagation(); return; }
        const open = input.getAttribute('aria-expanded') === 'true';
        if (e.key === 'Enter' && (input.value.trim() !== '' || (open && input.getAttribute('aria-activedescendant')))) e.preventDefault();
        else if (open && (e.key === 'Escape' || e.key === 'ArrowDown' || e.key === 'ArrowUp')) e.preventDefault();
        else if (e.key === ',' && input.value.trim() === '') e.preventDefault();
    };
    input.addEventListener('keydown', onKey);
    return { dispose() { input.removeEventListener('keydown', onKey); } };
}

// Sends the file chosen in a file input as the raw body of a POST (the Backups page's upload); null when it worked, else the
// server's message. The browser streams the file, so a large backup is never held in the page's memory.
export async function uploadFile(input, url) {
    const file = input && input.files && input.files[0];
    if (!file) return 'no file';
    try {
        const response = await fetch(url, {
            method: 'POST',
            body: file,
            headers: { 'Content-Type': 'application/octet-stream', 'X-Requested-With': 'XMLHttpRequest' },
            credentials: 'same-origin',
            cache: 'no-store',
        });
        if (response.ok) return null;
        const data = await response.json().catch(() => null);
        return (data && (data.message || data.error)) || ('HTTP ' + response.status);
    } catch (error) {
        return String(error);
    } finally {
        input.value = '';
    }
}

// A poster upload (the cover dialog): the chosen file as a multipart field, shown at once (selected=true); null when it worked, else the error
export async function uploadFormFile(input, url, field) {
    const file = input && input.files && input.files[0];
    if (!file) return 'no file';
    try {
        const form = new FormData();
        form.append(field || 'file', file, file.name);
        form.append('selected', 'true');
        const response = await fetch(url, {
            method: 'POST',
            body: form,
            headers: { 'X-Requested-With': 'XMLHttpRequest' },
            credentials: 'same-origin',
            cache: 'no-store',
        });
        if (response.ok) return null;
        const data = await response.json().catch(() => null);
        return (data && (data.message || data.error)) || ('HTTP ' + response.status);
    } catch (error) {
        return String(error);
    } finally {
        input.value = '';
    }
}

/* The cover dialog's crop frame (.crop-stage holds the page image and .crop-frame): drag inside the frame to move it, a corner
   (.crop-handle[data-handle]) to resize it, anywhere else on the page to draw a new one. Blazor renders the frame's place as fractions
   in data-crop ("left top width height"; the CSP allows no style attributes) and this places it in percent through the CSSOM; while
   dragging this moves it directly and reports the fractions to the dialog (CropChanged) on release. */
export function cropFrame(stage, dotnet) {
    const min = 0.05;
    let drag = null;
    const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));
    const frame = () => stage.querySelector('.crop-frame');
    const box = () => {
        const f = frame();
        if (!f) return [0, 0, 1, 1];
        return ['left', 'top', 'width', 'height'].map(k => (parseFloat(f.style[k]) || 0) / 100);
    };
    const show = ([l, t, w, h]) => {
        const f = frame();
        if (!f) return;
        f.style.left = (l * 100) + '%'; f.style.top = (t * 100) + '%';
        f.style.width = (w * 100) + '%'; f.style.height = (h * 100) + '%';
    };
    const at = e => {
        const r = stage.getBoundingClientRect();
        return [clamp((e.clientX - r.left) / r.width, 0, 1), clamp((e.clientY - r.top) / r.height, 0, 1)];
    };
    const down = e => {
        if (e.button !== 0 || !frame() || stage.dataset.locked === 'true') return;
        const [x, y] = at(e);
        const handle = e.target.closest('.crop-handle')?.dataset.handle;
        drag = { kind: handle || (e.target.closest('.crop-frame') ? 'move' : 'draw'), x, y, start: box() };
        stage.setPointerCapture(e.pointerId);
        e.preventDefault();
    };
    const move = e => {
        if (!drag) return;
        const [x, y] = at(e);
        const [l, t, w, h] = drag.start;
        let r = l + w, b = t + h, nl = l, nt = t;
        if (drag.kind === 'move') {
            nl = clamp(l + x - drag.x, 0, 1 - w); nt = clamp(t + y - drag.y, 0, 1 - h);
            show([nl, nt, w, h]);
            return;
        }
        if (drag.kind === 'draw') {
            nl = Math.min(drag.x, x); nt = Math.min(drag.y, y); r = Math.max(drag.x, x); b = Math.max(drag.y, y);
        } else {
            if (drag.kind.includes('w')) nl = clamp(x, 0, r - min);
            if (drag.kind.includes('e')) r = clamp(x, l + min, 1);
            if (drag.kind.includes('n')) nt = clamp(y, 0, b - min);
            if (drag.kind.includes('s')) b = clamp(y, t + min, 1);
        }
        show([nl, nt, Math.max(min, r - nl), Math.max(min, b - nt)]);
    };
    const up = () => {
        if (!drag) return;
        drag = null;
        let [l, t, w, h] = box();
        w = Math.min(Math.max(w, min), 1); h = Math.min(Math.max(h, min), 1);
        l = clamp(l, 0, 1 - w); t = clamp(t, 0, 1 - h);
        show([l, t, w, h]);
        dotnet.invokeMethodAsync('CropChanged', l, t, w, h);
    };
    // the place Blazor rendered (a new frame, another page, a preset): applied unless a drag is moving the frame
    const sync = () => {
        const f = frame();
        if (!f || drag) return;
        const parts = (f.dataset.crop || '').split(' ').map(Number);
        if (parts.length === 4 && parts.every(Number.isFinite)) show(parts);
    };
    const observer = new MutationObserver(sync);
    observer.observe(stage, { subtree: true, childList: true, attributes: true, attributeFilter: ['data-crop'] });
    sync();
    stage.addEventListener('pointerdown', down);
    stage.addEventListener('pointermove', move);
    stage.addEventListener('pointerup', up);
    stage.addEventListener('pointercancel', up);
    return {
        dispose() {
            observer.disconnect();
            stage.removeEventListener('pointerdown', down);
            stage.removeEventListener('pointermove', move);
            stage.removeEventListener('pointerup', up);
            stage.removeEventListener('pointercancel', up);
        },
    };
}

// Scrolls a row of tabs sideways (never the page) so that the open tab is in view
export function revealTab(bar) {
    const tab = bar?.querySelector('[aria-selected="true"]');
    if (!tab || bar.scrollWidth <= bar.clientWidth) return;
    const left = tab.offsetLeft - bar.offsetLeft;
    bar.scrollLeft = left - (bar.clientWidth - tab.offsetWidth) / 2;
}

// Whether the server answers again after a restart (any answer without the recovery page's header); false while it is away
export async function serverIsUp() {
    try {
        const response = await fetch('api/stripwolf/v1/recovery/status', { cache: 'no-store', credentials: 'same-origin' });
        return !response.headers.get('X-StripWolf-Recovery');
    } catch {
        return false;
    }
}

// Brings a field into the middle of the page and puts the cursor in it (a value that has to be corrected)
export function focusField(id) {
    const field = document.getElementById(id);
    if (!field) return;
    field.scrollIntoView({ block: 'center' });
    field.focus({ preventScroll: true });
}
