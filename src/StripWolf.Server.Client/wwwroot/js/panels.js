// The panel editor (docs/panels.md, Pages/PanelEditor.razor): draws a page's panels as an SVG over the page image and lets the
// pointer draw, select, move and resize them. The panels, their order, saving and every command live in C#: this module renders
// what it is given (setPanels) and reports each finished drag (OnPanelsEdited) and keys (OnKey). Panels are normalized to 0..1 of
// the page image; the SVG's viewBox is 1 x aspect so numbers and handles are not stretched. No style attributes (CSP): geometry
// goes into SVG attributes, the rest into classes in app.css.

const SVG = 'http://www.w3.org/2000/svg';
const MIN = 0.01;
const HANDLE = 0.012;
// keys the editor acts on (the page forwards them to C#); everything else stays with the browser
const KEYS = new Set(['Enter', 'Delete', 'Backspace', '[', ']', 'd', 'D', 's', 'S', 'o', 'O', 'n', 'N', 'p', 'P', 'u', 'U',
    'ArrowLeft', 'ArrowRight', 'Escape', 'z', 'Z']);

export function createPanelEditor(root, dotnet) {
    const state = { panels: [], selected: -1, editable: true, drag: null, disposed: false };
    const svg = () => root.querySelector('.pe-svg');
    const img = () => root.querySelector('.pe-img');
    const call = (method, ...args) => { if (!state.disposed) dotnet.invokeMethodAsync(method, ...args).catch(() => { }); };
    const round = v => Math.round(v * 10000) / 10000;
    const clamp = v => Math.min(1, Math.max(0, v));
    const aspect = () => {
        const i = img();
        return i && i.naturalWidth && i.naturalHeight ? i.naturalHeight / i.naturalWidth : 1.5;
    };

    const el = (name, attributes, cls) => {
        const node = document.createElementNS(SVG, name);
        for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, String(value));
        if (cls) node.setAttribute('class', cls);
        return node;
    };

    const render = () => {
        const s = svg();
        if (!s) return;
        const a = aspect();
        s.setAttribute('viewBox', `0 0 1 ${a}`);
        s.replaceChildren();
        state.panels.forEach((p, i) => {
            const selected = i === state.selected;
            const cls = 'pe-panel' + (selected ? ' sel' : '');
            let shape;
            if (p.points && p.points.length >= 3) {
                shape = el('polygon', { points: p.points.map(pt => `${pt.x},${pt.y * a}`).join(' ') }, cls);
            } else {
                shape = el('rect', { x: p.x, y: p.y * a, width: p.width, height: p.height * a }, cls);
            }
            shape.dataset.index = String(i);
            s.append(shape);
            const label = el('text', { x: p.x + 0.012, y: p.y * a + 0.045 }, 'pe-num');
            label.textContent = String(i + 1);
            s.append(label);
            if (selected && state.editable) {
                for (const [cx, cy, corner] of [[p.x, p.y, 'tl'], [p.x + p.width, p.y, 'tr'], [p.x, p.y + p.height, 'bl'], [p.x + p.width, p.y + p.height, 'br']]) {
                    const handle = el('rect', { x: cx - HANDLE / 2, y: cy * a - HANDLE / 2, width: HANDLE, height: HANDLE }, 'pe-handle ' + corner);
                    handle.dataset.index = String(i);
                    handle.dataset.corner = corner;
                    s.append(handle);
                }
            }
        });
    };

    // the pointer in page coordinates (0..1)
    const point = e => {
        const r = img().getBoundingClientRect();
        return { x: clamp((e.clientX - r.left) / r.width), y: clamp((e.clientY - r.top) / r.height) };
    };

    const box = (a, b) => ({
        x: round(Math.min(a.x, b.x)), y: round(Math.min(a.y, b.y)),
        width: round(Math.abs(b.x - a.x)), height: round(Math.abs(b.y - a.y)), points: null,
    });

    const onPointerDown = e => {
        if (!state.editable || e.button > 0 || !img()) return;
        const p = point(e);
        const t = e.target;
        if (t.dataset && t.dataset.corner) {
            // resize: the opposite corner stays; an outline becomes its box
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
        const d = state.drag;
        if (!d) return;
        const p = point(e);
        const b = state.panels[d.index];
        if (d.mode === 'move') {
            const x = round(Math.min(1 - b.width, Math.max(0, p.x - d.dx)));
            const y = round(Math.min(1 - b.height, Math.max(0, p.y - d.dy)));
            const sx = x - b.x, sy = y - b.y;
            const points = b.points ? b.points.map(pt => ({ x: round(clamp(pt.x + sx)), y: round(clamp(pt.y + sy)) })) : null;
            state.panels[d.index] = { ...b, x, y, points };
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
        render();
        call('OnPanelsEdited', JSON.stringify(state.panels), state.selected);
    };

    const onKey = e => {
        if (e.altKey || e.metaKey) return;
        const t = e.target;
        if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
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
