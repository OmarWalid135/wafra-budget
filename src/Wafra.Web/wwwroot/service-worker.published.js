// Wafra offline service worker (published builds only; the dev build uses service-worker.js).
// Cache-first for every asset listed in service-worker-assets.js (generated at publish with SRI hashes);
// navigations are answered with the cached index.html so the app opens offline, including ./?add=1.
// A new deploy changes assetsManifest.version -> new cache; old caches are deleted on activate.
// See https://aka.ms/blazor-offline-considerations

self.importScripts('./service-worker-assets.js');
self.addEventListener('install', event => event.waitUntil(onInstall(event)));
self.addEventListener('activate', event => event.waitUntil(onActivate(event)));
self.addEventListener('fetch', event => {
    // Never cache (and never answer from cache) ad traffic: let the browser go straight to the network.
    if (isNeverCache(event.request)) return;
    event.respondWith(onFetch(event));
});

// Ads (AdSense) origins: always network, never stored in the offline cache.
const neverCacheHosts = [ /(^|\.)googlesyndication\.com$/, /(^|\.)doubleclick\.net$/, /(^|\.)googleadservices\.com$/, /(^|\.)adtrafficquality\.google$/, /(^|\.)fundingchoicesmessages\.google\.com$/ ];
function isNeverCache(request) {
    try { return neverCacheHosts.some(re => re.test(new URL(request.url).hostname)); } catch { return false; }
}

const offlineAssetsInclude = [ /\.dll$/, /\.pdb$/, /\.wasm/, /\.html/, /\.js$/, /\.json$/, /\.css$/, /\.woff$/, /\.png$/, /\.jpe?g$/, /\.gif$/, /\.ico$/, /\.blat$/, /\.dat$/, /\.webmanifest$/ ];
const offlineAssetsExclude = [ /^service-worker\.js$/ ];

// Wafra: the base path is derived from the registration scope (the folder that serves
// service-worker.js), so the same build works at "/" and under a subpath such as "/wafra/".
const baseUrl = new URL(self.registration ? self.registration.scope : './', self.location.href);
const manifestUrlList = self.assetsManifest.assets.map(asset => new URL(asset.url, baseUrl).href);

// W14: caches are per registration scope. Several Wafra builds (or other Blazor apps) can live on one origin
// under different subpaths (/, /wafra/, /wafra-beta/); each one only ever creates and deletes its own caches.
// encodeURIComponent() never emits '|', so the '|' terminator makes one scope's prefix unable to match another's.
const scopePath = baseUrl.pathname;
const cacheNamePrefix = `wafra-offline:${encodeURIComponent(scopePath)}|`;
const cacheName = `${cacheNamePrefix}${self.assetsManifest.version}`;

async function onInstall(event) {
    console.info('Service worker: Install');

    // Fetch and cache all matching items from the assets manifest
    const assetsRequests = self.assetsManifest.assets
        .filter(asset => offlineAssetsInclude.some(pattern => pattern.test(asset.url)))
        .filter(asset => !offlineAssetsExclude.some(pattern => pattern.test(asset.url)))
        .map(asset => new Request(new URL(asset.url, baseUrl).href, { integrity: asset.hash, cache: 'no-cache' }));
    await caches.open(cacheName).then(cache => cache.addAll(assetsRequests));
}

async function onActivate(event) {
    console.info('Service worker: Activate');

    // Delete older caches of THIS scope only (never another subpath's caches on the same origin).
    const cacheKeys = await caches.keys();
    await Promise.all(cacheKeys
        .filter(key => key.startsWith(cacheNamePrefix) && key !== cacheName)
        .map(key => caches.delete(key)));
}

async function onFetch(event) {
    let cachedResponse = null;
    if (event.request.method === 'GET') {
        // For all navigation requests, try to serve index.html from cache,
        // unless that request is for an offline resource.
        // If you need some URLs to be server-rendered, edit the following check to exclude those URLs
        const shouldServeIndexHtml = event.request.mode === 'navigate'
            && !manifestUrlList.some(url => url === event.request.url);

        const request = shouldServeIndexHtml ? new URL('index.html', baseUrl).href : event.request;
        const cache = await caches.open(cacheName);
        cachedResponse = await cache.match(request);
    }

    return cachedResponse || fetch(event.request);
}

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
            await self.clients.openWindow(scope + '?link=' + encodeURIComponent(link));
        }
    })());
});
