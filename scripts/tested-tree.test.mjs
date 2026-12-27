import { strict as assert } from 'node:assert'
import { readFileSync } from 'node:fs'
import { test } from 'node:test'
import { artifactName, findProof, provesTree } from './tested-tree.mjs'

const tree = 'a'.repeat(40)
const now = Date.parse('2026-12-28T12:00:00Z')
const green = {
  id: 7, path: '.github/workflows/ci.yml', event: 'pull_request', status: 'completed', conclusion: 'success',
  repository: { id: 1 }, head_repository: { id: 1 }, updated_at: '2026-12-28T11:00:00Z',
}
const github = (run, artifacts = [{ name: artifactName(tree), workflow_run: { id: 7 } }]) => ({
  repository: 'o/r', now,
  get: async path => path === 'repos/o/r' ? { id: 1 } : path.includes('/artifacts?') ? { artifacts } : run,
})

test('the same files are not tested again after a full green run', async () => {
  assert.equal((await findProof(tree, github(green)))?.id, 7)
  assert.equal((await findProof(tree, github({ ...green, event: 'push' })))?.id, 7)
})
test('anything short of a recent, green run of our own checks tests everything', async () => {
  for (const wrong of [
    { conclusion: 'failure' }, { conclusion: 'cancelled' }, { status: 'in_progress', conclusion: null },
    { path: '.github/workflows/other.yml' }, { event: 'workflow_dispatch' }, { head_repository: { id: 2 } },
    { head_repository: null }, { updated_at: '2026-12-27T11:59:00Z' }, { updated_at: undefined },
  ]) assert.equal(await findProof(tree, github({ ...green, ...wrong })), null, JSON.stringify(wrong))
  assert.equal(provesTree(undefined, { repositoryId: 1, now }), false)
})
test('no record, another tree or an unreadable tree tests everything', async () => {
  assert.equal(await findProof(tree, github(green, [])), null)
  assert.equal(await findProof(tree, github(green, [{ name: artifactName('b'.repeat(40)), workflow_run: { id: 7 } }])), null)
  for (const bad of [undefined, '', 'HEAD', 'a'.repeat(39)]) assert.equal(await findProof(bad, github(green)), null)
})
test('only a run that passed every suite is recorded, and a pull request never skips on it', () => {
  const workflow = readFileSync(new URL('../.github/workflows/ci.yml', import.meta.url), 'utf8').replaceAll('\r\n', '\n')
  const record = workflow.slice(workflow.indexOf('\n  tested-tree:'))
  assert.match(record, /needs: \[changes, backend, frontend, e2e, connections\]/)
  for (const job of ['backend', 'frontend', 'e2e', 'connections']) assert.ok(record.includes(`needs.${job}.result == 'success'`), job)
  assert.ok(record.includes("needs.changes.outputs.code == 'true'"))
  assert.match(workflow, /if: github\.event_name == 'push'\n\s+continue-on-error: true\n(?:.*\n){1,6}\s+run: node scripts\/tested-tree\.mjs/)
})
