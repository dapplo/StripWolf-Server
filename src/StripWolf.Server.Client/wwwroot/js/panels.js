// The panel editor (docs/panels.md, Pages/PanelEditor.razor): draws a page's panels as an SVG over the page image and lets the
// pointer draw (a box, or an outline corner by corner with the polygon tool), select, move and resize them and move, add and remove
// the corners of an outline. The panels, their order, saving and every command live in C#: this module renders
// what it is given (setPanels) and reports each finished drag (OnPanelsEdited) and keys (OnKey). Panels are normalized to 0..1 of
// the page image; the SVG's viewBox is 1 x aspect so numbers and handles are not stretched. No style attributes (CSP): geometry
// goes into SVG attributes, the rest into classes in app.css.

const SVG = 'http://www.w3.org/2000/svg';
const MIN = 0.01;
const HANDLE = 0.012;
// as many outline points as the server takes (PanelEdits.MaxPoints)
const MAX_POINTS = 1000;
// keys the editor acts on (the page forwards them to C#); everything else stays with the browser
const KEYS = new Set(['Enter', 'Delete', 'Backspace', '[', ']', 'd', 'D', 's', 'S', 'o', 'O', 'n', 'N', 'p', 'P', 'u', 'U',
    'ArrowLeft', 'ArrowRight', 'Escape', 'z', 'Z', 't', 'T']);

export function createPanelEditor(root, dotnet) {
    // draft: the corners of an outline being drawn with the polygon tool; hover: the pointer while drawing it
    const state = { panels: [], selected: -1, editable: true, drag: null, disposed: false, tool: 'box', draft: null, hover: null };
    const svg = () => root.querySelector('.pe-svg');
    const img = () => root.querySelector('.pe-img');
    const call = (method, ...args) => { if (!state.disposed) dotnet.invokeMethodAsync(method, ...args).catch(() => { }); };
    const round = v => Math.round(v * 10000) / 10000;
    const clamp = v => Math.min(1, Math.max(0, v));
    const aspect = () => {
        const i = img();
        return i && i.naturalWidth && i.naturalHeight ? i.naturalHeight / i.naturalWidth : 1.5;
    };
    const hasOutline = p => Array.isArray(p.points) && p.points.length >= 3;
    // distance on screen, in page widths (y is scaled by the aspect like the SVG)
    const distance = (a, b) => Math.hypot(a.x - b.x, (a.y - b.y) * aspect());

    const el = (name, attributes, cls) => {
        const node = document.createElementNS(SVG, name);
        for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, String(value));
        if (cls) node.setAttribute('class', cls);
        return node;
    };

    /** A panel with this outline: its box from the outline */
    const withOutline = (panel, points) => {
        const xs = points.map(pt => pt.x), ys = points.map(pt => pt.y);
        const x = Math.min(...xs), y = Math.min(...ys);
        return { ...panel, x: round(x), y: round(y), width: round(Math.max(...xs) - x), height: round(Math.max(...ys) - y), points };
    };

    /** The four corners of a box, clockwise from the top left (a rectangle that gets a corner of its own) */
    const corners = p => [{ x: p.x, y: p.y }, { x: round(p.x + p.width), y: p.y },
        { x: round(p.x + p.width), y: round(p.y + p.height) }, { x: p.x, y: round(p.y + p.height) }];

    const render = () => {
        const s = svg();
        if (!s) return;
        const a = aspect();
        s.setAttribute('viewBox', `0 0 1 ${a}`);
        s.classList.toggle('poly', state.editable && state.tool === 'poly');
        s.replaceChildren();
        state.panels.forEach((p, i) => {
            const selected = i === state.selected;
            const cls = 'pe-panel' + (selected ? ' sel' : '');
            let shape;
            if (hasOutline(p)) {
                shape = el('polygon', { points: p.points.map(pt => `${pt.x},${pt.y * a}`).join(' ') }, cls);
            } else {
                shape = el('rect', { x: p.x, y: p.y * a, width: p.width, height: p.height * a }, cls);
            }
            shape.dataset.index = String(i);
            s.append(shape);
            const label = el('text', { x: p.x + 0.012, y: p.y * a + 0.045 }, 'pe-num');
            label.textContent = String(i + 1);
            s.append(label);
        });
        // the handles of the selected panel go on top of every panel
        const p = state.panels[state.selected];
        if (p && state.editable && !state.draft) {
            if (hasOutline(p)) {
                p.points.forEach((pt, v) => {
                    const handle = el('circle', { cx: pt.x, cy: pt.y * a, r: HANDLE * 0.6 }, 'pe-handle pe-vertex');
                    handle.dataset.index = String(state.selected);
                    handle.dataset.vertex = String(v);
                    s.append(handle);
                });
            } else {
                for (const [cx, cy, corner] of [[p.x, p.y, 'tl'], [p.x + p.width, p.y, 'tr'], [p.x, p.y + p.height, 'bl'], [p.x + p.width, p.y + p.height, 'br']]) {
                    const handle = el('rect', { x: cx - HANDLE / 2, y: cy * a - HANDLE / 2, width: HANDLE, height: HANDLE }, 'pe-handle ' + corner);
                    handle.dataset.index = String(state.selected);
                    handle.dataset.corner = corner;
                    s.append(handle);
                }
            }
        }
        if (state.draft) {
            const line = [...state.draft, ...(state.hover ? [state.hover] : [])];
            s.append(el('polyline', { points: line.map(pt => `${pt.x},${pt.y * a}`).join(' ') }, 'pe-draft'));
            state.draft.forEach((pt, v) => {
                const closes = v === 0 && state.draft.length >= 3;
                s.append(el('circle', { cx: pt.x, cy: pt.y * a, r: HANDLE * (closes ? 0.9 : 0.5) }, 'pe-draft-point' + (closes ? ' first' : '')));
            });
        }
    };

    // the pointer in page coordinates (0..1)
    const point = e => {
        const r = img().getBoundingClientRect();
        return { x: round(clamp((e.clientX - r.left) / r.width)), y: round(clamp((e.clientY - r.top) / r.height)) };
    };

    const box = (a, b) => ({
        x: round(Math.min(a.x, b.x)), y: round(Math.min(a.y, b.y)),
        width: round(Math.abs(b.x - a.x)), height: round(Math.abs(b.y - a.y)), points: null,
    });

    const edited = () => {
        render();
        call('OnPanelsEdited', JSON.stringify(state.panels), state.selected);
    };

    // ---------- the polygon tool ----------

    const cancelDraft = () => {
        state.draft = null;
        state.hover = null;
        render();
    };

    /** Closes the outline being drawn into a new panel (fewer than 3 corners or a tiny box: nothing) */
    const finishDraft = () => {
        const draft = state.draft;
        state.draft = null;
        state.hover = null;
        if (!draft || draft.length < 3) {
            render();
            return;
        }
        const panel = withOutline({}, draft);
        if (panel.width < MIN || panel.height < MIN) {
            render();
            return;
        }
        state.panels = [...state.panels, panel];
        state.selected = state.panels.length - 1;
        edited();
    };

    const addDraftPoint = p => {
        const draft = state.draft;
        if (draft.length >= 3 && distance(p, draft[0]) <= HANDLE) {
            finishDraft();
            return;
        }
        // a second click on the same spot (a double click) adds nothing
        if (distance(p, draft[draft.length - 1]) <= HANDLE / 4) return;
        if (draft.length < MAX_POINTS) draft.push(p);
        render();
    };

    // ---------- corners of an outline ----------

    /** A double click on an edge of a panel adds a corner there (a rectangle becomes an outline) */
    const insertCorner = (e, t) => {
        const index = Number(t.dataset.index);
        const panel = state.panels[index];
        if (!panel) return;
        const points = hasOutline(panel) ? panel.points.map(pt => ({ ...pt })) : corners(panel);
        if (points.length >= MAX_POINTS) return;
        const p = point(e);
        const a = aspect();
        // the nearest edge, measured on screen
        let best = 0, bestDistance = Infinity, bestPoint = p;
        for (let i = 0; i < points.length; i++) {
            const from = points[i], to = points[(i + 1) % points.length];
            const dx = to.x - from.x, dy = (to.y - from.y) * a;
            const length = dx * dx + dy * dy;
            const f = length > 0 ? Math.min(1, Math.max(0, ((p.x - from.x) * dx + (p.y - from.y) * a * dy) / length)) : 0;
            const onEdge = { x: round(from.x + f * (to.x - from.x)), y: round(from.y + f * (to.y - from.y)) };
            const d = distance(p, onEdge);
            if (d < bestDistance) { best = i; bestDistance = d; bestPoint = onEdge; }
        }
        points.splice(best + 1, 0, bestPoint);
        state.panels[index] = withOutline(panel, points);
        state.selected = index;
        edited();
    };

    const removeVertex = (index, vertex) => {
        const panel = state.panels[index];
        if (!panel || !hasOutline(panel) || panel.points.length <= 3) return;
        const points = panel.points.filter((_, v) => v !== vertex);
        state.panels[index] = withOutline(panel, points);
        state.selected = index;
        edited();
    };

    // ---------- the pointer ----------

    // a double click, counted here: every click re-renders the SVG, so the browser's dblclick does not reach a panel
    const isDoubleClick = e => {
        const last = state.lastDown;
        state.lastDown = { time: e.timeStamp, x: e.clientX, y: e.clientY };
        if (!last || e.timeStamp - last.time > 400 || Math.hypot(e.clientX - last.x, e.clientY - last.y) > 6) return false;
        state.lastDown = null;
        return true;
    };

    const onPointerDown = e => {
        if (!state.editable || e.button > 0 || !img()) return;
        const p = point(e);
        const double = isDoubleClick(e);
        if (state.draft && double && state.draft.length >= 3) {
            finishDraft();
            e.preventDefault();
            return;
        }
        if (state.draft) {
            addDraftPoint(p);
            e.preventDefault();
            return;
        }
        const t = e.target;
        if (double && t.dataset && t.dataset.index !== undefined && !t.dataset.corner && t.dataset.vertex === undefined) {
            insertCorner(e, t);
            e.preventDefault();
            return;
        }
        if (t.dataset && t.dataset.vertex !== undefined) {
            const index = Number(t.dataset.index), vertex = Number(t.dataset.vertex);
            e.preventDefault();
            if (e.altKey) {
                removeVertex(index, vertex);
                return;
            }
            state.selected = index;
            state.drag = { mode: 'vertex', index, vertex, moved: false };
        } else if (t.dataset && t.dataset.corner) {
            // resize: the opposite corner stays
            const index = Number(t.dataset.index);
            const b = state.panels[index];
            const fixed = { x: t.dataset.corner.includes('l') ? b.x + b.width : b.x, y: t.dataset.corner.includes('t') ? b.y + b.height : b.y };
            state.selected = index;
            state.drag = { mode: 'size', index, fixed, moved: false };
        } else if (t.dataset && t.dataset.index !== undefined) {
            const index = Number(t.dataset.index);
            const b = state.panels[index];
            state.selected = index;
            state.drag = { mode: 'move', index, dx: p.x - b.x, dy: p.y - b.y, ox: b.x, oy: b.y, moved: false };
        } else if (state.tool === 'poly') {
            // the first corner of a new outline; the selection goes
            state.selected = -1;
            state.draft = [p];
            state.hover = null;
            call('OnSelected', -1);
            e.preventDefault();
            render();
            return;
        } else {
            state.panels = [...state.panels, { x: p.x, y: p.y, width: 0, height: 0, points: null }];
            state.selected = state.panels.length - 1;
            state.drag = { mode: 'size', index: state.selected, fixed: p, moved: false, created: true };
        }
        svg().setPointerCapture(e.pointerId);
        e.preventDefault();
        render();
    };

    const onPointerMove = e => {
        if (state.draft) {
            if (!img()) return;
            state.hover = point(e);
            render();
            return;
        }
        const d = state.drag;
        if (!d) return;
        const p = point(e);
        const b = state.panels[d.index];
        if (d.mode === 'move') {
            const x = round(Math.min(1 - b.width, Math.max(0, p.x - d.dx)));
            const y = round(Math.min(1 - b.height, Math.max(0, p.y - d.dy)));
            const sx = x - b.x, sy = y - b.y;
            const points = hasOutline(b) ? b.points.map(pt => ({ x: round(clamp(pt.x + sx)), y: round(clamp(pt.y + sy)) })) : null;
            state.panels[d.index] = { ...b, x, y, points };
        } else if (d.mode === 'vertex') {
            const points = b.points.map((pt, v) => v === d.vertex ? p : pt);
            state.panels[d.index] = withOutline(b, points);
        } else {
            state.panels[d.index] = box(d.fixed, p);
        }
        d.moved = true;
        render();
    };

    const onPointerUp = () => {
        const d = state.drag;
        if (!d) return;
        state.drag = null;
        const b = state.panels[d.index];
        if (d.created && (!d.moved || b.width < MIN || b.height < MIN)) {
            // a click on empty space: nothing drawn, the selection goes
            state.panels.splice(d.index, 1);
            state.selected = -1;
            render();
            call('OnSelected', -1);
            return;
        }
        if (!d.moved) {
            render();
            call('OnSelected', state.selected);
            return;
        }
        edited();
    };

    const onKey = e => {
        if (e.altKey || e.metaKey) return;
        const t = e.target;
        if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
        if (state.draft && !e.ctrlKey) {
            // while an outline is drawn: Enter closes it, Escape drops it, Backspace takes back the last corner
            if (e.key === 'Enter') finishDraft();
            else if (e.key === 'Escape') cancelDraft();
            else if (e.key === 'Backspace' || e.key === 'Delete') {
                state.draft.pop();
                if (state.draft.length === 0) cancelDraft(); else render();
            } else return;
            e.preventDefault();
            return;
        }
        if (t && t.tagName === 'BUTTON' && (e.key === 'Enter' || e.key === ' ')) return;
        if (e.ctrlKey && !(e.key === 'z' || e.key === 'Z')) return;
        if (!KEYS.has(e.key)) return;
        e.preventDefault();
        call('OnKey', e.key, e.ctrlKey);
    };

    const onLoad = () => render();

    const s = svg();
    s.addEventListener('pointerdown', onPointerDown);
    s.addEventListener('pointermove', onPointerMove);
    s.addEventListener('pointerup', onPointerUp);
    s.addEventListener('pointercancel', onPointerUp);
    document.addEventListener('keydown', onKey);
    root.addEventListener('load', onLoad, true);
    root.dataset.keys = 'on';

    return {
        /** The panels of the page on screen (JSON of PanelDto[]), the selected one, and whether they may be changed */
        setPanels(json, selected, editable) {
            try { state.panels = JSON.parse(json) || []; } catch { state.panels = []; }
            state.selected = Number(selected);
            state.editable = !!editable;
            state.drag = null;
            state.draft = null;
            state.hover = null;
            render();
        },
        /** The drawing tool: 'box' (drag a rectangle) or 'poly' (click the corners of an outline) */
        setTool(tool) {
            state.tool = tool === 'poly' ? 'poly' : 'box';
            if (state.tool !== 'poly') state.draft = null;
            render();
        },
        dispose() {
            state.disposed = true;
            document.removeEventListener('keydown', onKey);
            root.removeEventListener('load', onLoad, true);
            s.removeEventListener('pointerdown', onPointerDown);
            s.removeEventListener('pointermove', onPointerMove);
            s.removeEventListener('pointerup', onPointerUp);
            s.removeEventListener('pointercancel', onPointerUp);
            delete root.dataset.keys;
        },
    };
}
