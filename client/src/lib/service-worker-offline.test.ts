import { describe, expect, it, vi } from 'vitest'
import source from '../../public/sw.js?raw'

type Listener = (event: unknown) => void

/** A tiny Cache Storage keyed by path, enough for the worker's fetch handling. */
function cacheStorage(fetch: (request: Request | string) => Promise<Response>) {
  const store = new Map<string, Response>()
  const key = (request: Request | string) => new URL(typeof request === 'string' ? request : request.url, 'https://taperday.run').pathname
  const cache = {
    match: async (request: Request | string) => store.get(key(request))?.clone(),
    put: async (request: Request | string, response: Response) => void store.set(key(request), response.clone()),
    add: async (request: Request | string) => {
      const response = await fetch(typeof request === 'string' ? new Request(new URL(request, 'https://taperday.run')) : request)
      if (!response.ok) throw new Error('not ok')
      store.set(key(request), response)
    },
    keys: async () => [...store.keys()].map(path => new Request(new URL(path, 'https://taperday.run'))),
    delete: async (request: Request | string) => store.delete(key(request)),
  }
  return { store, caches: { open: async () => cache, match: cache.match, keys: async () => ['taperday-v5'], delete: async () => true } }
}

function worker(network: (url: string) => Response | Promise<Response>) {
  const listeners: Record<string, Listener> = {}
  const fetch = vi.fn(async (request: Request | string) => {
    const url = typeof request === 'string' ? request : request.url
    return network(url)
  })
  const { store, caches } = cacheStorage(fetch)
  const self = {
    location: new URL('https://taperday.run/sw.js?api=https%3A%2F%2Fapi.taperday.test'),
    addEventListener: (type: string, listener: Listener) => (listeners[type] = listener),
    registration: { showNotification: async () => undefined },
    clients: { matchAll: async () => [], openWindow: async () => null, claim: async () => undefined },
    skipWaiting: async () => undefined,
  }
  new Function('self', 'caches', 'fetch', source)(self, caches, fetch)
  const navigate = async (path: string) => {
    let response: Promise<Response> | undefined
    // A navigation request (the constructor won't make mode "navigate" outside a browser, so a plain stand-in).
    const request = { method: 'GET', mode: 'navigate', url: `https://taperday.run${path}` }
    listeners.fetch!({ request, respondWith: (p: Promise<Response>) => (response = p) })
    return response!
  }
  return { store, navigate, fetch }
}

const offline = () => Promise.reject(new TypeError('Failed to fetch'))
const page = '<!doctype html><link rel="stylesheet" href="/assets/index-abc123.css"><script type="module" src="/assets/index-def456.js"></script>'

describe('the service worker offline', () => {
  it('shows a "You’re offline" page instead of a blank screen when nothing is kept yet', async () => {
    const sw = worker(offline)
    const response = await sw.navigate('/?view=home')
    expect(response.status).toBe(503)
    const html = await response.text()
    expect(html).toContain('You’re offline')
    expect(html).toContain('href="/"')
  })

  it('keeps the scripts and styles a good page names, so the next launch works with no signal', async () => {
    const basic = (body: string) => Object.defineProperty(new Response(body, { status: 200, headers: { 'content-type': 'text/html' } }), 'type', { value: 'basic' })
    const sw = worker(url => basic(new URL(url).pathname.startsWith('/assets/') ? 'asset' : page))
    const response = await sw.navigate('/?view=home')
    expect(response.status).toBe(200)
    await vi.waitFor(() => {
      expect(sw.store.has('/')).toBe(true)
      expect(sw.store.has('/assets/index-abc123.css')).toBe(true)
      expect(sw.store.has('/assets/index-def456.js')).toBe(true)
    })
  })

  it('opens the kept copy when offline', async () => {
    const sw = worker(offline)
    sw.store.set('/', new Response(page, { headers: { 'content-type': 'text/html' } }))
    const response = await sw.navigate('/?view=home')
    expect(await response.text()).toBe(page)
  })
})
