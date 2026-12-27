import { formatDuration, parseTimeSpan } from '../../lib/format'
import type { TrainingPlan } from '../../lib/types'

export function goalPrompt(plan: TrainingPlan, today: string) {
  const week = plan.weeks.find(w => w.startDate <= today && Date.parse(today) - Date.parse(w.startDate) < 7 * 86400000)
  if (plan.isPrivate || !week || week.phase === 'RaceWeek' || week.phase === 'Taper' || plan.race.date <= today) return null
  const goal = parseTimeSpan(plan.goalTime)
  const suggestion = plan.suggestedGoal ?? plan.outlook?.suggestedGoal
  const target = suggestion && parseTimeSpan(suggestion)
  if (!goal || !target || goal === target) return null
  if (target < goal && (week.isCutback || plan.replan || plan.outlook?.verdict === 'AtRisk' || plan.outlook?.verdict === 'Stretch')) return null
  return { faster: target < goal, label: formatDuration(goal) + ' → ' + formatDuration(target) }
}
