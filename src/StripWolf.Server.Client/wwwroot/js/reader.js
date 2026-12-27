// The comic reader's browser side: input (keys, tap zones, swipes, wheel), pan and zoom in the paged modes, image preloading (after the first page is on screen, the
// pages after the next one at low fetch priority), image load state,
// continuous-mode page tracking, fullscreen, keeping the screen on (Screen Wake Lock API) and read-progress saving (debounced, flushed with fetch keepalive on leave).
// Rendering stays in Blazor; this module only reports actions to .NET (DotNetObjectReference).

import { bordersOf, WHOLE_PAGE } from './borders.js';

const FORWARDED_KEYS = new Set(['ArrowRight', 'ArrowLeft', 'ArrowDown', 'ArrowUp', ' ', 'PageDown', 'PageUp', 'Home', 'End',
    'f', 'F', 'm', 'M', 'Escape', 'd', 'D', 'c', 'C', 'r', 'R', 'w', 'W', 't', 'T', 'g', 'G', 'b', 'B', 'p', 'P', 'e', 'E', '?', 'h', 'H']);
const SCROLL_DOWN_KEYS = new Set([' ', 'PageDown', 'ArrowDown']);
const SCROLL_UP_KEYS = new Set(['PageUp', 'ArrowUp']);
const MAX_PRELOADED = 6;
// Preloads and the thumbnail strip wait for the first page, but not longer than this (a page that hangs must not block them)
const FIRST_PAGE_WAIT_MS = 2000;
// pan and zoom (paged modes): the spread is scaled with a CSS transform, the viewport stops scrolling while zoomed
const ZOOM_MAX = 5;
const ZOOM_STEP = 1.25;
const DOUBLE_TAP_ZOOM = 2.5;
// a tap waits this long for a second one (double tap = zoom); keys and swipes do not wait
const DOUBLE_TAP_MS = 250;
const DOUBLE_TAP_SLOP = 40;
const SWIPE_MIN = 60;
// panel by panel (docs/panels.md): the panel fills the screen but this much, and is never magnified more than this
const PANEL_MARGIN = 0.04;
const PANEL_ZOOM_MAX = 8;

export function createReader(root, dotnet) {
    const state = {
        continuous: false,
        vertical: false,
        // white borders are hidden (paged modes); the part of each page inside its border by image address, once it was looked at
        cropping: false,
        crops: new Map(),
        preloaded: new Map(),
        progress: null,
        progressTimer: 0,
        visiblePage: 0,
        visibleTimer: 0,
        wheelAt: 0,
        wheelZoomTimer: 0,
        touch: null,
        disposed: false,
        firstShown: false,
        firstTimer: 0,
        pendingPreload: null,
        // zoom: scale s and translation (tx, ty) of the spread (transform-origin: its top-left corner); null when not zoomed
        zoom: null,
        zoomReported: 100,
        zoomAnimTimer: 0,
        pinch: null,
        pan: null,
        drag: null,
        suppressClick: false,
        tap: null,
        tapTimer: 0,
        // panel by panel: the panel on screen { page, x, y, w, h } (normalized to its page image), null when not reading by panels
        panel: null,
        // keeping the screen on: minutes after the last activity (0 off, -1 as long as the reader is open), the lock and its timer
        awakeMinutes: 0,
        wakeLock: null,
        wakeLockPending: false,
        awakeTimer: 0,
    };
    const viewport = () => root.querySelector('.viewport');
    const call = (method, ...args) => { if (!state.disposed) dotnet.invokeMethodAsync(method, ...args).catch(() => { }); };
    const atBottom = el => !el || el.scrollTop + el.clientHeight >= el.scrollHeight - 2;
    const atTop = el => !el || el.scrollTop <= 1;
    // the browser's own pinch zoom (continuous mode keeps it)
    const browserZoomed = () => window.visualViewport && window.visualViewport.scale > 1.05;
    const reduceMotion = () => window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

    // ---------- pan and zoom (paged modes) ----------
    // Layout coordinates: relative to the viewport's content box, unaffected by scrolling and transforms (offsetLeft/Top: the
    // spread and its pages have the viewport as offsetParent, each image its page). A layout point u is on screen at
    // S + t + s * (u - S), S being the spread's own layout position; while zoomed the viewport's scroll position is 0
    // (the scroll at the start of the zoom becomes the translation).
    const spreadOf = vp => vp && !state.continuous ? vp.querySelector('.spread') : null;
    const zoomActive = () => state.zoom !== null && state.zoom.el.isConnected;

    /** The part of the spread that holds images (the spread itself is at least as large as the screen) */
    const contentBounds = z => {
        let l = Infinity, t = Infinity, r = -Infinity, b = -Infinity;
        for (const page of z.el.querySelectorAll('.page')) {
            // without its white border, the page's picture is the visible part of the image
            const img = page.querySelector(page.classList.contains('cropped') ? '.page-view' : '.page-img');
            const useImg = img && page.classList.contains('loaded') && img.offsetWidth > 0;
            const x = page.offsetLeft + (useImg ? img.offsetLeft : 0);
            const y = page.offsetTop + (useImg ? img.offsetTop : 0);
            const w = useImg ? img.offsetWidth : page.offsetWidth;
            const h = useImg ? img.offsetHeight : page.offsetHeight;
            if (w <= 0 || h <= 0) continue;
            l = Math.min(l, x); t = Math.min(t, y); r = Math.max(r, x + w); b = Math.max(b, y + h);
        }
        if (l === Infinity) return { l: z.sx, t: z.sy, w: z.el.offsetWidth, h: z.el.offsetHeight };
        return { l, t, w: r - l, h: b - t };
    };

    /** How far the content can still move (px on screen) in each direction: 0 = that edge of the content is on screen */
    const room = z => {
        const vp = viewport();
        const c = contentBounds(z);
        const left = z.sx + z.tx + z.s * (c.l - z.sx);
        const top = z.sy + z.ty + z.s * (c.t - z.sy);
        const w = z.s * c.w, h = z.s * c.h;
        return {
            left: Math.max(0, -left), right: Math.max(0, left + w - vp.clientWidth),
            top: Math.max(0, -top), bottom: Math.max(0, top + h - vp.clientHeight),
        };
    };

    /** Keeps the content on screen: centred where it is smaller than the screen, its edges never inside the screen otherwise */
    const clampZoom = z => {
        const vp = viewport();
        const c = contentBounds(z);
        const fit = (start, size, screen) => size <= screen ? (screen - size) / 2 : Math.min(0, Math.max(screen - size, start));
        const left = z.sx + z.tx + z.s * (c.l - z.sx);
        const top = z.sy + z.ty + z.s * (c.t - z.sy);
        z.tx += fit(left, z.s * c.w, vp.clientWidth) - left;
        z.ty += fit(top, z.s * c.h, vp.clientHeight) - top;
    };

    const applyZoom = z => { z.el.style.transform = `translate(${z.tx}px, ${z.ty}px) scale(${z.s})`; };

    const reportZoom = () => {
        const percent = zoomActive() ? Math.round(state.zoom.s * 100) : 100;
        if (percent === state.zoomReported) return;
        state.zoomReported = percent;
        call('OnZoom', percent);
    };

    /** Starts zooming the spread on screen: the current scroll position becomes the translation */
    const beginZoom = () => {
        if (zoomActive()) return state.zoom;
        state.zoom = null;
        const vp = viewport();
        const el = spreadOf(vp);
        if (!el) return null;
        const z = { el, s: 1, tx: -vp.scrollLeft, ty: -vp.scrollTop, sx: el.offsetLeft, sy: el.offsetTop, width: vp.clientWidth };
        root.dataset.zoom = 'on';
        vp.scrollLeft = 0;
        vp.scrollTop = 0;
        applyZoom(z);
        state.zoom = z;
        return z;
    };

    /** Back to scale 1: the translation becomes the scroll position again (keepPlace false: the next page starts at the top) */
    const endZoom = keepPlace => {
        const z = state.zoom;
        state.zoom = null;
        clearTimeout(state.zoomAnimTimer);
        delete root.dataset.zoomAnim;
        delete root.dataset.zoom;
        delete root.dataset.drag;
        state.pinch = null;
        state.pan = null;
        state.drag = null;
        if (z) {
            z.el.style.transform = '';
            const vp = viewport();
            if (vp && keepPlace) { vp.scrollLeft = -z.tx; vp.scrollTop = -z.ty; }
        }
        reportZoom();
    };

    const animate = () => {
        if (reduceMotion()) return;
        clearTimeout(state.zoomAnimTimer);
        root.dataset.zoomAnim = 'on';
        state.zoomAnimTimer = setTimeout(() => { delete root.dataset.zoomAnim; }, 220);
    };

    /** Zooms to scale s, keeping the layout point u where it is, or putting it at the screen point (fx, fy) */
    const zoomTo = (s, fx, fy, u, animated) => {
        const z = beginZoom();
        if (!z) return;
        const vr = viewport().getBoundingClientRect();
        const px = fx - vr.left, py = fy - vr.top;
        const ux = u ? u.x : z.sx + (px - z.sx - z.tx) / z.s;
        const uy = u ? u.y : z.sy + (py - z.sy - z.ty) / z.s;
        z.s = Math.min(ZOOM_MAX, Math.max(1, s));
        z.tx = px - z.sx - z.s * (ux - z.sx);
        z.ty = py - z.sy - z.s * (uy - z.sy);
        clampZoom(z);
        if (animated) animate();
        applyZoom(z);
        if (z.s <= 1.001) {
            if (animated && !reduceMotion()) setTimeout(() => { if (state.zoom === z) endZoom(true); }, 220);
            else endZoom(true);
        }
    };

    /** The layout point under the screen point (fx, fy) */
    const layoutPoint = (z, fx, fy) => {
        const vr = viewport().getBoundingClientRect();
        return { x: z.sx + (fx - vr.left - z.sx - z.tx) / z.s, y: z.sy + (fy - vr.top - z.sy - z.ty) / z.s };
    };

    const panBy = (dx, dy) => {
        const z = state.zoom;
        if (!z) return;
        z.tx += dx;
        z.ty += dy;
        clampZoom(z);
        applyZoom(z);
    };

    const zoomCenter = () => {
        const r = viewport().getBoundingClientRect();
        return [r.left + r.width / 2, r.top + r.height / 2];
    };

    const zoomBy = factor => {
        const vp = viewport();
        if (!spreadOf(vp)) return;
        const s = zoomActive() ? state.zoom.s : 1;
        zoomTo(s * factor, ...zoomCenter(), null, true);
        reportZoom();
    };

    // ---------- without white borders (paged modes) ----------
    const cropOf = img => {
        let crop = state.crops.get(img.src);
        if (!crop) {
            try { crop = bordersOf(img); } catch { crop = WHOLE_PAGE; /* the browser does not let us look: the whole page */ }
            state.crops.set(img.src, crop);
        }
        return crop;
    };

    /**
     * Shows the pages on screen without their white borders, or whole again. The sizes go to the CSS (app.css, .page.cropped) as custom
     * properties: the shown part's shape, and next to another page the share of the width that makes both equally high.
     */
    const layoutCrops = () => {
        const spread = spreadOf(viewport());
        if (!spread) return;
        const parts = [...spread.querySelectorAll('.page')].map(page => {
            const img = page.querySelector('.page-img');
            const shown = state.cropping && page.classList.contains('loaded') && img.naturalWidth > 0;
            const width = img.naturalWidth || Number(img.getAttribute('width')) || 0;
            const height = img.naturalHeight || Number(img.getAttribute('height')) || 0;
            const crop = shown ? cropOf(img) : WHOLE_PAGE;
            return { page, shown, crop, width, height, ratio: width > 0 && height > 0 ? width * crop.w / (height * crop.h) : 0 };
        });
        const cropping = parts.some(part => part.crop !== WHOLE_PAGE);
        const known = parts.every(part => part.ratio > 0);
        const ratios = parts.reduce((sum, part) => sum + part.ratio, 0);
        // the shown part gets no larger than the whole image would be at its own size
        const maxHeight = Math.min(...parts.filter(part => part.ratio > 0).map(part => Math.min(part.height, part.width / part.ratio)));
        for (const { page, shown, crop, width, ratio } of parts) {
            page.classList.toggle('cropped', cropping && shown);
            if (!cropping || !shown) continue;
            const set = (name, value) => page.style.setProperty(name, String(value));
            set('--crop-x', crop.x);
            set('--crop-y', crop.y);
            set('--crop-w', crop.w);
            set('--crop-h', crop.h);
            set('--ratio', ratio);
            set('--share', known ? ratio / ratios : 1 / parts.length);
            set('--max-height', `${maxHeight}px`);
            set('--own-width', `${width * crop.w}px`);
        }
    };

    // ---------- panel by panel (docs/panels.md): the panel is zoomed to fill the screen, the rest of the page is dimmed ----------
    const panelMode = () => state.panel !== null;

    /** "x,y x,y ..." (page fractions) to points; null for a rectangle or a broken outline */
    const parseOutline = text => {
        if (typeof text !== 'string' || !text) return null;
        const points = text.trim().split(/\s+/).map(pair => pair.split(',').map(Number));
        return points.length >= 3 && points.every(pt => pt.length === 2 && pt.every(Number.isFinite)) ? points : null;
    };

    /** A frame that is not a rectangle: darkens the part of its box outside the outline (the box shadow darkens the rest) */
    const outlineShade = p => {
        const NS = 'http://www.w3.org/2000/svg';
        const svg = document.createElementNS(NS, 'svg');
        svg.setAttribute('class', 'panel-outline');
        svg.setAttribute('viewBox', '0 0 1 1');
        svg.setAttribute('preserveAspectRatio', 'none');
        const w = Math.max(p.w, 1e-6), h = Math.max(p.h, 1e-6);
        const outline = p.outline.map(([px, py]) => `${(px - p.x) / w},${(py - p.y) / h}`).join(' L');
        const path = document.createElementNS(NS, 'path');
        // the whole box, then the outline as a hole (evenodd)
        path.setAttribute('d', `M0,0 H1 V1 H0 Z M${outline} Z`);
        path.setAttribute('fill-rule', 'evenodd');
        svg.appendChild(path);
        return svg;
    };

    const removeMask = () => { for (const mask of root.querySelectorAll('.panel-mask')) mask.remove(); };

    /** Frames the current panel; false while its page image has no size yet (onLoad tries again) */
    const applyPanel = animated => {
        const p = state.panel;
        const vp = viewport();
        if (!p || !vp || state.continuous) return true;
        const page = vp.querySelector(`.spread .page[data-page="${p.page}"]`);
        const img = page && page.querySelector('.page-img');
        if (!img || img.offsetWidth <= 0 || img.offsetHeight <= 0 || !img.complete) return false;
        removeMask();
        const mask = document.createElement('div');
        mask.className = 'panel-mask';
        mask.setAttribute('aria-hidden', 'true');
        // CSSOM: the CSP forbids style attributes
        mask.style.setProperty('left', `${img.offsetLeft + p.x * img.offsetWidth}px`);
        mask.style.setProperty('top', `${img.offsetTop + p.y * img.offsetHeight}px`);
        mask.style.setProperty('width', `${p.w * img.offsetWidth}px`);
        mask.style.setProperty('height', `${p.h * img.offsetHeight}px`);
        if (p.outline) {
            mask.classList.add('shaped');
            mask.appendChild(outlineShade(p));
        }
        page.appendChild(mask);
        const z = beginZoom();
        if (!z) return true;
        const uw = Math.max(1, p.w * img.offsetWidth), uh = Math.max(1, p.h * img.offsetHeight);
        const cx = page.offsetLeft + img.offsetLeft + (p.x + p.w / 2) * img.offsetWidth;
        const cy = page.offsetTop + img.offsetTop + (p.y + p.h / 2) * img.offsetHeight;
        const s = Math.min(vp.clientWidth * (1 - 2 * PANEL_MARGIN) / uw, vp.clientHeight * (1 - 2 * PANEL_MARGIN) / uh);
        z.s = Math.min(PANEL_ZOOM_MAX, Math.max(1, s));
        z.width = vp.clientWidth;
        z.tx = vp.clientWidth / 2 - z.sx - z.s * (cx - z.sx);
        z.ty = vp.clientHeight / 2 - z.sy - z.s * (cy - z.sy);
        clampZoom(z);
        if (animated) animate();
        applyZoom(z);
        return true;
    };

    const wheelPixels = (e, delta) => delta * (e.deltaMode === 1 ? 33 : e.deltaMode === 2 ? viewport().clientHeight : 1);

    // ---------- keyboard ----------
    const onKey = e => {
        if (e.ctrlKey || e.metaKey || e.altKey) return;
        const t = e.target;
        if (e.key !== 'Escape' && t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
        if (e.key !== 'Escape' && t && t.tagName === 'BUTTON' && (e.key === ' ' || e.key === 'Enter')) return;
        const vp = viewport();
        if (!state.continuous && spreadOf(vp)) {
            if (e.key === '+' || e.key === '=') { e.preventDefault(); zoomBy(ZOOM_STEP); return; }
            if (e.key === '-' || e.key === '_') { e.preventDefault(); if (zoomActive()) zoomBy(1 / ZOOM_STEP); return; }
            if (e.key === '0') { e.preventDefault(); if (zoomActive()) { endZoom(false); reportZoom(); } return; }
        }
        if (!FORWARDED_KEYS.has(e.key)) return;
        if (!state.continuous && zoomActive() && !panelMode()) {
            // zoomed: the vertical keys move through the page first, then turn it
            const free = room(state.zoom);
            const step = vp.clientHeight * 0.8;
            if (SCROLL_DOWN_KEYS.has(e.key) && !e.shiftKey && free.bottom > 1) {
                e.preventDefault(); animate(); panBy(0, -Math.min(step, free.bottom)); return;
            }
            if ((SCROLL_UP_KEYS.has(e.key) || (e.key === ' ' && e.shiftKey)) && free.top > 1) {
                e.preventDefault(); animate(); panBy(0, Math.min(step, free.top)); return;
            }
        } else if (state.continuous) {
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

    // ---------- tap / click zones (a double tap zooms) ----------
    const zoneAt = (vp, x, y) => {
        if (state.continuous) return 'center';
        const r = vp.getBoundingClientRect();
        if (state.vertical) {
            const fy = (y - r.top) / r.height;
            return fy < 1 / 3 ? 'top' : fy > 2 / 3 ? 'bottom' : 'center';
        }
        const fx = (x - r.left) / r.width;
        return fx < 1 / 3 ? 'left' : fx > 2 / 3 ? 'right' : 'center';
    };
    const onClick = e => {
        if (state.suppressClick) { state.suppressClick = false; return; }
        if (e.button !== 0 || e.target.closest('button, a, input, select, label, .no-zone')) return;
        const vp = viewport();
        if (!vp || !vp.contains(e.target)) return;
        if (state.continuous || !spreadOf(vp)) { call('OnZone', zoneAt(vp, e.clientX, e.clientY)); return; }
        const prev = state.tap;
        if (prev && Date.now() - prev.t < DOUBLE_TAP_MS && Math.hypot(e.clientX - prev.x, e.clientY - prev.y) < DOUBLE_TAP_SLOP) {
            // double tap: zoom in at that point, or back to the whole page
            clearTimeout(state.tapTimer);
            state.tap = null;
            if (zoomActive()) zoomTo(1, e.clientX, e.clientY, null, true);
            else zoomTo(DOUBLE_TAP_ZOOM, e.clientX, e.clientY, null, true);
            reportZoom();
            return;
        }
        // zoomed in, a tap only shows or hides the toolbar (the page turns with keys or a swipe past its edge)
        const zone = zoomActive() && !panelMode() ? 'center' : zoneAt(vp, e.clientX, e.clientY);
        clearTimeout(state.tapTimer);
        state.tap = { x: e.clientX, y: e.clientY, t: Date.now() };
        state.tapTimer = setTimeout(() => { state.tap = null; call('OnZone', zone); }, DOUBLE_TAP_MS);
    };
    root.addEventListener('click', onClick);

    // ---------- touch: swipes (one finger), pinch zoom and panning while zoomed ----------
    const distance = (a, b) => Math.hypot(a.clientX - b.clientX, a.clientY - b.clientY);
    const middle = (a, b) => [(a.clientX + b.clientX) / 2, (a.clientY + b.clientY) / 2];
    const startPinch = e => {
        const z = beginZoom();
        if (!z) return;
        const [a, b] = [e.touches[0], e.touches[1]];
        const [mx, my] = middle(a, b);
        state.pinch = { d: Math.max(1, distance(a, b)), s: z.s, u: layoutPoint(z, mx, my) };
        state.pan = null;
        state.touch = null;
    };
    const startPan = touch => {
        const z = state.zoom;
        state.pan = { x: touch.clientX, y: touch.clientY, x0: touch.clientX, y0: touch.clientY, t: Date.now(), room: room(z) };
    };
    // a finger on the bars (previews, page slider) or an open panel moves those, never the page behind them
    const onControls = touch => touch.target.closest('.reader-bar, .reader-panel') !== null;
    const onTouchStart = e => {
        const paged = !state.continuous && spreadOf(viewport());
        if (paged && e.touches.length === 2) {
            e.preventDefault();
            startPinch(e);
            return;
        }
        if (e.touches.length === 1 && onControls(e.touches[0])) {
            state.touch = null;
            state.pan = null;
            return;
        }
        if (paged && e.touches.length === 1 && zoomActive() && !panelMode()) {
            state.touch = null;
            startPan(e.touches[0]);
            return;
        }
        state.touch = e.touches.length === 1 ? { x: e.touches[0].clientX, y: e.touches[0].clientY, t: Date.now() } : null;
    };
    const onTouchMove = e => {
        if (e.touches.length > 1) state.touch = null;
        if (state.pinch && e.touches.length === 2 && zoomActive()) {
            e.preventDefault();
            const [a, b] = [e.touches[0], e.touches[1]];
            const [mx, my] = middle(a, b);
            zoomTo(state.pinch.s * distance(a, b) / state.pinch.d, mx, my, state.pinch.u, false);
            if (!zoomActive()) {
                // pinched back to the whole page: further pinching zooms in again from there
                startPinch(e);
            }
            return;
        }
        if (state.pan && e.touches.length === 1 && zoomActive()) {
            e.preventDefault();
            const t = e.touches[0];
            panBy(t.clientX - state.pan.x, t.clientY - state.pan.y);
            state.pan.x = t.clientX;
            state.pan.y = t.clientY;
        }
    };
    const onTouchEnd = e => {
        if (state.pinch) {
            if (e.touches.length >= 2) return;
            state.pinch = null;
            if (zoomActive() && state.zoom.s < 1.05) endZoom(true);
            reportZoom();
            // the finger that stays pans on
            if (e.touches.length === 1 && zoomActive()) startPan(e.touches[0]);
            return;
        }
        if (state.pan) {
            const pan = state.pan;
            state.pan = null;
            if (e.changedTouches.length !== 1 || Date.now() - pan.t > 800) return;
            // a swipe that starts at the content's edge turns the page, as when not zoomed
            const dx = e.changedTouches[0].clientX - pan.x0;
            const dy = e.changedTouches[0].clientY - pan.y0;
            if (Math.abs(dx) > SWIPE_MIN && Math.abs(dx) > 1.5 * Math.abs(dy)) {
                if (dx < 0 && pan.room.right <= 1) call('OnSwipe', 'left');
                else if (dx > 0 && pan.room.left <= 1) call('OnSwipe', 'right');
            } else if (state.vertical && Math.abs(dy) > SWIPE_MIN && Math.abs(dy) > 1.5 * Math.abs(dx)) {
                if (dy < 0 && pan.room.bottom <= 1) call('OnSwipe', 'up');
                else if (dy > 0 && pan.room.top <= 1) call('OnSwipe', 'down');
            }
            return;
        }
        const start = state.touch;
        state.touch = null;
        if (!start || state.continuous || browserZoomed() || e.changedTouches.length !== 1) return;
        const dx = e.changedTouches[0].clientX - start.x;
        const dy = e.changedTouches[0].clientY - start.y;
        if (Date.now() - start.t > 800) return;
        if (Math.abs(dx) > SWIPE_MIN && Math.abs(dx) > 1.5 * Math.abs(dy)) {
            call('OnSwipe', dx < 0 ? 'left' : 'right');
        } else if (state.vertical && Math.abs(dy) > SWIPE_MIN && Math.abs(dy) > 1.5 * Math.abs(dx)) {
            const vp = viewport();
            if (dy < 0 && atBottom(vp)) call('OnSwipe', 'up');
            else if (dy > 0 && atTop(vp)) call('OnSwipe', 'down');
        }
    };
    // not passive: a pinch and panning while zoomed must stop the browser's own zoom and scrolling
    root.addEventListener('touchstart', onTouchStart, { passive: false });
    root.addEventListener('touchmove', onTouchMove, { passive: false });
    root.addEventListener('touchend', onTouchEnd, { passive: true });
    root.addEventListener('touchcancel', onTouchEnd, { passive: true });
    // Safari's own pinch zoom (it ignores touch-action for it on older versions)
    const onGesture = e => { if (!state.continuous) e.preventDefault(); };
    root.addEventListener('gesturestart', onGesture);

    // ---------- mouse: dragging the zoomed page ----------
    const onPointerDown = e => {
        if (e.pointerType !== 'mouse' || e.button !== 0 || !zoomActive() || e.target.closest('button, a, input, select, label, .no-zone')) return;
        const vp = viewport();
        if (!vp || !vp.contains(e.target)) return;
        state.drag = { id: e.pointerId, x: e.clientX, y: e.clientY, moved: false };
        root.dataset.drag = 'on';
        try { vp.setPointerCapture(e.pointerId); } catch { /* not capturable: the drag ends at the viewport's edge */ }
    };
    const onPointerMove = e => {
        const d = state.drag;
        if (!d || e.pointerId !== d.id) return;
        const dx = e.clientX - d.x, dy = e.clientY - d.y;
        if (!d.moved && Math.hypot(dx, dy) < 4) return;
        d.moved = true;
        panBy(dx, dy);
        d.x = e.clientX;
        d.y = e.clientY;
    };
    const onPointerUp = e => {
        const d = state.drag;
        if (!d || e.pointerId !== d.id) return;
        state.drag = null;
        delete root.dataset.drag;
        // the click that ends a drag is no tap
        if (d.moved) {
            state.suppressClick = true;
            setTimeout(() => { state.suppressClick = false; }, 0);
        }
    };
    root.addEventListener('pointerdown', onPointerDown);
    root.addEventListener('pointermove', onPointerMove);
    root.addEventListener('pointerup', onPointerUp);
    root.addEventListener('pointercancel', onPointerUp);

    // a narrower or wider window lays the page out anew: the zoom starts over
    const onResize = () => {
        if (panelMode()) { applyPanel(false); return; }
        if (zoomActive() && Math.abs(viewport().clientWidth - state.zoom.width) > 1) { endZoom(false); reportZoom(); }
    };
    window.addEventListener('resize', onResize);

    // ---------- mouse wheel (paged mode): Ctrl+wheel or a touchpad pinch zooms, the wheel pans while zoomed, turns pages otherwise
    const onWheel = e => {
        if (state.continuous) return;
        const vp = viewport();
        if (!vp || !vp.contains(e.target) || !spreadOf(vp)) return;
        if (e.ctrlKey || e.metaKey) {
            e.preventDefault();
            const dy = Math.max(-100, Math.min(100, wheelPixels(e, e.deltaY)));
            const s = zoomActive() ? state.zoom.s : 1;
            zoomTo(s * Math.pow(2, -dy / 200), e.clientX, e.clientY, null, false);
            clearTimeout(state.wheelZoomTimer);
            state.wheelZoomTimer = setTimeout(reportZoom, 150);
            return;
        }
        if (panelMode()) {
            // panel by panel: the wheel goes to the next or previous panel
            e.preventDefault();
            if (Math.abs(e.deltaY) < 4) return;
            const now = Date.now();
            if (now - state.wheelAt < 400) return;
            state.wheelAt = now;
            call('OnWheel', e.deltaY > 0 ? 1 : -1);
            return;
        }
        if (zoomActive()) {
            e.preventDefault();
            let dx = wheelPixels(e, e.deltaX), dy = wheelPixels(e, e.deltaY);
            if (e.shiftKey && dx === 0) { dx = dy; dy = 0; }
            panBy(-dx, -dy);
            return;
        }
        if (Math.abs(e.deltaY) < 4) return;
        if (e.deltaY > 0 && !atBottom(vp)) return;
        if (e.deltaY < 0 && !atTop(vp)) return;
        const now = Date.now();
        if (now - state.wheelAt < 400) return;
        state.wheelAt = now;
        call('OnWheel', e.deltaY > 0 ? 1 : -1);
    };
    root.addEventListener('wheel', onWheel, { passive: false });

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
        if (state.cropping) layoutCrops();
        if (state.panel && page && Number(page.dataset.page) === state.panel.page) applyPanel(false);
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
    // back from the panel editor: the page is still full screen (ReaderLayout ends it when reading ends)
    if (document.fullscreenElement) onFullscreen();

    // ---------- keeping the screen on ----------
    // The browser drops the lock by itself when the tab is hidden; it is asked for again on the next activity or when the tab is shown.
    // Needs a secure context (HTTPS or localhost) and a browser with the API; without them the device's timeout simply applies.
    const releaseWakeLock = () => {
        clearTimeout(state.awakeTimer);
        state.awakeTimer = 0;
        const lock = state.wakeLock;
        state.wakeLock = null;
        if (lock) lock.release().catch(() => { });
    };
    const keepAwake = () => {
        if (state.disposed || state.awakeMinutes === 0 || document.visibilityState !== 'visible' || !navigator.wakeLock) return;
        clearTimeout(state.awakeTimer);
        state.awakeTimer = state.awakeMinutes > 0 ? setTimeout(releaseWakeLock, state.awakeMinutes * 60000) : 0;
        if (state.wakeLock || state.wakeLockPending) return;
        state.wakeLockPending = true;
        navigator.wakeLock.request('screen').then(lock => {
            state.wakeLockPending = false;
            // the time ran out, the reader closed or the tab was hidden while the request was on its way
            if (state.disposed || (state.awakeMinutes > 0 && !state.awakeTimer) || state.awakeMinutes === 0 || document.visibilityState !== 'visible') {
                lock.release().catch(() => { });
                return;
            }
            state.wakeLock = lock;
            lock.addEventListener('release', () => { if (state.wakeLock === lock) state.wakeLock = null; });
        }).catch(() => { state.wakeLockPending = false; /* not allowed (e.g. battery saver): the device's timeout applies */ });
    };
    const onActivity = () => keepAwake();
    const onAwakeVisibility = () => { if (document.visibilityState === 'visible') keepAwake(); };
    // keys go to the document (as onKey), pointer input to the reader
    const AWAKE_EVENTS = ['pointerdown', 'wheel', 'touchstart'];
    for (const type of AWAKE_EVENTS) root.addEventListener(type, onActivity, { capture: true, passive: true });
    document.addEventListener('keydown', onActivity, { capture: true, passive: true });
    document.addEventListener('visibilitychange', onAwakeVisibility);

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
        setOptions(continuous, vertical, cropping) {
            if (state.zoom) endZoom(false);
            state.continuous = continuous;
            state.vertical = vertical;
            state.visiblePage = 0;
            state.cropping = cropping;
            if (cropping) root.dataset.crop = 'on';
            else delete root.dataset.crop;
            layoutCrops();
        },

        /** Another book opens in the same reader: its first page goes first again */
        newBook() {
            state.firstShown = false;
            state.pendingPreload = null;
            state.crops.clear();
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
                // its border is looked at now, so that turning to the page does not wait for it
                img.decode().then(() => { if (state.cropping && img.naturalWidth > 0) cropOf(img); }).catch(() => { /* errors are shown when the page is displayed */ });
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
            // another page: it starts unzoomed
            if (state.zoom) endZoom(false);
            const vp = viewport();
            // a page that stays on screen can have another page next to it now, or none
            if (state.cropping) layoutCrops();
            if (vp) { vp.scrollTop = toBottom ? vp.scrollHeight : 0; vp.scrollLeft = 0; }
        },

        toggleFullscreen() {
            if (document.fullscreenElement) document.exitFullscreen().catch(() => { });
            else if (document.documentElement.requestFullscreen) document.documentElement.requestFullscreen().catch(() => { });
        },

        /** How long the screen stays on after the last page turn or touch: minutes, -1 as long as the reader is open, 0 never */
        keepScreenOn(minutes) {
            state.awakeMinutes = Number(minutes) || 0;
            if (state.awakeMinutes === 0) releaseWakeLock();
            else keepAwake();
        },

        /** Saves 1 s after the last page turn (and right away when the page is left) */
        queueProgress(url, page, completed) {
            keepAwake();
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

        /** Panel by panel: frames this panel of the page on screen (normalized to its image), animated unless it is a new page */
        showPanel(page, x, y, w, h, animated, outline) {
            state.panel = { page: Number(page), x: Number(x), y: Number(y), w: Number(w), h: Number(h), outline: parseOutline(outline) };
            root.dataset.panel = 'on';
            applyPanel(!!animated);
        },

        /** The whole page (a page without panels, or panel by panel off) */
        hidePanel() {
            const was = state.panel !== null;
            state.panel = null;
            delete root.dataset.panel;
            removeMask();
            if (was && state.zoom) endZoom(false);
        },

        /** Back to the whole page (the zoom badge) */
        resetZoom() { if (state.zoom) endZoom(true); },

        /** Zoom buttons: factor > 1 zooms in at the screen's centre */
        zoomBy(factor) { zoomBy(Number(factor) || 1); },

        focus() { root.focus({ preventScroll: true }); },

        dispose() {
            sendProgress(true);
            state.disposed = true;
            clearTimeout(state.firstTimer);
            clearTimeout(state.visibleTimer);
            clearTimeout(state.tapTimer);
            clearTimeout(state.zoomAnimTimer);
            clearTimeout(state.wheelZoomTimer);
            for (const img of state.preloaded.values()) img.src = '';
            state.preloaded.clear();
            document.removeEventListener('keydown', onKey);
            delete root.dataset.keys;
            delete root.dataset.zoom;
            delete root.dataset.crop;
            document.removeEventListener('fullscreenchange', onFullscreen);
            document.removeEventListener('visibilitychange', onVisibility);
            document.removeEventListener('visibilitychange', onAwakeVisibility);
            for (const type of AWAKE_EVENTS) root.removeEventListener(type, onActivity, { capture: true });
            document.removeEventListener('keydown', onActivity, { capture: true });
            releaseWakeLock();
            window.removeEventListener('pagehide', onPageHide);
            root.removeEventListener('click', onClick);
            root.removeEventListener('touchstart', onTouchStart);
            root.removeEventListener('touchmove', onTouchMove);
            root.removeEventListener('touchend', onTouchEnd);
            root.removeEventListener('touchcancel', onTouchEnd);
            root.removeEventListener('gesturestart', onGesture);
            root.removeEventListener('pointerdown', onPointerDown);
            root.removeEventListener('pointermove', onPointerMove);
            root.removeEventListener('pointerup', onPointerUp);
            root.removeEventListener('pointercancel', onPointerUp);
            window.removeEventListener('resize', onResize);
            root.removeEventListener('wheel', onWheel);
            root.removeEventListener('load', onLoad, true);
            root.removeEventListener('error', onError, true);
            root.removeEventListener('scroll', onScroll, { capture: true });
        },
    };
    return reader;
}
