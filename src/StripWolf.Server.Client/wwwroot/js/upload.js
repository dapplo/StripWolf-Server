// Upload helpers for the Blazor UI (imported as an ES module through JS interop).
// Files picked or dropped stay in this module as File objects (only references: nothing is read into memory). Chunks are
// cut with Blob.slice and sent with fetch, one at a time, so a 1 GB file needs no more memory than one chunk in flight.
// Wire protocol: docs/stripwolf-api.md, "Uploads".

const files = new Map();       // key -> File
const running = new Map();     // key -> AbortController
let nextKey = 1;
let leaveWarning = false;

function register(list) {
    const added = [];
    for (const file of list) {
        const key = 'f' + (nextKey++);
        files.set(key, file);
        added.push({ key, name: file.name, size: file.size });
    }
    return added;
}

/**
 * Wires a file input and a drop zone: picked or dropped files are registered and reported with
 * dotnet.FilesAdded(keys, names, sizes). The server decides what it accepts; the names are only shown as text.
 */
export function installPicker(input, zone, dotnet) {
    const report = list => {
        const added = register(Array.from(list || []));
        // plain arrays: interop with primitives only, nothing for the trimmer to remove
        if (added.length > 0) dotnet.invokeMethodAsync('FilesAdded', added.map(f => f.key), added.map(f => f.name), added.map(f => f.size)).catch(() => { });
    };
    const onChange = () => { report(input.files); input.value = ''; };
    const onOver = e => { e.preventDefault(); zone.classList.add('drag-over'); };
    const onLeave = () => zone.classList.remove('drag-over');
    const onDrop = e => {
        e.preventDefault();
        zone.classList.remove('drag-over');
        if (e.dataTransfer) report(e.dataTransfer.files);
    };
    input.addEventListener('change', onChange);
    zone.addEventListener('dragover', onOver);
    zone.addEventListener('dragleave', onLeave);
    zone.addEventListener('drop', onDrop);
    return {
        open() { input.click(); },
        dispose() {
            input.removeEventListener('change', onChange);
            zone.removeEventListener('dragover', onOver);
            zone.removeEventListener('dragleave', onLeave);
            zone.removeEventListener('drop', onDrop);
        }
    };
}

/** Lets go of a file (finished, cancelled or removed from the queue) */
export function forget(key) {
    const controller = running.get(key);
    if (controller) controller.abort();
    running.delete(key);
    files.delete(key);
}

/** Stops sending a file; the bytes the server has already received stay there */
export function pause(key) {
    const controller = running.get(key);
    if (controller) controller.abort();
}

const result = (status, offset, message) => [String(status), String(offset), message || ''];

async function errorOf(response) {
    let message = '';
    try {
        const text = await response.text();
        if (text.length < 8192 && text.trimStart().startsWith('{')) message = JSON.parse(text).message || '';
    } catch { /* not a Spring error body */ }
    const header = response.headers.get('Upload-Offset');
    return result(response.status, header === null ? -1 : Number(header), message);
}

/**
 * Sends a file from offset on, chunk by chunk (PATCH url?offset=N, application/octet-stream), and reports each
 * acknowledged offset with dotnet.Progress(key, offset). Resolves to [status, offset, message] (an array of primitives):
 * status 200 when everything is sent, 0 for a network failure, -1 when paused, -2 when the file is gone (page reloaded),
 * otherwise the HTTP status of the refused chunk; offset is the server's offset when it said so, else -1.
 */
export async function send(key, url, offset, chunkBytes, dotnet) {
    const file = files.get(key);
    if (!file) return result(-2, -1);
    if (running.has(key)) return result(409, -1);
    const controller = new AbortController();
    running.set(key, controller);
    try {
        while (offset < file.size) {
            const end = Math.min(file.size, offset + chunkBytes);
            let response;
            try {
                response = await fetch(url + '?offset=' + offset, {
                    method: 'PATCH',
                    body: file.slice(offset, end),
                    headers: { 'Content-Type': 'application/octet-stream', 'X-Requested-With': 'XMLHttpRequest' },
                    credentials: 'same-origin',
                    cache: 'no-store',
                    signal: controller.signal,
                });
            } catch {
                return result(controller.signal.aborted ? -1 : 0, -1);
            }
            if (!response.ok) return await errorOf(response);
            const acknowledged = Number(response.headers.get('Upload-Offset'));
            offset = Number.isFinite(acknowledged) && acknowledged > offset ? acknowledged : end;
            // the body (the session) is not needed: drain it so the connection can be reused
            try { await response.arrayBuffer(); } catch { /* ignore */ }
            dotnet.invokeMethodAsync('Progress', key, offset).catch(() => { });
            if (controller.signal.aborted) return result(-1, offset);
        }
        return result(200, offset);
    } finally {
        running.delete(key);
    }
}

function onBeforeUnload(e) {
    if (!leaveWarning) return;
    e.preventDefault();
    e.returnValue = '';
}

/** Asks the browser to confirm leaving the site while uploads are running */
export function setLeaveWarning(on) {
    if (on === leaveWarning) return;
    leaveWarning = on;
    if (on) window.addEventListener('beforeunload', onBeforeUnload);
    else window.removeEventListener('beforeunload', onBeforeUnload);
}
