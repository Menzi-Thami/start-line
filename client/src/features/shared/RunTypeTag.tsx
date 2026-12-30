import type { SessionType } from '../../lib/types'
import { runType, type RunFamily } from './run-type'
import './run-type-tag.css'

/** The run's type by name, with its colour beside it. The name carries the meaning, so colour is never the only clue. */
export function RunTypeTag({ session }: { session: { type: SessionType; title?: string | null } }) {
  return <TypeTag {...runType(session)} />
}

export function TypeTag({ family, label }: { family: RunFamily; label: string }) {
  return <span className={`run-type-tag type-${family}`}>{label}</span>
}
