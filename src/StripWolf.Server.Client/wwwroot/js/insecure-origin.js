// Lets the client start on a plain-HTTP address other than localhost (http://nas:25600, http://192.168.1.10:25600).
// Browsers expose crypto.subtle only in secure contexts (HTTPS, localhost). The .NET WebAssembly loader refuses to start
// without it, although the runtime only uses it for an optional startup cache that it skips on insecure origins anyway.
// So on such an origin give it a stand-in whose methods fail like an unsupported operation; nothing else uses crypto.subtle.
// A classic script that runs before blazor.webassembly.js: the CSP forbids inline scripts.
(function () {
    if (window.isSecureContext || !window.crypto || window.crypto.subtle) {
        return;
    }
    var unavailable = function () {
        return Promise.reject(new DOMException('crypto.subtle needs a secure context (HTTPS or localhost)', 'NotSupportedError'));
    };
    var subtle = {};
    ['decrypt', 'deriveBits', 'deriveKey', 'digest', 'encrypt', 'exportKey', 'generateKey', 'importKey', 'sign', 'unwrapKey', 'verify', 'wrapKey']
        .forEach(function (name) { subtle[name] = unavailable; });
    try {
        Object.defineProperty(window.crypto, 'subtle', { value: Object.freeze(subtle), configurable: true });
    } catch (e) {
        // the browser does not allow it: the loader reports its own error
    }
})();
