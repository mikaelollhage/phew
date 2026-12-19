const assert = require('assert').strict;
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const SW_SOURCE_PATH = path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/sw.js');
const SW_TEMPLATE = fs.readFileSync(SW_SOURCE_PATH, 'utf8');

const tests = [];
function test(name, fn) {
    tests.push({ name, fn });
}

class FakeResponse {
    constructor(body, init = {}) {
        this.body = body;
        this.status = init.status ?? 200;
        this.statusText = init.statusText ?? 'OK';
        this.ok = this.status >= 200 && this.status < 300;
        this.headers = new Map(Object.entries(init.headers || {}).map(([k, v]) => [k.toLowerCase(), v]));
    }

    clone() {
        return new FakeResponse(this.body, {
            status: this.status,
            statusText: this.statusText,
            headers: Object.fromEntries(this.headers.entries())
        });
    }

    async text() {
        return String(this.body ?? '');
    }
}

class FakeRequest {
    constructor(input, init = {}) {
        this.url = typeof input === 'string'
            ? (input.startsWith('http') ? input : `https://phew.ollhage.home${input}`)
            : input.url;
        this.method = init.method || 'GET';
        this.mode = init.mode || 'cors';
        this.cache = init.cache || 'default';
        this.headers = new Map(Object.entries(init.headers || {}).map(([k, v]) => [k.toLowerCase(), v]));
    }
}

class FakeCacheStorage {
    constructor() {
        this.stores = new Map();
    }

    async open(name) {
        if (!this.stores.has(name)) {
            this.stores.set(name, new Map());
        }
        const entries = this.stores.get(name);
        return {
            async put(reqOrUrl, response) {
                const key = typeof reqOrUrl === 'string' ? reqOrUrl : new URL(reqOrUrl.url).pathname + new URL(reqOrUrl.url).search;
                entries.set(key, response.clone());
            },
            async match(reqOrUrl, options = {}) {
                const raw = typeof reqOrUrl === 'string' ? reqOrUrl : reqOrUrl.url;
                const parsed = new URL(raw, 'https://phew.ollhage.home');
                const targetFull = parsed.pathname + parsed.search;
                for (const [storedKey, resp] of entries.entries()) {
                    const storedParsed = new URL(storedKey, 'https://phew.ollhage.home');
                    const pathMatches = options.ignoreSearch
                        ? storedParsed.pathname === parsed.pathname
                        : (storedParsed.pathname + storedParsed.search) === targetFull;
                    if (!pathMatches) {
                        continue;
                    }
                    // Simulate strict Vary header check unless ignoreVary is set
                    const vary = resp.headers.get('vary');
                    if (vary && !options.ignoreVary && typeof reqOrUrl !== 'string') {
                        const reqAcceptEncoding = reqOrUrl.headers?.get('accept-encoding');
                        if (reqAcceptEncoding) {
                            continue;
                        }
                    }
                    return resp.clone();
                }
                return undefined;
            },
            async keys() {
                return Array.from(entries.keys());
            },
            async delete(key) {
                return entries.delete(key);
            }
        };
    }

    async keys() {
        return Array.from(this.stores.keys());
    }

    async delete(name) {
        return this.stores.delete(name);
    }
}

function createServiceWorkerEnv({
    cacheHash = 'hashv1',
    manifest = { version: 'v1', assets: [] },
    caches = new FakeCacheStorage(),
    fetchImpl
}) {
    const listeners = new Map();
    let skipWaitingCalled = false;
    let clientsClaimed = false;

    const sandbox = {
        URL,
        Request: FakeRequest,
        Response: FakeResponse,
        caches,
        fetch: fetchImpl,
        setTimeout,
        clearTimeout,
        location: new URL('https://phew.ollhage.home/sw.js'),
        importScripts(scriptUrl) {
            if (scriptUrl === '/service-worker-assets.js') {
                sandbox.self.assetsManifest = manifest;
                return;
            }
            throw new Error(`Unexpected importScripts: ${scriptUrl}`);
        },
        addEventListener(type, handler) {
            listeners.set(type, handler);
        },
        skipWaiting: async () => {
            skipWaitingCalled = true;
        },
        clients: {
            claim: async () => {
                clientsClaimed = true;
            },
            matchAll: async () => [],
            openWindow: async () => null
        }
    };
    sandbox.self = sandbox;

    const swCode = SW_TEMPLATE.replace('__OFFLINE_CACHE_HASH__', cacheHash);
    vm.runInNewContext(swCode, sandbox, { filename: 'sw.js' });

    return {
        sandbox,
        caches,
        wasSkipWaitingCalled: () => skipWaitingCalled,
        listeners,
        wasClientsClaimed: () => clientsClaimed,
        async runInstall() {
            let promise;
            listeners.get('install')({
                waitUntil(p) {
                    promise = p;
                }
            });
            await promise;
        },
        async runActivate() {
            let promise;
            listeners.get('activate')({
                waitUntil(p) {
                    promise = p;
                }
            });
            await promise;
        },
        async runFetch(request) {
            let promise = null;
            listeners.get('fetch')({
                request,
                respondWith(p) {
                    promise = p;
                }
            });
            return promise ? await promise : null;
        }
    };
}

test('schedule push shows the notification and opens its school day without an open client', async () => {
    const sw = createServiceWorkerEnv({});
    const url = '/schedule?datum=2027-03-28&member=1';
    const payload = { title: 'Läxa · Matte', body: 'Packa', tag: 'schedule-42', url };
    let shown, opened, pending;
    sw.sandbox.registration = { showNotification: async (title, options) => { shown = { title, ...options }; } };
    sw.sandbox.clients.openWindow = async value => { opened = value; };
    const waitUntil = task => { pending = task; };
    sw.listeners.get('push')({ data: { json: () => payload }, waitUntil });
    await pending;
    assert.equal(shown.title, payload.title);
    assert.equal(shown.body, payload.body);
    assert.equal(shown.tag, payload.tag);
    sw.listeners.get('notificationclick')({ notification: { data: shown.data, close() {} }, waitUntil });
    await pending;
    assert.equal(opened, url);
});

test('install precaches Fluent UI JS isolation modules and serves versioned query-string imports offline', async () => {
    const manifest = {
        version: 'fluent4132',
        assets: [
            { url: '_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js', hash: 'sha256-a' },
            { url: '_content/Microsoft.FluentUI.AspNetCore.Components/Components/TextField/FluentTextField.razor.js', hash: 'sha256-b' },
            { url: '_content/Microsoft.FluentUI.AspNetCore.Components/Components/Search/FluentSearch.razor.js', hash: 'sha256-c' },
            { url: '_content/Microsoft.FluentUI.AspNetCore.Components/Components/List/ListComponentBase.razor.js', hash: 'sha256-d' },
            { url: '_framework/dotnet.js', hash: 'sha256-e' },
            { url: 'Phew.Web.modules.json', hash: 'sha256-f' }
        ]
    };

    let isOffline = false;
    const sw = createServiceWorkerEnv({
        cacheHash: 'build1',
        manifest,
        fetchImpl: async (req) => {
            if (isOffline) {
                throw new TypeError('Failed to fetch');
            }
            const u = new URL(typeof req === 'string' ? req : req.url, 'https://phew.ollhage.home');
            return new FakeResponse(`/* asset:${u.pathname} */`, {
                status: 200,
                headers: { 'Content-Type': 'text/javascript', 'Vary': 'Accept-Encoding' }
            });
        }
    });

    await sw.runInstall();
    await sw.runActivate();
    assert.equal(sw.wasSkipWaitingCalled(), true);
    assert.equal(sw.wasClientsClaimed(), true);

    // Simulate going completely offline before Categories was ever visited online
    isOffline = true;

    const req = new FakeRequest(
        'https://phew.ollhage.home/_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js?v=4.13.2.25331',
        { headers: { 'Accept-Encoding': 'gzip, deflate, br' } }
    );
    const resp = await sw.runFetch(req);
    assert.ok(resp, 'SW must intercept and respond to versioned Fluent UI JS isolation import');
    assert.equal(resp.status, 200);
    assert.equal(
        await resp.text(),
        '/* asset:/_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js */'
    );
});

test('service worker upgrade replaces old dependency assets and evicts stale shell cache while preserving image cache', async () => {
    const sharedCaches = new FakeCacheStorage();
    const imageCache = await sharedCaches.open('phew-recipe-images-v1');
    await imageCache.put('/images/recipes/test.webp', new FakeResponse('img-bytes', { status: 200 }));

    const swV1 = createServiceWorkerEnv({
        cacheHash: 'build1',
        manifest: {
            version: 'v1',
            assets: [
                { url: '_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js', hash: 'sha256-v1' }
            ]
        },
        caches: sharedCaches,
        fetchImpl: async (req) => {
            const u = new URL(typeof req === 'string' ? req : req.url, 'https://phew.ollhage.home');
            return new FakeResponse(`v1:${u.pathname}`, { status: 200 });
        }
    });

    await swV1.runInstall();
    await swV1.runActivate();
    assert.deepEqual((await sharedCaches.keys()).sort(), ['phew-offline-shell-build1-v1', 'phew-recipe-images-v1']);

    // Now upgrade to v2 with updated Fluent UI module content
    let isOffline = false;
    const swV2 = createServiceWorkerEnv({
        cacheHash: 'build2',
        manifest: {
            version: 'v2',
            assets: [
                { url: '_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js', hash: 'sha256-v2' }
            ]
        },
        caches: sharedCaches,
        fetchImpl: async (req) => {
            if (isOffline) {
                throw new TypeError('Failed to fetch');
            }
            const u = new URL(typeof req === 'string' ? req : req.url, 'https://phew.ollhage.home');
            return new FakeResponse(`v2:${u.pathname}`, { status: 200 });
        }
    });

    await swV2.runInstall();
    await swV2.runActivate();

    assert.deepEqual((await sharedCaches.keys()).sort(), ['phew-offline-shell-build2-v2', 'phew-recipe-images-v1']);

    isOffline = true;
    const upgradedResp = await swV2.runFetch(new FakeRequest(
        'https://phew.ollhage.home/_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js?v=4.14.0.0'
    ));
    assert.equal(await upgradedResp.text(), 'v2:/_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js');
});

test('install aborts without skipWaiting when a required precache asset fails', async () => {
    const sw = createServiceWorkerEnv({
        cacheHash: 'build-fail',
        manifest: {
            version: 'v1',
            assets: [
                { url: '_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js', hash: 'sha256-v1' }
            ]
        },
        fetchImpl: async (req) => {
            const u = new URL(typeof req === 'string' ? req : req.url, 'https://phew.ollhage.home');
            if (u.pathname.endsWith('FluentInputLabel.razor.js')) {
                return new FakeResponse('Not Found', { status: 404 });
            }
            return new FakeResponse('ok', { status: 200 });
        }
    });

    await assert.rejects(() => sw.runInstall(), /precache failed/i);
    assert.equal(sw.wasSkipWaitingCalled(), false);
});

test('install precaches calm-day SVG illustrations and serves them offline independently of bounded recipe image eviction', async () => {
    const sharedCaches = new FakeCacheStorage();
    let isOffline = false;
    const sw = createServiceWorkerEnv({
        cacheHash: 'illustrations1',
        manifest: {
            version: 'v-illu',
            assets: [
                { url: 'images/illustrations/calm-day-light.svg', hash: 'sha256-light' },
                { url: 'images/illustrations/calm-day-dark.svg', hash: 'sha256-dark' },
                { url: 'images/illustrations/shopping-empty.svg', hash: 'sha256-shop-empty' },
                { url: 'images/illustrations/shopping-completed.svg', hash: 'sha256-shop-done' }
            ]
        },
        caches: sharedCaches,
        fetchImpl: async (req) => {
            if (isOffline) {
                throw new TypeError('Failed to fetch');
            }
            const u = new URL(typeof req === 'string' ? req : req.url, 'https://phew.ollhage.home');
            return new FakeResponse(`<svg data-asset="${u.pathname}"></svg>`, { status: 200 });
        }
    });

    await sw.runInstall();
    await sw.runActivate();

    // Fill bounded recipe image cache beyond 100 items
    for (let i = 0; i < 105; i++) {
        await sw.runFetch(new FakeRequest(`https://phew.ollhage.home/images/recipes/r${i}.webp`));
    }

    isOffline = true;

    const lightResp = await sw.runFetch(new FakeRequest('https://phew.ollhage.home/images/illustrations/calm-day-light.svg'));
    const darkResp = await sw.runFetch(new FakeRequest('https://phew.ollhage.home/images/illustrations/calm-day-dark.svg'));
    const shopEmptyResp = await sw.runFetch(new FakeRequest('https://phew.ollhage.home/images/illustrations/shopping-empty.svg'));
    const shopDoneResp = await sw.runFetch(new FakeRequest('https://phew.ollhage.home/images/illustrations/shopping-completed.svg'));
    assert.equal(lightResp.status, 200);
    assert.equal(darkResp.status, 200);
    assert.equal(shopEmptyResp.status, 200);
    assert.equal(shopDoneResp.status, 200);
    assert.equal(await lightResp.text(), '<svg data-asset="/images/illustrations/calm-day-light.svg"></svg>');
    assert.equal(await darkResp.text(), '<svg data-asset="/images/illustrations/calm-day-dark.svg"></svg>');
    assert.equal(await shopEmptyResp.text(), '<svg data-asset="/images/illustrations/shopping-empty.svg"></svg>');
    assert.equal(await shopDoneResp.text(), '<svg data-asset="/images/illustrations/shopping-completed.svg"></svg>');
});

(async () => {
    let passed = 0;
    for (const t of tests) {
        try {
            await t.fn();
            console.log(`PASS: ${t.name}`);
            passed++;
        } catch (err) {
            console.error(`FAIL: ${t.name}`);
            console.error(err);
            process.exitCode = 1;
        }
    }
    console.log(`Completed ${passed}/${tests.length} service worker offline tests.`);
})();
