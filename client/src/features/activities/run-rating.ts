import { formatDistance, formatPace, formatPaceRange, type Units } from '../../lib/format'
import type { Activity, RunRating, SessionAssessment } from '../../lib/types'

type Check = RunRating['checks'][number]
type Purpose = SessionAssessment['purpose']

export const RATING_LABEL: Record<RunRating['level'], string> = {
  NailedIt: 'Nailed it', GoodRun: 'Good run', OffPlan: 'Off plan', NotRated: 'Not rated',
}
export const CHECK_LABEL: Record<Check['kind'], string> = {
  Distance: 'Distance', Pace: 'Pace', HeartRate: 'Heart rate', Steadiness: 'Steadiness',
}

const isEasy = (purpose: Purpose) => purpose === 'Easy' || purpose === 'EasyWithStrides'
const isTrial = (run: Activity) => /time trial/i.test(run.plan?.title ?? '')
const paceMissed = (check: Check) => check.kind === 'Pace' && check.result === 'Watch'

/** One line of evidence: what was run against what was asked. */
export function checkLine(check: Check, run: Activity, purpose: Purpose, units: Units): string {
  const { observed, from, to } = check
  switch (check.kind) {
    case 'Distance': {
      if (observed == null || to == null) return 'Recorded.'
      if (check.result === 'Good') return `${formatDistance(observed, units)}, as planned.`
      return observed < to ? `${formatDistance(observed, units)} of the ${formatDistance(to, units)} planned.`
        : `${formatDistance(observed - to, units)} more than planned.`
    }
    case 'Pace': {
      const parts = check.parts ?? 0
      if (parts <= 1 && (observed == null || from == null)) return check.result === 'Good' ? 'On target.' : 'Outside the pace planned.'
      if (parts > 1 || observed == null || from == null) return `${check.partsGood ?? 0} of ${parts} parts on pace.`
      const ran = formatPace(observed, units)
      if (to == null) return check.result === 'Good' ? `${ran}, relaxed. Easy is ${formatPace(from, units)} or slower.`
        : `${ran} is quicker than easy. Keep it at ${formatPace(from, units)} or slower.`
      const guide = formatPaceRange(from, to, units)
      if (check.result === 'Good') return observed < from && isTrial(run) ? `${ran}, quicker than the ${guide} target.` : `${ran}, on target for ${guide}.`
      return `${ran}, ${observed < from ? 'quicker' : 'slower'} than the ${guide} planned.`
    }
    case 'HeartRate':
      return `${observed} on average, ${check.result === 'Good' ? 'within' : 'over'} your ${isEasy(purpose) ? 'easy' : 'long-run'} limit of ${to}.`
    case 'Steadiness':
      return check.result === 'Good' ? 'Your heart rate held steady for your pace.' : `Your heart rate climbed ${observed}% for the same pace in the second half.`
  }
}

function notRated(run: Activity, purpose: Purpose): { headline: string; next: string | null } {
  if (!run.plan) return { headline: 'An extra run, so there’s no plan to rate it against.', next: null }
  if (purpose === 'Race') return { headline: 'Races aren’t rated. Your result says it all.', next: null }
  if (purpose === 'Hills') return { headline: 'Hills go by effort, not pace, so only you can judge this one.', next: null }
  return { headline: 'This recording doesn’t have enough detail to rate the run.', next: null }
}

/** What went well or what to change, runner to runner: plain and specific, no guilt. */
export function ratingWords(rating: RunRating, run: Activity, purpose: Purpose): { headline: string; next: string | null } {
  const easy = isEasy(purpose)
  const long = purpose === 'LongRun'
  if (rating.level === 'NotRated') return notRated(run, purpose)
  const watch = (kind: Check['kind']) => rating.checks.find(check => check.kind === kind && check.result === 'Watch')
  const distance = watch('Distance')

  if (rating.level === 'NailedIt') {
    if (easy) return { headline: 'Kept easy, exactly as it should be.', next: 'Easy runs like this build endurance and leave you fresh for the hard days.' }
    if (long) return { headline: 'A strong long run, done the way it was planned.', next: 'This is the run that builds endurance. Take tomorrow gently.' }
    if (isTrial(run)) return { headline: 'A proper test, on target or better.', next: 'Recover well before your next hard session.' }
    return { headline: 'You ran the paces you were given.', next: 'Recover well before your next hard session.' }
  }

  const headline = rating.level === 'GoodRun' ? 'A good run, with one thing to watch.' : 'Not quite the run that was planned.'
  if ((easy || long) && (rating.checks.some(paceMissed) && easy || watch('HeartRate')))
    return { headline, next: 'Start slower next time, even if it feels too easy.' }
  const pace = rating.checks.find(paceMissed)
  if (pace) {
    if (pace.observed != null && pace.from != null && pace.observed < pace.from)
      return { headline, next: 'Hold back a little next time. Running quicker than planned makes the next session harder.' }
    return { headline, next: long ? 'Start the easy part slower, so there’s more left for the faster part.' : 'Start a little steadier next time, and build into the pace.' }
  }
  if (watch('Steadiness')) return { headline, next: 'Start your next long run a little slower.' }
  if (distance && distance.observed != null && distance.to != null)
    return { headline, next: distance.observed < distance.to ? 'Cutting a run short is fine when you need to. Don’t add the missing distance to your next run.'
      : 'Extra distance adds up. Stick to the planned distance next time.' }
  return { headline, next: null }
}
