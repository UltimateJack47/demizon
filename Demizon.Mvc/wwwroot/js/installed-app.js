// Loaded in <head> before the body, so that a page opened from the home screen is never drawn under the notch.
// The styles are in site.css under .demi-installed.
window.demizonApp = {
    isInstalled: () => navigator.standalone === true || matchMedia('(display-mode: standalone)').matches,

    // iPadOS introduces itself as a Mac, but no Mac has a touch screen.
    isIos: () => /iPhone|iPad|iPod/.test(navigator.userAgent)
        || (/Macintosh/.test(navigator.userAgent) && navigator.maxTouchPoints > 1),
};

if (demizonApp.isInstalled()) {
    document.documentElement.classList.add('demi-installed');
    // Without it the browser reports zero safe area insets. Not in _Layout: it would change the site in a browser too.
    document.querySelector('meta[name=viewport]').content += ', viewport-fit=cover';
}
