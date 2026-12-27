// Two pages side by side (Pages/Compare.razor): one zoom and position for both, moved with the mouse, the fingers or the keys on either
// side. Rendering and turning stay in Blazor; this module only reports actions to .NET.

const ZOOM_MAX = 8;
const ZOOM_STEP = 1.25;
const DOUBLE_CLICK_ZOOM = 3;
const SWIPE_MIN = 60;
const ACTIONS = {
    ArrowRight: 'next', ArrowDown: 'next', PageDown: 'next', ' ': 'next',
    ArrowLeft: 'previous', ArrowUp: 'previous', PageUp: 'previous',
    Home: 'first', End: 'last', x: 'swap', X: 'swap', Escape: 'exit',
};

export function createCompare(root, dotnet) {
    // scale and shift (pixels on screen, from the middle of a side); 1, 0, 0 is the whole page. Both sides are equally large.
    let s = 1, x = 0, y = 0;
    let disposed = false;
    let reported = 100;
    let pinch = 0;
    let start = null;
    const pointers = new Map();
    let preloaded = [];

    const call = (method, ...args) => { if (!disposed) dotnet.invokeMethodAsync(method, ...args).catch(() => { }); };
    const panes = () => [...root.querySelectorAll('.compare-pane')];
    const clamp = (value, limit) => Math.min(limit, Math.max(-limit, value));

    const apply = () => {
        let roomX = 0, roomY = 0;
        for (const pane of panes()) {
            const img = pane.querySelector('img');
            if (!img) continue;
            roomX = Math.max(roomX, (img.offsetWidth * s - pane.clientWidth) / 2);
            roomY = Math.max(roomY, (img.offsetHeight * s - pane.clientHeight) / 2);
        }
        x = clamp(x, roomX);
        y = clamp(y, roomY);
        for (const pane of panes()) {
            // CSSOM: the CSP forbids style attributes
            pane.firstElementChild.style.transform = s === 1 ? '' : `translate(${x}px, ${y}px) scale(${s})`;
        }
        if (s > 1) root.dataset.zoom = 'on';
        else delete root.dataset.zoom;
        const percent = Math.round(s * 100);
        if (percent !== reported) {
            reported = percent;
            call('OnZoom', percent);
        }
    };

    /** Zooms to a scale; the point (px, py), from the middle of a side, stays where it is */
    const zoomTo = (scale, px = 0, py = 0) => {
        const next = Math.min(ZOOM_MAX, Math.max(1, scale));
        x = px - (px - x) * next / s;
        y = py - (py - y) * next / s;
        s = next;
        apply();
    };

    const fromMiddle = (pane, clientX, clientY) => {
        const r = pane.getBoundingClientRect();
        return [clientX - r.left - r.width / 2, clientY - r.top - r.height / 2];
    };

    const paneOf = e => e.target instanceof Element ? e.target.closest('.compare-pane') : null;

    const toggleFullscreen = () => {
        if (document.fullscreenElement) document.exitFullscreen().catch(() => { });
        else document.documentElement.requestFullscreen?.().catch(() => { });
    };

    const onWheel = e => {
        const pane = paneOf(e);
        if (!pane) return;
        e.preventDefault();
        const pixels = e.deltaY * (e.deltaMode === 1 ? 33 : e.deltaMode === 2 ? pane.clientHeight : 1);
        zoomTo(s * Math.exp(-clamp(pixels, 200) / 400), ...fromMiddle(pane, e.clientX, e.clientY));
    };

    const onDoubleClick = e => {
        const pane = paneOf(e);
        if (pane) zoomTo(s > 1 ? 1 : DOUBLE_CLICK_ZOOM, ...fromMiddle(pane, e.clientX, e.clientY));
    };

    const spread = () => {
        const [a, b] = [...pointers.values()];
        return { d: Math.max(1, Math.hypot(a.x - b.x, a.y - b.y)), cx: (a.x + b.x) / 2, cy: (a.y + b.y) / 2 };
    };

    const onPointerDown = e => {
        const pane = paneOf(e);
        if (!pane || e.button !== 0 || pointers.size === 2) return;
        pane.setPointerCapture(e.pointerId);
        pointers.set(e.pointerId, { x: e.clientX, y: e.clientY, pane });
        // a swipe is one finger from start to end
        start = pointers.size === 1 && e.pointerType !== 'mouse' && s === 1 ? { x: e.clientX, y: e.clientY } : null;
        pinch = pointers.size === 2 ? spread().d : 0;
        if (pointers.size === 1) root.dataset.drag = 'on';
    };

    const onPointerMove = e => {
        const p = pointers.get(e.pointerId);
        if (!p) return;
        if (pointers.size === 1) {
            if (s > 1) {
                x += e.clientX - p.x;
                y += e.clientY - p.y;
            }
            p.x = e.clientX;
            p.y = e.clientY;
            apply();
            return;
        }
        const before = spread();
        p.x = e.clientX;
        p.y = e.clientY;
        const now = spread();
        x += now.cx - before.cx;
        y += now.cy - before.cy;
        zoomTo(s * now.d / pinch, ...fromMiddle(p.pane, now.cx, now.cy));
        pinch = now.d;
    };

    const onPointerUp = e => {
        if (!pointers.delete(e.pointerId)) return;
        if (pointers.size === 0) delete root.dataset.drag;
        if (start && e.type === 'pointerup' && pointers.size === 0) {
            const dx = e.clientX - start.x, dy = e.clientY - start.y;
            if (Math.abs(dx) >= SWIPE_MIN && Math.abs(dx) > 1.5 * Math.abs(dy)) call('OnAction', dx < 0 ? 'next' : 'previous');
        }
        start = null;
    };

    const onKey = e => {
        if (e.ctrlKey || e.metaKey || e.altKey) return;
        const t = e.target;
        // the slider moves with the keys itself, a button is pressed with Space
        if (e.key !== 'Escape' && t instanceof Element && (t.tagName === 'INPUT' || (t.tagName === 'BUTTON' && e.key === ' '))) return;
        const action = ACTIONS[e.key];
        if (e.key === '+' || e.key === '=') zoomTo(s * ZOOM_STEP);
        else if (e.key === '-' || e.key === '_') zoomTo(s / ZOOM_STEP);
        else if (e.key === '0') zoomTo(1);
        else if (e.key === 'f' || e.key === 'F') toggleFullscreen();
        else if (action) call('OnAction', action);
        else return;
        e.preventDefault();
    };

    // a page that has just loaded, or a screen of another size, may have less room to move
    const listeners = [
        [root, 'wheel', onWheel, { passive: false }], [root, 'dblclick', onDoubleClick], [root, 'pointerdown', onPointerDown], [root, 'pointermove', onPointerMove],
        [root, 'pointerup', onPointerUp], [root, 'pointercancel', onPointerUp], [root, 'load', apply, true], [document, 'keydown', onKey], [window, 'resize', apply],
    ];
    for (const [target, type, handler, options] of listeners) target.addEventListener(type, handler, options);
    root.dataset.keys = 'on'; // the end-to-end run waits for it

    return {
        zoomBy(factor) { zoomTo(s * factor); },
        resetZoom() { zoomTo(1); },
        toggleFullscreen,
        preload(urls) {
            preloaded = urls.map(url => {
                const img = new Image();
                img.fetchPriority = 'low';
                img.src = url;
                return img;
            });
        },
        dispose() {
            disposed = true;
            for (const img of preloaded) img.src = '';
            for (const [target, type, handler, options] of listeners) target.removeEventListener(type, handler, options);
        },
    };
}
