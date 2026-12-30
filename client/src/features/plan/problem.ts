import { ApiError } from '../../lib/api-client'

/** What went wrong, in the API's own words where it has some. */
export function problemMessage(error: unknown): string {
  if (error instanceof ApiError) return Object.values(error.fieldErrors).flat()[0] ?? error.message
  return error instanceof Error ? error.message : 'That didn’t work. Try again.'
}
