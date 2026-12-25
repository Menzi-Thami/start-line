import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { readFileSync } from 'node:fs'
import { validateReleaseAcceptance } from './release-acceptance.mjs'

const candidate = 'a'.repeat(40)
test('candidate may be pinned without manual sign-off', () => {
  for (const tested of [undefined, '', candidate]) assert.equal(validateReleaseAcceptance({ candidate, tested }).candidate, candidate)
  for (const tested of ['a'.repeat(7), 'b'.repeat(40)]) assert.throws(() => validateReleaseAcceptance({ candidate, tested }))
  assert.throws(() => validateReleaseAcceptance({ candidate: '' }))
})
test('production requires staging smoke and full CI', () => {
  const workflow = readFileSync(new URL('../.github/workflows/release.yml', import.meta.url), 'utf8')
  assert.match(workflow, /deploy-staging-only.yml\/runs\?head_sha=\$sha/)
  assert.match(workflow, /ci.yml\/runs\?head_sha=\$sha/)
  assert.doesNotMatch(workflow, /skip-staging-check|acceptance-confirmed|acceptance-evidence/)
})
