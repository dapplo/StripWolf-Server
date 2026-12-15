// Starts Blazor in the UI language: the one chosen on this device (Account page), else the first of the browser's
// languages that StripWolf has, else English. Blazor then loads that language's texts and number formats.
// A classic script that runs after blazor.webassembly.js (autostart="false"): the CSP forbids inline scripts.
(function () {
    var supported = ['en', 'de', 'nl'];
    var texts = {
        en: { loading: 'Loading StripWolf…', error: 'StripWolf stopped working because of an unexpected error.', reload: 'Reload', dismiss: 'Dismiss' },
        de: { loading: 'StripWolf wird geladen…', error: 'StripWolf funktioniert wegen eines unerwarteten Fehlers nicht mehr.', reload: 'Neu laden', dismiss: 'Schließen' },
        nl: { loading: 'StripWolf wordt geladen…', error: 'StripWolf werkt niet meer door een onverwachte fout.', reload: 'Opnieuw laden', dismiss: 'Sluiten' },
    };

    var stored = null;
    try {
        stored = localStorage.getItem('sw.language');
    } catch (e) {
        // storage blocked: the browser's languages decide
    }
    var browser = (navigator.languages || [navigator.language || ''])
        .map(function (l) { return (l || '').slice(0, 2).toLowerCase(); })
        .filter(function (l) { return supported.indexOf(l) >= 0; })[0];
    var language = supported.indexOf(stored) >= 0 ? stored : browser || 'en';

    document.documentElement.lang = language;
    var t = texts[language];
    var boot = document.querySelector('.boot-text');
    if (boot) boot.textContent = t.loading;
    var error = document.getElementById('blazor-error-message');
    if (error) error.textContent = t.error;
    var reload = document.querySelector('#blazor-error-ui .reload');
    if (reload) reload.textContent = t.reload;
    var dismiss = document.querySelector('#blazor-error-ui .dismiss');
    if (dismiss) dismiss.setAttribute('aria-label', t.dismiss);

    Blazor.start({ applicationCulture: language });
})();
