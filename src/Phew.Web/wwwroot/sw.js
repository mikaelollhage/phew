// Production Service Worker for PHEW!
// Provides Web Push notifications, PWA installability, and WASM/offline shell caching.
// Intentionally NEVER caches API/sync responses or SignalR circuits.

if (typeof importScripts === 'function') {
    importScripts('/service-worker-assets.js');
}

const ASSETS_VERSION = (self.assetsManifest && self.assetsManifest.version) ? `-${self.assetsManifest.version}` : '';
const OFFLINE_CACHE_NAME = `phew-offline-shell-__OFFLINE_CACHE_HASH__${ASSETS_VERSION}`;
const NAVIGATE_TIMEOUT_MS = 2500;
const PRECACHE_CONCURRENCY = 8;

const IMAGE_CACHE_NAME = 'phew-recipe-images-v1';
const MAX_CACHED_IMAGES = 100;

const OFFLINE_SHELL_ASSETS = [
    '/app.html',
    '/app.css',
    '/Phew.Client.styles.css',
    '/_framework/blazor.webassembly.js',
    '/js/cooking-helper.js',
    '/js/local-date.js',
    '/js/quick-nav.js',
    '/js/recipe-picker.js',
    '/js/swipe-gesture.js',
    '/js/calendar-push.js',
    '/js/wasm-realtime.js',
    '/js/pwa.js',
    '/js/offline/phew-offline-db.js',
    '/js/offline/shopping-sync-model.js',
    '/js/offline/shopping-offline-store.js',
    '/js/offline/shopping-sync-engine.js',
    '/js/offline/shopping-wasm-bridge.js',
    '/js/offline/todo-wasm-bridge.js',
    '/js/offline/tier2-snapshot-store.js',
    '/favicon.svg',
    '/icons/icon-192.png',
    '/icons/notification-badge.png',
    '/manifest.webmanifest',
    '/_content/Microsoft.FluentUI.AspNetCore.Components/Microsoft.FluentUI.AspNetCore.Components.lib.module.js'
];

const OFFLINE_SHELL_ASSET_SET = new Set(OFFLINE_SHELL_ASSETS);

function isWasmRoute(pathname) {
    return !pathname.startsWith('/api/');
}

async function handleBoundedImageRequest(request, url) {
    const cache = await caches.open(IMAGE_CACHE_NAME);
    const cached = await cache.match(url.pathname, { ignoreSearch: true });
    if (cached) {
        return cached;
    }
    try {
        const response = await fetch(request);
        if (response && response.ok) {
            await cache.put(url.pathname, response.clone());
            const keys = await cache.keys();
            if (keys.length > MAX_CACHED_IMAGES) {
                await Promise.all(keys.slice(0, keys.length - MAX_CACHED_IMAGES).map((k) => cache.delete(k)));
            }
        }
        return response;
    } catch (_) {
        return new Response('', { status: 404 });
    }
}

function normalizeManifestAssetUrl(rawUrl) {
    if (typeof rawUrl !== 'string') {
        return null;
    }
    const trimmed = rawUrl.trim();
    if (!trimmed) {
        return null;
    }
    return trimmed.startsWith('/') ? trimmed : `/${trimmed}`;
}

function getManifestPrecacheUrls() {
    if (!self.assetsManifest || !Array.isArray(self.assetsManifest.assets)) {
        return [];
    }
    return self.assetsManifest.assets
        .map((a) => (a && typeof a.url === 'string') ? normalizeManifestAssetUrl(a.url) : null)
        .filter((url) => url !== null && (
            url.startsWith('/_framework/') ||
            url.startsWith('/_content/') ||
            url.startsWith('/images/illustrations/') ||
            url === '/Phew.Web.modules.json'
        ));
}

async function precacheAssetsBounded(cache, urls, concurrency) {
    const queue = urls.slice();
    const workerCount = Math.max(1, Math.min(concurrency, queue.length));
    const failed = [];

    const workers = Array.from({ length: workerCount }, async () => {
        while (queue.length > 0) {
            const url = queue.shift();
            if (!url) {
                continue;
            }
            try {
                const response = await fetch(new Request(url, { cache: 'reload' }));
                if (!response || !response.ok) {
                    failed.push(`${url} (HTTP ${response ? response.status : 'no-response'})`);
                    continue;
                }
                await cache.put(url, response);
            } catch (err) {
                failed.push(`${url} (${err && err.message ? err.message : 'network error'})`);
            }
        }
    });

    await Promise.all(workers);
    if (failed.length > 0) {
        throw new Error(`Service worker precache failed for ${failed.length} asset(s): ${failed.slice(0, 5).join(', ')}`);
    }
}

self.addEventListener('install', (event) => {
    event.waitUntil((async () => {
        const cache = await caches.open(OFFLINE_CACHE_NAME);
        const manifestAssets = getManifestPrecacheUrls();
        const allAssets = Array.from(new Set([...OFFLINE_SHELL_ASSETS, ...manifestAssets]));
        await precacheAssetsBounded(cache, allAssets, PRECACHE_CONCURRENCY);
        await self.skipWaiting();
    })());
});

self.addEventListener('activate', (event) => {
    event.waitUntil((async () => {
        const keys = await caches.keys();
        await Promise.all(
            keys
                .filter((key) => (key.startsWith('phew-offline-shell-') || key.startsWith('phew-poc-wasm-')) && key !== OFFLINE_CACHE_NAME)
                .map((key) => caches.delete(key))
        );
        await self.clients.claim();
    })());
});

async function fetchWithBoundedTimeout(request, timeoutMs) {
    if (typeof AbortController !== 'function') {
        return fetch(request);
    }
    const controller = new AbortController();
    const timerId = setTimeout(() => controller.abort(), timeoutMs);
    try {
        return await fetch(request, { signal: controller.signal });
    } finally {
        clearTimeout(timerId);
    }
}

self.addEventListener('fetch', (event) => {
    const { request } = event;
    if (request.method !== 'GET') {
        return;
    }

    const url = new URL(request.url);
    if (url.origin !== self.location.origin) {
        return;
    }

    // Never intercept API or SignalR requests.
    if (url.pathname.startsWith('/api/') ||
        url.pathname.startsWith('/_blazor')) {
        return;
    }

    if (url.pathname.startsWith('/images/') && !url.pathname.startsWith('/images/illustrations/')) {
        event.respondWith(handleBoundedImageRequest(request, url));
        return;
    }

    if (request.mode === 'navigate') {
        event.respondWith((async () => {
            const cache = await caches.open(OFFLINE_CACHE_NAME);
            const cachedApp = await cache.match('/app.html');
            if (cachedApp) {
                return cachedApp;
            }
            try {
                const networkResp = await fetchWithBoundedTimeout(request, NAVIGATE_TIMEOUT_MS);
                if (networkResp && networkResp.ok) {
                    await cache.put('/app.html', networkResp.clone());
                }
                return networkResp;
            } catch (_) {
                return new Response('Offline', {
                    status: 503,
                    statusText: 'Offline',
                    headers: { 'Content-Type': 'text/plain; charset=utf-8' }
                });
            }
        })());
        return;
    }

    if (url.pathname.startsWith('/_framework/') ||
        url.pathname.startsWith('/_content/') ||
        url.pathname.startsWith('/images/illustrations/') ||
        url.pathname === '/Phew.Web.modules.json' ||
        OFFLINE_SHELL_ASSET_SET.has(url.pathname)) {
        event.respondWith((async () => {
            const cache = await caches.open(OFFLINE_CACHE_NAME);
            const matchOptions = { ignoreSearch: true, ignoreVary: true };
            const cached = await cache.match(url.pathname, matchOptions)
                || await cache.match(request, matchOptions);
            if (cached) {
                return cached;
            }
            const networkResp = await fetch(request);
            if (networkResp && networkResp.ok) {
                await cache.put(url.pathname, networkResp.clone());
            }
            return networkResp;
        })());
        return;
    }

    return;
});

function sanitizeInternalUrl(rawUrl) {
    if (typeof rawUrl !== 'string') {
        return '/kalender';
    }

    const trimmed = rawUrl.trim();
    if (!trimmed.startsWith('/') || trimmed.startsWith('//')) {
        return '/kalender';
    }

    return trimmed;
}

self.addEventListener('push', (event) => {
    let payload = {};
    if (event.data) {
        try {
            payload = event.data.json() || {};
        } catch {
            try {
                payload = { body: event.data.text() };
            } catch {
                payload = {};
            }
        }
    }

    const title = typeof payload.title === 'string' && payload.title.trim().length > 0
        ? payload.title.trim()
        : 'Kalenderpåminnelse';
    const body = typeof payload.body === 'string' && payload.body.trim().length > 0
        ? payload.body.trim()
        : 'Du har en kommande händelse i familjekalendern.';
    const tag = typeof payload.tag === 'string' && payload.tag.trim().length > 0
        ? payload.tag.trim()
        : 'phew-calendar';
    const url = sanitizeInternalUrl(payload.url);

    event.waitUntil(
        self.registration.showNotification(title, {
            body: body,
            icon: '/icons/icon-192.png',
            badge: '/icons/notification-badge.png',
            tag: tag,
            renotify: false,
            data: { url: url }
        })
    );
});

self.addEventListener('notificationclick', (event) => {
    event.notification.close();

    const targetUrl = sanitizeInternalUrl(event.notification?.data?.url);

    event.waitUntil((async () => {
        const allClients = await self.clients.matchAll({
            type: 'window',
            includeUncontrolled: true
        });

        for (const client of allClients) {
            if ('focus' in client) {
                try {
                    const clientUrl = new URL(client.url);
                    if (clientUrl.origin === self.location.origin) {
                        await client.focus();
                        if ('navigate' in client) {
                            await client.navigate(targetUrl);
                        }
                        return;
                    }
                } catch {
                    // Ignore malformed client URL and continue
                }
            }
        }

        if (self.clients.openWindow) {
            await self.clients.openWindow(targetUrl);
        }
    })());
});
