// Registers the offline service worker. External file (not inline) so the CSP can allow scripts from 'self' only.
if ('serviceWorker' in navigator) {
    navigator.serviceWorker.register('service-worker.js', { updateViaCache: 'none' }).catch(function () { });
}
