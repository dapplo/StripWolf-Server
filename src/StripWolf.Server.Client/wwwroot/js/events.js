// Live updates: reads the server's event stream (GET api/stripwolf/v1/events, the StripWolf API's server-sent events) and hands the events to .NET.
// fetch instead of EventSource: the request carries X-Requested-With, so a 401 never opens the browser's password dialog.
// Reconnects with backoff (1 s doubling to 60 s); closes the stream when the tab has been hidden for a minute and opens it again
// when the tab is shown. .NET hears 'open' (after a gap: refresh, events may have been missed), 'closed' and 'unauthorized'.

const HIDDEN_CLOSE_MS = 60_000;
const BATCH_MS = 200;

export function connect(dotnet) {
    let controller = null;
    let retryDelay = 1000;
    let retryTimer = 0;
    let hiddenTimer = 0;
    let batchTimer = 0;
    let batch = [];
    let stopped = false;
    let paused = false;

    const notify = state => dotnet.invokeMethodAsync('OnStreamState', state).catch(() => { });

    const flush = () => {
        batchTimer = 0;
        if (batch.length === 0) return;
        const names = batch.map(e => e[0]);
        const data = batch.map(e => e[1]);
        batch = [];
        dotnet.invokeMethodAsync('OnEvents', names, data).catch(() => { });
    };

    const dispatch = block => {
        let name = 'message';
        const data = [];
        for (const line of block.split('\n')) {
            if (line.startsWith(':')) continue; // comment (keep-alive)
            const colon = line.indexOf(':');
            const field = colon < 0 ? line : line.slice(0, colon);
            let value = colon < 0 ? '' : line.slice(colon + 1);
            if (value.startsWith(' ')) value = value.slice(1);
            if (field === 'event') name = value;
            else if (field === 'data') data.push(value);
        }
        if (data.length === 0) return;
        batch.push([name, data.join('\n')]);
        if (!batchTimer) batchTimer = setTimeout(flush, BATCH_MS);
    };

    const scheduleRetry = () => {
        if (stopped || paused || retryTimer) return;
        retryTimer = setTimeout(() => { retryTimer = 0; open(); }, retryDelay);
        retryDelay = Math.min(retryDelay * 2, 60_000);
    };

    async function open() {
        if (stopped || paused || controller) return;
        const own = new AbortController();
        controller = own;
        try {
            const response = await fetch('api/stripwolf/v1/events', {
                headers: { 'Accept': 'text/event-stream', 'X-Requested-With': 'XMLHttpRequest' },
                credentials: 'same-origin',
                cache: 'no-store',
                signal: own.signal,
            });
            if (response.status === 401 || response.status === 403) {
                controller = null;
                notify('unauthorized');
                return; // .NET starts again after the next sign-in
            }
            if (!response.ok || !response.body) throw new Error('HTTP ' + response.status);
            retryDelay = 1000;
            notify('open');
            const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
            let buffer = '';
            for (; ;) {
                const { value, done } = await reader.read();
                if (done) break;
                buffer += value.replace(/\r\n?/g, '\n');
                let end;
                while ((end = buffer.indexOf('\n\n')) >= 0) {
                    dispatch(buffer.slice(0, end));
                    buffer = buffer.slice(end + 2);
                }
            }
        } catch {
            // network error or aborted: handled below
        }
        if (controller === own) controller = null;
        if (!own.signal.aborted) {
            flush();
            notify('closed');
            scheduleRetry();
        }
    }

    const close = () => {
        if (controller) controller.abort();
        controller = null;
        clearTimeout(retryTimer);
        retryTimer = 0;
    };

    const onVisibility = () => {
        if (document.hidden) {
            if (!hiddenTimer) hiddenTimer = setTimeout(() => { hiddenTimer = 0; paused = true; close(); notify('closed'); }, HIDDEN_CLOSE_MS);
        } else {
            clearTimeout(hiddenTimer);
            hiddenTimer = 0;
            if (paused) {
                paused = false;
                retryDelay = 1000;
                open();
            }
        }
    };
    document.addEventListener('visibilitychange', onVisibility);
    open();

    return {
        dispose() {
            stopped = true;
            document.removeEventListener('visibilitychange', onVisibility);
            clearTimeout(hiddenTimer);
            clearTimeout(batchTimer);
            close();
        }
    };
}
