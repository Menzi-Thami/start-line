// Public discovery only. No bearer, runner ID, cookies or coaching payloads.
import { pathToFileURL } from 'node:url'
import assert from 'node:assert/strict'

export async function check(resource, issuer, scope, http = globalThis.fetch) {
  const url = new URL(resource)
  const auth = new URL(issuer)
  for (const u of [url, auth]) {
    assert(u.protocol === 'https:' && !u.username && !u.password && !u.search && !u.hash, 'Clean HTTPS URLs required')
  }
  assert.equal(url.pathname, '/mcp/coach')
  assert(scope.endsWith('/Coach.Mcp'), 'Expected a qualified Coach.Mcp scope')
  const get = async endpoint => {
    const res = await http(endpoint, { redirect: 'error', signal: AbortSignal.timeout(10000) })
    assert.equal(res.status, 200, 'Discovery endpoint unavailable')
    return res.json()
  }
  const metadata = new URL('/.well-known/oauth-protected-resource/mcp/coach', url).href
  const info = await get(metadata)
  assert.equal(info.resource, resource, 'Resource mismatch')
  assert.deepEqual(info.authorization_servers, [issuer], 'Issuer mismatch')
  assert.deepEqual(info.scopes_supported, [scope], 'Scope mismatch')
  const response = await http(resource, {
    method: 'POST', redirect: 'error', signal: AbortSignal.timeout(10000),
    headers: { Accept: 'application/json, text/event-stream', 'Content-Type': 'application/json' },
    body: JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'initialize', params: {
      protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'public-preflight', version: '1' }
    } })
  })
  assert.equal(response.status, 401, 'Expected unauthenticated challenge')
  const challenge = response.headers.get('www-authenticate') ?? ''
  assert(/^Bearer /i.test(challenge) && challenge.includes('resource_metadata="' + metadata + '"') &&
    challenge.includes('scope="' + scope + '"'), 'Missing MCP OAuth challenge')
  const discovery = await get(issuer.replace(/\/$/, '') + '/.well-known/openid-configuration')
  assert.equal(discovery.issuer, issuer, 'OIDC issuer mismatch')
  assert(discovery.code_challenge_methods_supported?.includes('S256'), 'Issuer does not advertise PKCE S256')
  for (const endpoint of [discovery.authorization_endpoint, discovery.token_endpoint])
    assert(new URL(endpoint).protocol === 'https:', 'Expected HTTPS OAuth endpoints')
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  try {
    const [resource, issuer, scope] = process.argv.slice(2)
    await check(resource, issuer, scope)
    console.log('Discovery passed. Test client registration, sign-in and tools in ChatGPT separately.')
  } catch (error) {
    console.error(error instanceof assert.AssertionError ? error.message.split('\n')[0] : 'Check arguments and network access.')
    process.exitCode = 1
  }
}
