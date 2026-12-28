import { addDays } from '../../lib/format'
import type { PersonalBest } from '../../lib/types'

export const distances = [
  { name: '5K', km: 5 },
  { name: '10K', km: 10 },
  { name: 'Half marathon', km: 21.0975 },
  { name: 'Marathon', km: 42.195 },
] as const

export function parseResult(value: string) {
  const parts = value.trim().match(/^(?:(\d{1,2}):)?(\d{1,2}):([0-5]\d)$/)
  if (!parts || (parts[1] !== undefined && Number(parts[2]) > 59)) return 0
  return Number(parts[1] ?? 0) * 3600 + Number(parts[2]) * 60 + Number(parts[3])
}

export function guide(km: number, seconds: number) {
  const pace = seconds / km
  if (!Number.isFinite(pace) || pace < 120 || pace > 1200 || !distances.some(d => d.km === km)) return null
  // Same Riegel exponent as RaceTimePredictor. Training bands are approximate
  // ratios of equivalent 5K pace, independent of the runner's prescribed plan.
  const predict = (distance: number) => seconds * (distance / km) ** 1.06
  const five = predict(5) / 5
  return {
    easy: [five * 1.26, five * 1.39] as const,
    tempo: [five * 1.04, five * 1.07] as const,
    longReps: five,
    shortReps: five * 0.92,
    races: distances.filter(d => d.km !== km).map(d => ({ ...d, seconds: Math.round(predict(d.km)) })),
  }
}

export function recentResults(bests: readonly PersonalBest[], today: string) {
  const from = addDays(today, -42)
  return bests.flatMap(best => {
    const distance = distances.find(d => Math.abs(d.km * 1000 - best.distanceMetres) <= 5)
    if (!distance || best.localDate < from || best.localDate > today || !guide(distance.km, best.seconds)) return []
    return [{ ...distance, seconds: best.seconds, date: best.localDate, id: best.activityId + '-' + distance.km }]
  }).sort((a, b) => b.date.localeCompare(a.date) || b.km - a.km)
}
