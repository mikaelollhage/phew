// Production Service Worker for PHEW!
// Provides Web Push notifications, PWA installability, and explicit offline-shopping shell caching.
// Intentionally NEVER caches server-rendered Blazor pages, SignalR circuits, API/sync responses, or uploaded images.

const OFFLINE_CACHE_NAME = 'phew-offline-shell-__OFFLINE_CACHE_HASH__';
const NAVIGATE_TIMEOUT_MS = 2500;

const OFFLINE_SHELL_ASSETS = [
    '/offline-shopping.html',
    '/app.css',
    '/css/offline-shopping.css',
    '/js/offline/phew-offline-db.js',
    '/js/offline/shopping-sync-model.js',
    '/js/offline/shopping-offline-store.js',
    '/js/offline/shopping-sync-engine.js',
    '/js/offline/offline-transition-coordinator.js',
    '/js/offline/offline-shopping-app.js',
    '/favicon.svg',
    '/icons/icon-192.png',
    '/manifest.webmanifest'
];

const OFFLINE_SHELL_ASSET_SET = new Set(OFFLINE_SHELL_ASSETS);

self.addEventListener('install', (event) => {
    event.waitUntil((async () => {
        const cache = await caches.open(OFFLINE_CACHE_NAME);
        await cache.addAll(OFFLINE_SHELL_ASSETS);
        await self.skipWaiting();
    })());
});

self.addEventListener('activate', (event) => {
    event.waitUntil((async () => {
        const keys = await caches.keys();
        await Promise.all(
            keys
                .filter((key) => key.startsWith('phew-offline-shell-') && key !== OFFLINE_CACHE_NAME)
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

    // Never intercept API, SignalR, Blazor framework, or uploaded image requests.
    if (url.pathname.startsWith('/api/') ||
        url.pathname.startsWith('/_blazor') ||
        url.pathname.startsWith('/_framework/') ||
        url.pathname.startsWith('/images/')) {
        return;
    }

    if (request.mode === 'navigate') {
        event.respondWith((async () => {
            try {
                const networkResp = await fetchWithBoundedTimeout(request, NAVIGATE_TIMEOUT_MS);
                if (networkResp && networkResp.status < 502) {
                    return networkResp;
                }
            } catch (_) {
                // Server unreachable, timed out, or browser offline -> fall through to offline shell
            }

            const cachedShell = await caches.match('/offline-shopping.html');
            return cachedShell || new Response('Offline', {
                status: 503,
                statusText: 'Offline',
                headers: { 'Content-Type': 'text/plain; charset=utf-8' }
            });
        })());
        return;
    }

    if (!OFFLINE_SHELL_ASSET_SET.has(url.pathname)) {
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
            badge: '/icons/icon-192.png',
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
