/* Wafra | وفرة service worker: cache-first app shell.
 *
 * RELEASE RULE: bump CACHE_VERSION on every deploy that changes any file in
 * PRECACHE. With cache-first, the cache version is the only thing that tells
 * installed clients to fetch new code.
 *
 * All URLs are relative to this file, so the app works at "/" or under a
 * sub-path such as "/wafra/".
 */
'use strict';

var CACHE_PREFIX = 'wafra-';
var CACHE_VERSION = CACHE_PREFIX + 'v2';

var PRECACHE = [
  './',
  './index.html',
  './styles.css',
  './i18n.js',
  './core.js',
  './app.js',
  './manifest.webmanifest',
  './icon.svg',
  './icon-192.png',
  './icon-512.png',
  './apple-touch-icon.png'
];

var INDEX_URL = new URL('./index.html', self.location).href;

self.addEventListener('install', function (event) {
  event.waitUntil(
    caches.open(CACHE_VERSION)
      .then(function (cache) {
        // cache: 'reload' skips the browser HTTP cache, so a new SW version
        // never precaches stale copies of the assets.
        return cache.addAll(PRECACHE.map(function (url) {
          return new Request(url, { cache: 'reload' });
        }));
      })
      .then(function () { return self.skipWaiting(); })
  );
});

self.addEventListener('activate', function (event) {
  event.waitUntil(
    caches.keys()
      .then(function (keys) {
        return Promise.all(keys.map(function (key) {
          // Only remove our own old caches; never touch other apps on the same origin.
          if (key.indexOf(CACHE_PREFIX) === 0 && key !== CACHE_VERSION) {
            return caches.delete(key);
          }
          return undefined;
        }));
      })
      .then(function () { return self.clients.claim(); })
  );
});

self.addEventListener('fetch', function (event) {
  var req = event.request;
  if (req.method !== 'GET') return;

  var url = new URL(req.url);
  if (url.origin !== self.location.origin) return; // let the browser handle cross-origin

  var isNavigation = req.mode === 'navigate';

  // Navigations ignore the query string, so "./?add=1" (the manifest
  // shortcut) and "./?anything" are served the cached app shell. The app
  // itself reads location.search.
  event.respondWith(
    caches.match(req, { ignoreSearch: isNavigation })
      .then(function (cached) {
        if (cached) return cached;
        if (isNavigation && url.search) {
          return caches.match(INDEX_URL); // undefined → network below
        }
        return cached;
      })
      .then(function (cached) {
        if (cached) return cached;

        return fetch(req)
          .then(function (res) {
            // Cache successful same-origin responses for the next offline visit.
            // Skip URLs with a query string so the cache can't grow without bound.
            if (res && res.ok && res.type === 'basic' && !url.search) {
              var copy = res.clone();
              event.waitUntil(
                caches.open(CACHE_VERSION).then(function (cache) { return cache.put(req, copy); })
              );
            }
            return res;
          })
          .catch(function () {
            // Offline and not cached: page loads fall back to the app shell.
            if (isNavigation) return caches.match(INDEX_URL);
            return Response.error();
          });
      })
  );
});
