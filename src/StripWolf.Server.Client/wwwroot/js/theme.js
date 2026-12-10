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

// Covers that do not exist (an unsupported or broken book has none: the server answers 404, as Komga) must not show the
// browser's broken-image icon: mark them so CSS shows the empty cover background instead. Reader pages handle errors themselves.
document.addEventListener('error', function (event) {
    var target = event.target;
    if (target && target.tagName === 'IMG' && !target.classList.contains('page-img')) {
        target.classList.add('img-missing');
    }
}, true);
document.addEventListener('load', function (event) {
    var target = event.target;
    if (target && target.tagName === 'IMG') {
        target.classList.remove('img-missing');
    }
}, true);
