import { useId } from 'react'
import { formatDate, formatDuration, parseTimeSpan } from '../../lib/format'
import type { GoalOutlook, GoalVerdict } from '../../lib/types'
import { FEASIBILITY, factorWords } from './goal-words'

const HEADINGS: Record<GoalVerdict, string> = {
  NotAssessed: 'About your goal',
  AheadOfGoal: 'You could aim higher',
  OnTrack: 'Your goal looks realistic',
  Stretch: 'Your goal is ambitious',
  AtRisk: 'Your goal is at risk',
}

/** The size of the ask in words, where it says more than the verdict does. */
function heading({ verdict, feasibility }: GoalOutlook): string {
  if (verdict === 'OnTrack' && feasibility === 'Comfortable') return 'Your goal looks comfortable'
  if (verdict === 'OnTrack' && feasibility === 'InsufficientEvidence') return 'Your plan still fits your goal'
  if (verdict === 'AtRisk' && feasibility === 'Aggressive') return 'Your goal is aggressive'
  if (verdict === 'AtRisk' && feasibility === 'BigReach') return 'Your goal is a big reach'
  return HEADINGS[verdict]
}

interface Props {
  outlook: GoalOutlook
  /** Takes another goal: the plan is rebuilt around it. Without it, the suggestion is only told. */
  onUseGoal?: (goalSeconds: number) => void
  /** While a plan is being built: asks for a timed result when there's nothing to judge the goal by. */
  onAddResult?: () => void
}

/**
 * The coach's read on the goal: how big an ask it is, what it rests on, and other goals to weigh it against. The reasons
 * are open when the news asks for a decision (aim higher, or at risk) and a tap away otherwise. The colour is only a
 * hint: the heading says it in words.
 */
export function OutlookCard({ outlook, onUseGoal, onAddResult }: Props) {
  const headingId = useId()
  const suggested = outlook.suggestedGoal ? parseTimeSpan(outlook.suggestedGoal) : null
  const asksForADecision = outlook.verdict === 'AheadOfGoal' || outlook.verdict === 'AtRisk'
  const factors = outlook.factors ?? []
  const others = onUseGoal ? outlook.options ?? [] : []
  const steps = outlook.steps ?? []

  return (
    <section className={`outlook outlook-${outlook.verdict.toLowerCase()}`} aria-labelledby={headingId}>
      <h3 id={headingId}>{heading(outlook)}</h3>
      <p>{outlook.summary}</p>
      {factors.length > 0 && (
        <dl className="outlook-factors">
          {factors.map((factor) => {
            const [name, level] = factorWords(factor)
            return <div key={factor.kind} data-level={factor.level}><dt>{name}</dt><dd>{level}</dd></div>
          })}
        </dl>
      )}
      {steps.length > 1 && (
        <p className="field-help">
          How this goal has looked: {steps.map((step) => `${FEASIBILITY[step.feasibility].toLowerCase()} from ${formatDate(step.from, 'dayMonth')}`).join(', ')}.
        </p>
      )}
      {outlook.reasons.length > 0 && (
        <details className="outlook-why" open={asksForADecision}>
          <summary>Why</summary>
          <ul>
            {outlook.reasons.map((r) => (
              <li key={r.code}>{r.message}</li>
            ))}
          </ul>
        </details>
      )}
      {others.length > 1 && (
        <details className="outlook-why outlook-options">
          <summary>Compare other goals</summary>
          <ul>
            {others.map((option) => {
              const seconds = parseTimeSpan(option.goal)
              return seconds === null ? null : (
                <li key={option.goal}>
                  <strong className="mono">{formatDuration(seconds)}</strong>
                  <span>{FEASIBILITY[option.feasibility]}</span>
                  {option.feasibility === outlook.feasibility
                    ? <span className="field-help">Your goal</span>
                    : <button type="button" className="link-button" aria-label={`Choose ${formatDuration(seconds)}, ${FEASIBILITY[option.feasibility].toLowerCase()}`} onClick={() => onUseGoal!(seconds)}>Choose</button>}
                </li>
              )
            })}
          </ul>
        </details>
      )}
      {suggested !== null && onUseGoal && (
        <button type="button" className="button" onClick={() => onUseGoal(suggested)}>
          Use {formatDuration(suggested)} as my goal
        </button>
      )}
      {onAddResult && outlook.feasibility === 'InsufficientEvidence' && (
        <button type="button" className="button button-quiet" onClick={onAddResult}>Add a recent race</button>
      )}
    </section>
  )
}
