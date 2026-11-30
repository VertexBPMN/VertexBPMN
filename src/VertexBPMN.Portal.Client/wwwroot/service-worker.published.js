// Published Blazor assets are public. API, authentication and task data stay on the network.
importScripts('./service-worker-assets.js');

const cachePrefix = 'vertexbpmn-shell-';
const cacheName = cachePrefix + self.assetsManifest.version;
const scope = self.registration.scope;
const indexUrl = new URL('index.html', scope).href;
const shellAssets = new Set(self.assetsManifest.assets
    .filter(asset => !asset.url.endsWith('.map'))
    .map(asset => new URL(asset.url, scope).href));
// The hosted Blazor loader imports the stable dotnet.js alias served by MapStaticAssets.
shellAssets.add(new URL('_framework/dotnet.js', scope).href);

self.addEventListener('install', event => {
    event.waitUntil((async () => {
        const cache = await caches.open(cacheName);
        await cache.addAll([...shellAssets].map(url => new Request(url, { cache: 'reload' })));
        await self.skipWaiting();
    })());
});

self.addEventListener('activate', event => {
    event.waitUntil((async () => {
        const oldShellCaches = (await caches.keys()).filter(name => name.startsWith(cachePrefix) && name !== cacheName);
        await Promise.all(oldShellCaches.map(name => caches.delete(name)));
        await self.clients.claim();
    })());
});

self.addEventListener('fetch', event => {
    const request = event.request;
    if (request.method !== 'GET' || !request.url.startsWith(scope)) {
        return;
    }

    if (shellAssets.has(request.url)) {
        event.respondWith((async () => {
            const cache = await caches.open(cacheName);
            return (await cache.match(request)) || fetch(request);
        })());
        return;
    }

    const path = new URL(request.url).pathname;
    const basePath = new URL(scope).pathname;
    if (request.mode === 'navigate' && !path.startsWith(basePath + 'api/') &&
        !path.startsWith(basePath + 'authentication/') && !path.startsWith(basePath + 'signin-') &&
        !path.startsWith(basePath + 'signout-')) {
        event.respondWith((async () => {
            try {
                return await fetch(request);
            } catch {
                const cache = await caches.open(cacheName);
                return (await cache.match(indexUrl)) || Response.error();
            }
        })());
    }
});
