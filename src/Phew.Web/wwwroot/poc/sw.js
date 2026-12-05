// Isolated Service Worker for ARCH-OFFLINE-1B Blazor WebAssembly POC (scope: /poc/).
// Completely separate from production /sw.js and uses its own cache prefix 'phew-poc-wasm-'.

const POC_CACHE_PREFIX = 'phew-poc-wasm-';
const POC_CACHE_NAME = `${POC_CACHE_PREFIX}__POC_CACHE_HASH__`;

const POC_SHELL_ASSETS = [
    '/poc/shopping',
    '/poc/manifest.webmanifest',
    '/poc/poc-shopping-bridge.js',
    '/poc/_framework/blazor.webassembly.js',
    '/app.css',
    '/css/offline-shopping.css',
    '/js/offline/phew-offline-db.js',
    '/js/offline/shopping-sync-model.js',
    '/js/offline/shopping-offline-store.js',
    '/js/offline/shopping-sync-engine.js',
    '/favicon.svg',
    '/icons/icon-192.png',
    '/icons/icon-512.png',
    '/_content/Microsoft.FluentUI.AspNetCore.Components/Microsoft.FluentUI.AspNetCore.Components.lib.module.js',
    '/_content/Microsoft.FluentUI.AspNetCore.Components/Components/DesignSystemProvider/FluentDesignTheme.razor.js'
];

self.addEventListener('install', (event) => {
    event.waitUntil((async () => {
        const cache = await caches.open(POC_CACHE_NAME);
        await Promise.all(POC_SHELL_ASSETS.map(async (url) => {
            try {
                const response = await fetch(new Request(url, { cache: 'reload' }));
                if (response && response.ok) {
                    await cache.put(url, response);
                }
            } catch (_) {
                // Ignore individual optional asset fetch failures
            }
        }));
        await self.skipWaiting();
    })());
});

self.addEventListener('activate', (event) => {
    event.waitUntil((async () => {
        const keys = await caches.keys();
        await Promise.all(
            keys
                .filter((key) => key.startsWith(POC_CACHE_PREFIX) && key !== POC_CACHE_NAME)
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

    if (url.pathname.startsWith('/api/')) {
        return;
    }

    if (request.mode === 'navigate') {
        event.respondWith((async () => {
            const cache = await caches.open(POC_CACHE_NAME);
            const cached = await cache.match('/poc/shopping');
            if (cached) {
                return cached;
            }
            const response = await fetch(request);
            if (response && response.ok) {
                await cache.put('/poc/shopping', response.clone());
            }
            return response;
        })());
        return;
    }

    event.respondWith((async () => {
        const cache = await caches.open(POC_CACHE_NAME);
        const cached = await cache.match(url.pathname, { ignoreSearch: true })
            || await cache.match(request, { ignoreSearch: true });
        if (cached) {
            return cached;
        }
        const response = await fetch(request);
        if (response && response.ok) {
            await cache.put(url.pathname, response.clone());
        }
        return response;
    })());
});
