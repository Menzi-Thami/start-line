// Has "1 - Checks" already passed in full on exactly these files? Used by ci.yml on pushes to staging and main.
//
// A full green run leaves an artifact named after the git tree it tested. A tree id covers every file in the
// repository, workflows included, so the same id means the same code: nothing would be tested twice by accident, and
// one changed byte means everything runs. Anything missing, old or unclear also means everything runs.
import { appendFileSync } from 'node:fs'
import { pathToFileURL } from 'node:url'

const WORKFLOW = '.github/workflows/ci.yml'
/** A day: long enough to merge a green pull request, short enough that tools and dates haven't moved on. */
const FRESH_MS = 24 * 60 * 60 * 1000

export const artifactName = tree => `tested-tree-${tree}`

/** Whether this run is a finished, green, recent run of this repository's own checks. */
export function provesTree(run, { repositoryId, now = Date.now() }) {
  return !!run && run.path === WORKFLOW && ['pull_request', 'push'].includes(run.event)
    && run.status === 'completed' && run.conclusion === 'success'
    && run.repository?.id === repositoryId && run.head_repository?.id === repositoryId
    && now - Date.parse(run.updated_at) < FRESH_MS
}

/** The run that already tested this tree, or null. `get` reads a GitHub API path. */
export async function findProof(tree, { get, repository, now }) {
  if (!/^[0-9a-f]{40}$/.test(tree ?? '')) return null
  const repositoryId = (await get(`repos/${repository}`)).id
  if (!repositoryId) return null
  const { artifacts = [] } = await get(`repos/${repository}/actions/artifacts?name=${artifactName(tree)}&per_page=20`)
  for (const artifact of artifacts) {
    if (artifact.name !== artifactName(tree) || !artifact.workflow_run?.id) continue
    const run = await get(`repos/${repository}/actions/runs/${artifact.workflow_run.id}`)
    if (provesTree(run, { repositoryId, now })) return run
  }
  return null
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  const get = async path => {
    const response = await fetch(`https://api.github.com/${path}`, {
      headers: { authorization: `Bearer ${process.env.GH_TOKEN}`, accept: 'application/vnd.github+json' },
      signal: AbortSignal.timeout(20_000),
    })
    if (!response.ok) throw new Error(`GitHub answered ${response.status}`)
    return response.json()
  }
  let run = null
  try {
    run = await findProof(process.env.TREE, { get, repository: process.env.GITHUB_REPOSITORY })
  } catch (error) {
    console.log(`Couldn't look for an earlier run (${error.message}).`)
  }
  console.log(run ? `These exact files already passed in full: ${run.html_url}` : 'No full green run on these exact files: everything runs.')
  if (run) appendFileSync(process.env.GITHUB_OUTPUT, 'proven=true\n')
}
