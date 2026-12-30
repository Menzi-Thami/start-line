import type { GeneratePlanRequest } from '../../lib/types'

interface Props {
  /** The runner's saved plan for this race. */
  saved: GeneratePlanRequest
  busy: boolean
  onSaveOthers: () => void
  onOpenSaved: () => void
}

/** Saving never makes a plan easier or harder, because the runner sees the new weeks first. These are the two ways on from there. */
export function LevelKept({ saved, busy, onSaveOthers, onOpenSaved }: Props) {
  return (
    <div role="group" aria-label="How hard your saved plan is">
      <p role="alert">
        {saved.level ? `Your saved plan is set to ${saved.level}${saved.workouts ? ` with ${saved.workouts.toLowerCase()} workouts` : ''}, and saving here doesn’t change that.` : 'Your saved plan was made before you could choose how hard it is, and saving here doesn’t change that.'}
        {' '}Save your other changes, or open your saved plan to see its weeks made easier or harder.
      </p>
      <div className="submit-row">
        <button type="button" className="button button-primary" disabled={busy} aria-busy={busy} onClick={onSaveOthers}>{busy ? 'Saving…' : 'Save my other changes'}</button>
        <button type="button" className="button button-quiet" disabled={busy} onClick={onOpenSaved}>Open my saved plan</button>
      </div>
    </div>
  )
}
