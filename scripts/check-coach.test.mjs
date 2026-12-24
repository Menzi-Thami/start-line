import { check } from './check-coach.mjs'
import { test } from 'node:test'
import assert from 'node:assert/strict'
const resource = 'https://api.example.test/mcp/coach'
const issuer = 'https://id.example.test/tenant/v2.0'
const scope = 'api://test/Coach.Mcp'
const metadata = 'https://api.example.test/.well-known/oauth-protected-resource/mcp/coach'
function probe(options = {}) {
  return check(resource, issuer, scope, async (url, init) => {
    assert.equal(init.redirect, 'error')
    assert.equal(init.headers?.Authorization, undefined)
    if (url === metadata) return Response.json({resource, authorization_servers:[issuer], scopes_supported:[options.scope ?? scope]})
    if (url === resource) return new Response(null, {status: options.status ?? 401, headers:{
      'WWW-Authenticate': 'Bearer resource_metadata="' + metadata + '", scope="' + scope + '"'
    }})
    assert.equal(url, issuer + '/.well-known/openid-configuration')
    return Response.json({issuer, code_challenge_methods_supported: options.methods ?? ['S256'],
      authorization_endpoint: issuer + '/authorize', token_endpoint: issuer + '/token'})
  })
}
test('protected discovery', () => probe())
test('rejects ordinary application scope', () => assert.rejects(probe({scope:'Plans.ReadWrite'}), /Scope mismatch/))
test('rejects unprotected endpoint', () => assert.rejects(probe({status:200}), /challenge/))
test('requires advertised PKCE', () => assert.rejects(probe({methods:[]}), /S256/))
