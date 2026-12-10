// Applies the saved theme before Blazor starts (no flash). A classic script file: the CSP forbids inline scripts.
(function () {
    try {
        var theme = localStorage.getItem('sw.theme');
        if (theme === 'light' || theme === 'dark') {
            document.documentElement.setAttribute('data-theme', theme);
        }
    } catch (e) {
        // storage blocked: follow the system setting
    }
})();
