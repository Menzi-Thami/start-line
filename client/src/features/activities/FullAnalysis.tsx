import { trialKm } from './session-review'
import { useId, useState, type ReactNode } from 'react'
import { formatDistance, formatPace, type Units } from '../../lib/format'
import type { Activity, RunAnalysis } from '../../lib/types'
import { rangeGap, paceBy, paceGap } from './race-review'
import { causeLine, factLine, feedbackLine, focusLine, goalLine, impactLine, previousLine, shiftDetail, shiftLine, unknownLine } from './run-analysis-words'
import './run-analysis.css'

/** Everything behind the short version, one tap away and folded by question. A section with nothing to say isn't there. */
export function FullAnalysis({ run, analysis, units }: { run: Activity; analysis: RunAnalysis; units: Units }) {
  const id = useId()
  const [open, setOpen] = useState(false)
  const a = analysis.analysis
  const race = a.purpose === 'Race'
  // The weather is always listed when something went off course, and only then.
  const explaining = a.unknowns.includes('WeatherFuelAndSleep')
  const good = a.facts.filter(fact => fact.tone === 'Good')
  const shown = a.facts.filter(fact => fact.tone !== 'Good')
  const note = analysis.feedback?.note ?? analysis.race?.result?.note
  const goal = goalLine(a.goal, units)
  const trial = trialKm(run)
  const limited = trial || (!race && run.rating?.level === 'NotRated')
  const focus = a.focus.filter(kind => trial ? kind === 'SortThePain' || kind === 'RecoverFirst' : !limited || kind !== 'KeepGoing')
  const previous = trial ? null : previousLine(a, run.paceSecondsPerKm, units)
  return <section className="ra-card run-analysis" aria-label="Full analysis">
    <button type="button" className="button button-quiet" aria-expanded={open} aria-controls={id} onClick={() => setOpen(o => !o)}>
      {open ? 'Hide full analysis' : 'Full analysis'}
    </button>
    <div id={id} hidden={!open}>
      {!trial && (!limited || shown.length + a.causes.length + a.unknowns.length > 0) && <Section title="Coach’s analysis" open>
        {shown.length > 0 && <><h4>What the recording shows</h4><ul>{shown.map(fact => <li key={fact.kind}>{factLine(fact, a, units)}</li>)}</ul></>}
        {a.causes.length > 0 && <><h4>What might explain it</h4>
          <ul>{a.causes.map(cause => { const { title, why } = causeLine(cause, analysis, units); return <li key={cause.kind}><strong>{title}.</strong> {why}</li> })}</ul>
          <p className="field-help">These fit your data. They don’t prove a reason.</p></>}
        {a.causes.length === 0 && explaining && <p>Nothing in your data points to a reason.</p>}
        {a.unknowns.length > 0 && <><h4>What we can’t tell</h4><ul>{a.unknowns.map(kind => <li key={kind}>{unknownLine(kind, race)}</li>)}</ul></>}
        {a.causes.length === 0 && !explaining && !limited && <p>Nothing here needs explaining.</p>}
      </Section>}
      {!trial && a.sections.length > 1 && <Section title="Pacing breakdown"><Sections run={run} analysis={a} units={units} /></Section>}
      {!trial && a.shift && <Section title={race ? 'Where your race changed' : 'Where things changed'}>
        <p>{shiftLine(a.shift, units)}</p>
        {shiftDetail(a.shift) && <p>{shiftDetail(a.shift)}</p>}
      </Section>}
      {!trial && good.length > 0 && <Section title="What went well"><ul>{good.map(fact => <li key={fact.kind}>{factLine(fact, a, units)}</li>)}</ul></Section>}
      {focus.length > 0 && <Section title="What to work on">
        <ul>{focus.map(kind => <li key={kind}><strong>{focusLine(kind).title}.</strong> {focusLine(kind).how}</li>)}</ul>
      </Section>}
      {!trial && goal && <Section title="Was your race target realistic?"><p>{goal}</p></Section>}
      {previous && <Section title={race ? 'Compared with your last race like this' : 'Compared with your last run like this'}><p>{previous}</p></Section>}
      <Section title="Training impact"><p>{impactLine(analysis.impact)}</p></Section>
      {(!race || analysis.feedback || note) && <Section title="What you said">
        {(!race || analysis.feedback) && <p>{feedbackLine(analysis.feedback)}</p>}
        {note && <blockquote>{note}</blockquote>}
      </Section>}
    </div>
  </section>
}

/** The analysis didn't arrive. The recording stands on its own, but the runner is told, and can ask again. */
export function AnalysisUnavailable({ onRetry }: { onRetry: () => void }) {
  return <section className="ra-card run-analysis" aria-label="Analysis unavailable">
    <p role="status">We couldn’t load the analysis of this run. The recording itself is fine.</p>
    <button type="button" className="button button-quiet" onClick={onRetry}>Load the analysis again</button>
  </section>
}

function Section({ title, open = false, children }: { title: string; open?: boolean; children: ReactNode }) {
  return <details className="run-more" open={open}><summary>{title}</summary>{children}</details>
}

/** Each stretch against the race target, or against how the run opened when there isn't one. */
function Sections({ run, analysis, units }: { run: Activity; analysis: RunAnalysis['analysis']; units: Units }) {
  const { sections, hasTarget } = analysis
  const fastest = run.plan?.targetFastestSecondsPerKm ?? run.plan?.goalPaceSecondsPerKm ?? null
  const slowest = run.plan?.targetSlowestSecondsPerKm ?? run.plan?.goalPaceSecondsPerKm ?? null
  const first = sections[0]!
  const heart = sections.some(s => s.heartRate != null)
  const plain = (km: number) => formatDistance(km, units).replace(` ${units}`, '')
  const reading = (s: typeof first, index: number) => {
    const by = hasTarget ? rangeGap(s.paceSecondsPerKm, fastest, slowest, units) ?? 0 : paceGap(s.paceSecondsPerKm, first.paceSecondsPerKm, units)
    if (!hasTarget && index === 0) return 'Your start'
    if (s.reading === 'OnPace' || s.reading === 'NoReference') return hasTarget ? 'On target' : 'Same as the start'
    return `${paceBy(by, units)} ${s.reading === 'Slower' ? 'slower' : 'quicker'}`
  }
  return <div className="run-sections">
    <table>
      <thead><tr><th scope="col">{units}</th><th scope="col">Pace</th>{heart && <th scope="col">Heart rate</th>}<th scope="col">{hasTarget ? 'Against target' : 'Against the start'}</th></tr></thead>
      <tbody>{sections.map((s, index) => <tr key={s.fromKm} data-reading={s.reading}>
        <th scope="row">{plain(s.fromKm)}–{plain(s.toKm)}</th>
        <td>{formatPace(s.paceSecondsPerKm, units).replace(`/${units}`, '')}</td>
        {heart && <td>{s.heartRate ?? '–'}</td>}
        <td>{reading(s, index)}</td>
      </tr>)}</tbody>
    </table>
    <p className="field-help">Pace is per {units === 'mi' ? 'mile' : 'kilometre'} of moving time.</p>
  </div>
}
