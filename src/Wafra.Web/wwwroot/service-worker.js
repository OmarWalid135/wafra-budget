// In development, always fetch from the network and do not enable offline support.
// This is because caching would make development more difficult (changes would not
// be reflected on the first load after each change).
self.addEventListener('fetch', () => { });

// SPEC v4 B: a tapped reminder focuses an open Wafra window (and hands it the deep link) or opens a new one.
self.addEventListener('notificationclick', event => {
    event.notification.close();
    const link = (event.notification.data && event.notification.data.link) || 'wafra://home';
    event.waitUntil((async () => {
        const scope = self.registration.scope;
        const all = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
        const client = all.find(c => c.url.startsWith(scope));
        if (client) {
            await client.focus();
            client.postMessage({ type: 'wafra-link', link });
        } else {
            await self.clients.openWindow(scope + '#link=' + encodeURIComponent(link) /* W65: fragment, never sent to the host */);
        }
    })());
});
