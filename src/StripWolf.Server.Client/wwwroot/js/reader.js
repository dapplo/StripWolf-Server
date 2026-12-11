// The comic reader's browser side: input (keys, tap zones, swipes, wheel), image preloading (after the first page is on screen, the
// pages after the next one at low fetch priority), image load state,
// continuous-mode page tracking, fullscreen and read-progress saving (debounced, flushed with fetch keepalive on leave).
// Rendering stays in Blazor; this module only reports actions to .NET (DotNetObjectReference).

const FORWARDED_KEYS = new Set(['ArrowRight', 'ArrowLeft', 'ArrowDown', 'ArrowUp', ' ', 'PageDown', 'PageUp', 'Home', 'End',
    'f', 'F', 'm', 'M', 'Escape', 'd', 'D', 'c', 'C', 'r', 'R', 'w', 'W', 'g', 'G', 'b', 'B', '?', 'h', 'H']);
const SCROLL_DOWN_KEYS = new Set([' ', 'PageDown', 'ArrowDown']);
const SCROLL_UP_KEYS = new Set(['PageUp', 'ArrowUp']);
const MAX_PRELOADED = 6;
// Preloads and the thumbnail strip wait for the first page, but not longer than this (a page that hangs must not block them)
const FIRST_PAGE_WAIT_MS = 2000;

export function createReader(root, dotnet) {
    const state = {
        continuous: false,
        vertical: false,
        preloaded: new Map(),
        progress: null,
        progressTimer: 0,
        visiblePage: 0,
        visibleTimer: 0,
        wheelAt: 0,
        touch: null,
        disposed: false,
        firstShown: false,
        firstTimer: 0,
        pendingPreload: null,
    };
    const viewport = () => root.querySelector('.viewport');
    const call = (method, ...args) => { if (!state.disposed) dotnet.invokeMethodAsync(method, ...args).catch(() => { }); };
    const atBottom = el => !el || el.scrollTop + el.clientHeight >= el.scrollHeight - 2;
    const atTop = el => !el || el.scrollTop <= 1;
    const zoomed = () => window.visualViewport && window.visualViewport.scale > 1.05;

    // ---------- keyboard ----------
    const onKey = e => {
        if (e.ctrlKey || e.metaKey || e.altKey) return;
        const t = e.target;
        if (e.key !== 'Escape' && t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
        if (e.key !== 'Escape' && t && t.tagName === 'BUTTON' && (e.key === ' ' || e.key === 'Enter')) return;
        if (!FORWARDED_KEYS.has(e.key)) return;
        const vp = viewport();
        if (state.continuous) {
            // native scrolling for the vertical keys
            if (SCROLL_DOWN_KEYS.has(e.key) || SCROLL_UP_KEYS.has(e.key) || e.key === 'Home' || e.key === 'End') return;
        } else {
            // a page taller than the screen scrolls first, then turns
            if (SCROLL_DOWN_KEYS.has(e.key) && !e.shiftKey && !atBottom(vp)) return;
            if ((SCROLL_UP_KEYS.has(e.key) || (e.key === ' ' && e.shiftKey)) && !atTop(vp)) return;
        }
        e.preventDefault();
        call('OnKey', e.key, e.shiftKey);
    };
    document.addEventListener('keydown', onKey);
    root.dataset.keys = 'on'; // keys pressed before this are lost; the end-to-end run waits for it

    // ---------- tap / click zones ----------
    const onClick = e => {
        if (e.button !== 0 || e.target.closest('button, a, input, select, label, .no-zone')) return;
        const vp = viewport();
        if (!vp || !vp.contains(e.target)) return;
        if (state.continuous) { call('OnZone', 'center'); return; }
        const r = vp.getBoundingClientRect();
        let zone;
        if (state.vertical) {
            const y = (e.clientY - r.top) / r.height;
            zone = y < 1 / 3 ? 'top' : y > 2 / 3 ? 'bottom' : 'center';
        } else {
            const x = (e.clientX - r.left) / r.width;
            zone = x < 1 / 3 ? 'left' : x > 2 / 3 ? 'right' : 'center';
        }
        call('OnZone', zone);
    };
    root.addEventListener('click', onClick);

    // ---------- swipes (one finger, not while pinch-zoomed) ----------
    const onTouchStart = e => {
        state.touch = e.touches.length === 1 ? { x: e.touches[0].clientX, y: e.touches[0].clientY, t: Date.now() } : null;
    };
    const onTouchMove = e => { if (e.touches.length > 1) state.touch = null; };
    const onTouchEnd = e => {
        const start = state.touch;
        state.touch = null;
        if (!start || state.continuous || zoomed() || e.changedTouches.length !== 1) return;
        const dx = e.changedTouches[0].clientX - start.x;
        const dy = e.changedTouches[0].clientY - start.y;
        if (Date.now() - start.t > 800) return;
        if (Math.abs(dx) > 60 && Math.abs(dx) > 1.5 * Math.abs(dy)) {
            call('OnSwipe', dx < 0 ? 'left' : 'right');
        } else if (state.vertical && Math.abs(dy) > 60 && Math.abs(dy) > 1.5 * Math.abs(dx)) {
            const vp = viewport();
            if (dy < 0 && atBottom(vp)) call('OnSwipe', 'up');
            else if (dy > 0 && atTop(vp)) call('OnSwipe', 'down');
        }
    };
    root.addEventListener('touchstart', onTouchStart, { passive: true });
    root.addEventListener('touchmove', onTouchMove, { passive: true });
    root.addEventListener('touchend', onTouchEnd, { passive: true });

    // ---------- mouse wheel (paged mode, only when the page does not scroll itself) ----------
    const onWheel = e => {
        if (state.continuous || e.ctrlKey || Math.abs(e.deltaY) < 4) return;
        const vp = viewport();
        if (!vp || !vp.contains(e.target)) return;
        if (e.deltaY > 0 && !atBottom(vp)) return;
        if (e.deltaY < 0 && !atTop(vp)) return;
        const now = Date.now();
        if (now - state.wheelAt < 400) return;
        state.wheelAt = now;
        call('OnWheel', e.deltaY > 0 ? 1 : -1);
    };
    root.addEventListener('wheel', onWheel, { passive: true });

    // ---------- the first page: everything else waits for it ----------
    const firstShown = () => {
        if (state.firstShown || state.disposed) return;
        state.firstShown = true;
        clearTimeout(state.firstTimer);
        call('OnFirstPageShown');
        if (state.pendingPreload) {
            const urls = state.pendingPreload;
            state.pendingPreload = null;
            reader.preload(urls);
        }
    };
    state.firstTimer = setTimeout(firstShown, FIRST_PAGE_WAIT_MS);

    // ---------- image load state (load/error do not bubble: capture) ----------
    const onLoad = e => {
        const img = e.target;
        if (!(img instanceof HTMLImageElement) || !img.classList.contains('page-img')) return;
        const page = img.closest('.page');
        if (page) { page.classList.add('loaded'); page.classList.remove('failed'); }
        firstShown();
    };
    const onError = e => {
        const img = e.target;
        if (!(img instanceof HTMLImageElement) || !img.classList.contains('page-img')) return;
        const page = img.closest('.page');
        if (page) page.classList.add('failed');
        call('OnImageError', Number(img.dataset.page || 0));
        firstShown();
    };
    root.addEventListener('load', onLoad, true);
    root.addEventListener('error', onError, true);
    // pages rendered before the reader existed may already have loaded (or failed): their events are gone
    for (const img of root.querySelectorAll('img.page-img')) {
        if (!img.complete) continue;
        const page = img.closest('.page');
        if (!page) continue;
        if (img.naturalWidth > 0) { page.classList.add('loaded'); firstShown(); }
        else if (img.currentSrc) onError({ target: img });
    }

    // ---------- continuous mode: which page is at the top third of the screen ----------
    let scrollQueued = false;
    const findVisible = () => {
        scrollQueued = false;
        const vp = viewport();
        if (!vp || !state.continuous) return;
        const pages = vp.querySelectorAll('.page');
        if (pages.length === 0) return;
        const line = vp.scrollTop + vp.clientHeight / 3;
        let lo = 0, hi = pages.length - 1;
        while (lo < hi) {
            const mid = (lo + hi + 1) >> 1;
            if (pages[mid].offsetTop <= line) lo = mid; else hi = mid - 1;
        }
        let n = Number(pages[lo].dataset.page || lo + 1);
        if (atBottom(vp)) n = Number(pages[pages.length - 1].dataset.page || pages.length);
        if (n !== state.visiblePage) {
            state.visiblePage = n;
            clearTimeout(state.visibleTimer);
            state.visibleTimer = setTimeout(() => call('OnVisiblePage', n), 120);
        }
    };
    const onScroll = () => {
        if (!state.continuous || scrollQueued) return;
        scrollQueued = true;
        requestAnimationFrame(findVisible);
    };
    root.addEventListener('scroll', onScroll, { capture: true, passive: true });

    // ---------- fullscreen ----------
    const onFullscreen = () => call('OnFullscreenChanged', !!document.fullscreenElement);
    document.addEventListener('fullscreenchange', onFullscreen);

    // ---------- progress ----------
    const sendProgress = keepalive => {
        clearTimeout(state.progressTimer);
        const p = state.progress;
        state.progress = null;
        if (!p) return;
        fetch(p.url, {
            method: 'PATCH',
            keepalive,
            credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
            body: JSON.stringify({ page: p.page, completed: p.completed }),
        }).then(r => { if (!r.ok && r.status !== 401) console.warn('Saving the read progress failed', r.status); })
          .catch(() => { /* offline: the next page turn tries again */ });
    };
    const onVisibility = () => { if (document.visibilityState === 'hidden') sendProgress(true); };
    const onPageHide = () => sendProgress(true);
    document.addEventListener('visibilitychange', onVisibility);
    window.addEventListener('pagehide', onPageHide);

    const reader = {
        setOptions(continuous, vertical) {
            state.continuous = continuous;
            state.vertical = vertical;
            state.visiblePage = 0;
        },

        /** Another book opens in the same reader: its first page goes first again */
        newBook() {
            state.firstShown = false;
            state.pendingPreload = null;
            clearTimeout(state.firstTimer);
            state.firstTimer = setTimeout(firstShown, FIRST_PAGE_WAIT_MS);
        },

        /** Keeps decoded copies of the given page URLs (the first is the next page); drops (and cancels) the others */
        preload(urls) {
            if (!state.firstShown) {
                // the page on screen first: its request must not share the connections with these
                state.pendingPreload = urls;
                return;
            }
            const wanted = new Set(urls.slice(0, MAX_PRELOADED));
            for (const [url, img] of state.preloaded) {
                if (!wanted.has(url)) {
                    img.src = '';
                    state.preloaded.delete(url);
                }
            }
            for (const url of wanted) {
                if (state.preloaded.has(url)) continue;
                const img = new Image();
                img.decoding = 'async';
                // the next page at normal priority, the ones after it (and the page before) behind any image the reader shows
                if (url !== urls[0]) img.fetchPriority = 'low';
                img.src = url;
                img.decode().catch(() => { /* errors are shown when the page is displayed */ });
                state.preloaded.set(url, img);
            }
        },

        scrollToPage(page) {
            const vp = viewport();
            const el = vp && vp.querySelector(`.page[data-page="${Number(page)}"]`);
            if (el) {
                vp.scrollTop = el.offsetTop;
                state.visiblePage = Number(page);
            }
        },

        resetScroll(toBottom) {
            const vp = viewport();
            if (vp) { vp.scrollTop = toBottom ? vp.scrollHeight : 0; vp.scrollLeft = 0; }
        },

        toggleFullscreen() {
            if (document.fullscreenElement) document.exitFullscreen().catch(() => { });
            else if (document.documentElement.requestFullscreen) document.documentElement.requestFullscreen().catch(() => { });
        },

        exitFullscreen() {
            if (document.fullscreenElement) document.exitFullscreen().catch(() => { });
        },

        /** Saves 1 s after the last page turn (and right away when the page is left) */
        queueProgress(url, page, completed) {
            state.progress = { url, page, completed };
            clearTimeout(state.progressTimer);
            state.progressTimer = setTimeout(() => sendProgress(false), 1000);
        },

        flushProgress() { sendProgress(true); },

        /** Places the bookmark marks over the page slider (CSSOM: the CSP forbids style attributes) */
        layoutMarks() {
            for (const mark of root.querySelectorAll('.bm-mark[data-pos]')) {
                const pos = Math.min(1, Math.max(0, Number(mark.dataset.pos) || 0));
                mark.style.setProperty('--pos', String(pos));
            }
        },

        focus() { root.focus({ preventScroll: true }); },

        dispose() {
            sendProgress(true);
            state.disposed = true;
            clearTimeout(state.firstTimer);
            clearTimeout(state.visibleTimer);
            for (const img of state.preloaded.values()) img.src = '';
            state.preloaded.clear();
            document.removeEventListener('keydown', onKey);
            delete root.dataset.keys;
            document.removeEventListener('fullscreenchange', onFullscreen);
            document.removeEventListener('visibilitychange', onVisibility);
            window.removeEventListener('pagehide', onPageHide);
            root.removeEventListener('click', onClick);
            root.removeEventListener('touchstart', onTouchStart);
            root.removeEventListener('touchmove', onTouchMove);
            root.removeEventListener('touchend', onTouchEnd);
            root.removeEventListener('wheel', onWheel);
            root.removeEventListener('load', onLoad, true);
            root.removeEventListener('error', onError, true);
            root.removeEventListener('scroll', onScroll, { capture: true });
            if (document.fullscreenElement) document.exitFullscreen().catch(() => { });
        },
    };
    return reader;
}
