// Taperday's service worker: the app's own files, so an installed Taperday opens fast and still opens with no signal.
// It keeps nothing of anyone's: the API and sign-in are on other hosts and pass straight through, never stored.
//
// - The page itself (any navigation): network first, so a new deploy always shows; the last good copy only when offline.
// - /assets/* (hashed, never change): cache first, kept after the first visit.
// - The boot stylesheet, icons and manifest: network first, kept for offline.
// - Offline with nothing kept yet: a small "You're offline" page instead of a blank screen.
// After a good page load, the scripts and styles it names are fetched into the cache too, so the next launch works
// with no signal even if those files were never opened before.
//
// Reminders, if the runner turned them on in Account: a push carries the whole message ({ title, body, url, tag }), so
// showing it needs nothing fetched. A tap opens Taperday on today's run, and only ever a page of Taperday's own.
//
// "Ran it?" prompts (a run from Strava matched a planned session) also carry `tick`, a key for that one session. Where
// the browser shows buttons on a notification (Android, desktop Chrome and Edge), "Tick it" posts the key to the API
// named when the worker was registered (`sw.js?api=`), and nowhere else; on iPhone a tap opens the app, ready to tick.
// The key is never stored: it lives in the notification until it's tapped or dismissed.
//
// Bump VERSION to drop everything stored by an older worker.

// Rotate the shell cache to evict old navigation responses whose metadata could retain callback query parameters.
const VERSION = 'taperday-v5'
const SHELL = '/'
const STATIC = ['/boot.css', '/favicon.svg', '/home-icon-192.png', '/manifest.webmanifest']
const MAX_ASSETS = 60
// Hashed files never change, so a kept copy is right whoever asks. Without this, a server that sends `Vary: Origin`
// can make a file kept in the background invisible to the page, which then fails to open offline.
const ANY_COPY = { ignoreVary: true }
const OPENS_AT = '/?view=home'
const API = apiOrigin(self.location.href)

self.addEventListener('install', (event) => {
  event.waitUntil(
    caches
      .open(VERSION)
      .then((cache) => Promise.all([
        cache.add(new Request(SHELL, { cache: 'reload' })).then(() => keepAssetsOf(cache)),
        ...STATIC.map((path) => cache.add(new Request(path, { cache: 'reload' })).catch(() => undefined)),
      ]))
      .catch(() => undefined)
      .then(() => self.skipWaiting()),
  )
})

self.addEventListener('activate', (event) => {
  event.waitUntil(
    caches
      .keys()
      .then((keys) => Promise.all(keys.filter((key) => key !== VERSION).map((key) => caches.delete(key))))
      .then(() => self.clients.claim()),
  )
})

self.addEventListener('fetch', (event) => {
  const request = event.request
  if (request.method !== 'GET') return
  const url = new URL(request.url)
  // The API, sign-in and anything else elsewhere: not ours to keep.
  if (url.origin !== self.location.origin) return

  if (request.mode === 'navigate') {
    event.respondWith(fromNetworkThenShell(request))
    return
  }
  if (url.pathname.startsWith('/assets/')) event.respondWith(fromCacheThenNetwork(request))
  else if (STATIC.includes(url.pathname)) event.respondWith(fromNetworkThenCache(request))
})

async function fromNetworkThenShell(request) {
  try {
    const response = await fetch(request)
    // Only a good page replaces the copy kept for offline use (a redirected one can't be replayed for a navigation).
    if (response.ok && response.type === 'basic' && !response.redirected) {
      const cache = await caches.open(VERSION)
      // Response.url is persisted by Cache Storage too. A callback URL can carry a one-use code or private route
      // parameters even though its HTML is public. Store the same shell bytes/headers without that URL metadata.
      const headers = new Headers(response.headers)
      // Fetch exposes decoded bytes. The synthetic response must not describe those bytes as still compressed.
      headers.delete('content-encoding')
      headers.delete('content-length')
      const shell = new Response(response.clone().body, { status: response.status, statusText: response.statusText, headers })
      await cache.put(SHELL, shell)
      // Not awaited by the page: the files are fetched in the background for the next offline launch.
      keepAssetsOf(cache).catch(() => undefined)
    }
    return response
  } catch {
    const kept = await caches.match(SHELL)
    return kept ?? offlinePage()
  }
}

// The hashed scripts, styles and fonts the kept page asks for, so it can start with no signal.
async function keepAssetsOf(cache) {
  const page = await cache.match(SHELL)
  if (!page) return
  const html = await page.text()
  const wanted = [...new Set(html.match(/\/assets\/[\w.-]+\.(?:js|css|woff2?)/g) ?? [])]
  for (const path of wanted) {
    if (!(await cache.match(path, ANY_COPY))) await cache.add(path).catch(() => undefined)
  }
  await trim(cache)
}

async function fromNetworkThenCache(request) {
  try {
    const response = await fetch(request)
    if (response.ok && response.type === 'basic') await (await caches.open(VERSION)).put(request, response.clone())
    return response
  } catch (error) {
    const kept = await caches.match(request)
    if (kept) return kept
    throw error
  }
}

// Shown only when there's no signal and no kept copy of the app yet. Self-contained: no files to fetch.
function offlinePage() {
  const html = `<!doctype html><html lang="en-GB"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>Taperday · Offline</title><style>
html{color-scheme:light dark;background:#e4e4e4;color:#3a3a3a;font:1rem/1.5 system-ui,sans-serif}
@media (prefers-color-scheme:dark){html{background:#0b0b0b;color:#c9c9c9}h1{color:#f2f2f2}}
body{margin:0;min-height:100vh;display:grid;place-content:center;gap:1rem;padding:1.5rem;text-align:center}
h1{margin:0;font-size:1.5rem;color:#111}p{margin:0;max-width:22rem}
a{justify-self:center;display:inline-block;padding:.75rem 1.5rem;border-radius:999px;background:#b4c7a8;color:#111;font-weight:700;text-decoration:none}
</style></head><body><h1>You’re offline</h1>
<p>Taperday needs a connection to open this time. Once it has opened online, your plan opens with no signal too.</p>
<a href="/">Try again</a></body></html>`
  return new Response(html, { status: 503, headers: { 'content-type': 'text/html; charset=utf-8', 'cache-control': 'no-store' } })
}

async function fromCacheThenNetwork(request) {
  const cache = await caches.open(VERSION)
  const kept = await cache.match(request, ANY_COPY)
  if (kept) return kept
  const response = await fetch(request)
  if (response.ok && response.type === 'basic') {
    await cache.put(request, response.clone())
    await trim(cache)
  }
  return response
}

// Each deploy brings new hashed files; keep only the newest few dozen so storage never grows without end.
async function trim(cache) {
  const keys = (await cache.keys()).filter((key) => new URL(key.url).pathname.startsWith('/assets/'))
  await Promise.all(keys.slice(0, Math.max(0, keys.length - MAX_ASSETS)).map((key) => cache.delete(key)))
}

self.addEventListener('push', (event) => {
  let message = {}
  try {
    message = event.data ? event.data.json() : {}
  } catch {
    // Not ours to read: still say something, as a push must show a notification.
  }
  const title = typeof message.title === 'string' && message.title ? message.title : 'Taperday'
  event.waitUntil(
    self.registration.showNotification(title, {
      body: typeof message.body === 'string' ? message.body : 'Open Taperday for today’s plan.',
      icon: '/home-icon-192.png',
      tag: typeof message.tag === 'string' ? message.tag : undefined,
      ...tickOptions(message),
    }),
  )
})

self.addEventListener('notificationclick', (event) => {
  event.notification.close()
  const data = event.notification.data || {}
  const url = pageOf(data.url)
  event.waitUntil(event.action === 'tick' && typeof data.tick === 'string' ? tick(data.tick, url, event.notification.tag) : openPage(url))
})

// The worker has no sign-in token and cannot infer whose opt-in is still current. Tell open pages to recheck;
// otherwise the next foreground visit detects the lost/rotated subscription and offers an authenticated repair.
// Never silently re-enable a device, store credentials here or associate an endpoint with a different account.
self.addEventListener('pushsubscriptionchange', (event) => {
  event.waitUntil(self.clients.matchAll({ type: 'window', includeUncontrolled: true })
    .then(windows => windows.forEach(client => client.postMessage({ type: 'push-subscription-changed' }))))
})

// What a notification carries: the page a tap opens and, on a "ran it?" prompt, its key and the "Tick it" button.
function tickOptions(message) {
  const url = pageOf(message.url)
  if (typeof message.tick !== 'string' || !message.tick) return { data: { url } }
  return { data: { url, tick: message.tick }, actions: [{ action: 'tick', title: 'Tick it' }] }
}

// Ticks the session straight from the notification, then says so. If that can't be done (offline, or the key has
// expired), the app opens on the session instead, so the runner can tick it there.
async function tick(token, url, tag) {
  try {
    const response = await fetch(`${API}/api/v1/ticks`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ token }),
    })
    if (!response.ok) return openPage(url)
    return self.registration.showNotification('Ticked off', {
      body: 'Open Taperday to say how it felt.',
      icon: '/home-icon-192.png',
      tag,
      data: { url },
    })
  } catch {
    return openPage(url)
  }
}

// The API's origin, from the worker's own address: an https origin, or this host when the API sits behind it.
function apiOrigin(href) {
  try {
    const named = new URL(href).searchParams.get('api')
    const api = named ? new URL(named) : null
    return api && (api.protocol === 'https:' || api.origin === self.location.origin) ? api.origin : self.location.origin
  } catch {
    return self.location.origin
  }
}

// Only a page on this host: a push can't send the runner anywhere else.
function pageOf(url) {
  if (typeof url !== 'string') return OPENS_AT
  try {
    const page = new URL(url, self.location.origin)
    return page.origin === self.location.origin ? page.pathname + page.search : OPENS_AT
  } catch {
    return OPENS_AT
  }
}

async function openPage(url) {
  const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
  const open = windows.find((client) => new URL(client.url).origin === self.location.origin)
  if (open) {
    const focused = await open.focus()
    return (focused || open).navigate(url).catch(() => self.clients.openWindow(url))
  }
  return self.clients.openWindow(url)
}
