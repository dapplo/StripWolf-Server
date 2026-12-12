// The page the app pairing QR code opens (<base>/pair.html#<code>): builds the stripwolf://pair link the app handles
// (docs/stripwolf-api.md, "Pairing") and opens it. A classic script file: the CSP forbids inline scripts.
(function () {
    var page = '/pair.html';
    var code = decodeURIComponent((location.hash || '').replace(/^#/, ''));
    // the base URL is where this page is served (it is what the QR code was made for), a path base included
    var path = location.pathname;
    var base = location.origin + (path.slice(-page.length) === page ? path.slice(0, -page.length) : path.replace(/\/[^\/]*$/, ''));
    // the long code only: 43 characters of base64url (anything else would be an injected link)
    if (!/^[A-Za-z0-9_-]{43}$/.test(code)) {
        document.getElementById('pair-invalid').classList.remove('hidden');
        return;
    }
    var link = 'stripwolf://pair?url=' + encodeURIComponent(base) + '&code=' + encodeURIComponent(code);
    // a one-time secret: keep it out of the address bar and the browser history
    try {
        history.replaceState(null, '', path);
    } catch (e) {
        // not allowed here: it expires within minutes anyway
    }
    document.getElementById('pair-host').textContent = location.host;
    var open = document.getElementById('pair-open');
    open.href = link;
    document.getElementById('pair-ready').classList.remove('hidden');
    // try at once (iOS asks "Open in StripWolf?"); browsers that need a tap get the button
    try {
        location.href = link;
    } catch (e) {
        // the button is there
    }
})();
