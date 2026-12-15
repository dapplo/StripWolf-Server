// Small browser helpers for the Blazor UI (imported as an ES module through JS interop).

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

export function scrollIntoView(selector) {
    const el = document.querySelector(selector);
    if (!el) return;
    el.scrollIntoView({ block: 'start', behavior: 'instant' });
    // cards use content-visibility:auto: their real height is known only once rendered, so correct the position twice
    let n = 0;
    const again = () => { el.scrollIntoView({ block: 'start', behavior: 'instant' }); if (++n < 3) setTimeout(again, 120); };
    setTimeout(again, 60);
}

/** Scrolls a horizontal shelf by most of its width */
export function scrollShelf(el, direction) {
    if (el) el.scrollBy({ left: direction * el.clientWidth * 0.85, behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth' });
}

/** Calls dotnet.LoadMore() whenever the sentinel element comes near the viewport (infinite scroll) */
export function observeSentinel(el, dotnet) {
    const observer = new IntersectionObserver(entries => {
        if (entries.some(e => e.isIntersecting)) {
            dotnet.invokeMethodAsync('LoadMore').catch(() => { });
        }
    }, { rootMargin: '1200px 0px' });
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
