import { pathToFileURL } from 'node:url'

export function validateReleaseAcceptance({ candidate, tested }) {
  if (!/^[a-f0-9]{40}$/.test(candidate ?? '') || (tested != null && tested !== '' && tested !== candidate)) {
    throw new Error('Release blocked: the optional full SHA must match the current staging candidate.')
  }
  return { candidate }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  validateReleaseAcceptance({ candidate: process.env.CANDIDATE_SHA, tested: process.env.TESTED_SHA })
}
