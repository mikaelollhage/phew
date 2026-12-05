// Isolated Service Worker for OFFLINE-1B shopping list prototype.
// Caches ONLY the prototype's own static shell assets on its own origin/port.
// Never caches production PHEW! pages, SignalR, Blazor resources, or APIs.

const CACHE_NAME = 'phew-offline-proto-v1';
const SHELL_ASSETS = [
    './',
    './index.html',
    './styles.css',
    './app.js',
    './store-model.js',
    './idb-store.js',
    './manifest.webmanifest',
    './icon.svg'
];

self.addEventListener('install', (event) => {
    event.waitUntil(
        caches.open(CACHE_NAME).then((cache) => cache.addAll(SHELL_ASSETS))
    );
    self.skipWaiting();
});

self.addEventListener('activate', (event) => {
    event.waitUntil((async () => {
        const keys = await caches.keys();
        await Promise.all(
            keys
                .filter((key) => key.startsWith('phew-offline-proto-') && key !== CACHE_NAME)
                .map((key) => caches.delete(key))
        );
        await self.clients.claim();
    })());
});

self.addEventListener('fetch', (event) => {
    const { request } = event;
    if (request.method !== 'GET') {
        return;
    }

    const url = new URL(request.url);
    if (url.origin !== self.location.origin) {
        return;
    }

    // Availability probe must always hit the network and never be served from cache.
    if (url.pathname.endsWith('/proto-ping.json')) {
        return;
    }

    if (request.mode === 'navigate') {
        event.respondWith((async () => {
            try {
                const networkResp = await fetch(request);
                if (networkResp && networkResp.ok) {
                    const cache = await caches.open(CACHE_NAME);
                    cache.put('./index.html', networkResp.clone());
                }
                return networkResp;
            } catch {
                const cached = await caches.match('./index.html');
                return cached || new Response('Offline', { status: 503, statusText: 'Offline' });
            }
        })());
        return;
    }

    event.respondWith((async () => {
        const cached = await caches.match(request, { ignoreSearch: true });
        if (cached) {
            return cached;
        }
        return fetch(request);
    })());
});
