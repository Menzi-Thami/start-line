import type { Units } from '../../lib/format'
import { KM_PER_MILE } from '../../lib/format'

const scaleOf = (units: Units) => (units === 'mi' ? KM_PER_MILE : 1)
const tenths = (km: number, units: Units) => Math.round((km / scaleOf(units)) * 10)

/** The gap between two distances as they're shown: 20.3 of 21.1 km is 0.8 short, never 0.9 from the hidden decimals. */
export function distanceGap(actualKm: number, plannedKm: number, units: Units): number {
  return (tenths(actualKm, units) - tenths(plannedKm, units)) / 10
}

/** Seconds per km (or mile) between two paces as they're shown. Positive is slower. */
export function paceGap(actual: number, reference: number, units: Units): number {
  return Math.round(actual * scaleOf(units)) - Math.round(reference * scaleOf(units))
}

/** How far a pace is outside a range: 0 inside it, or null without a usable range. */
export function rangeGap(actual: number, fastest: number | null, slowest: number | null, units: Units): number | null {
  if (!fastest || !slowest || fastest > slowest || !(actual > 0)) return null
  return paceGap(actual, Math.min(slowest, Math.max(fastest, actual)), units)
}

/** "12 s/km", or "1:15/km" from a minute up. */
export function paceBy(seconds: number, units: Units): string {
  const by = Math.abs(Math.round(seconds))
  return by < 60 ? `${by} s/${units}` : `${Math.floor(by / 60)}:${String(by % 60).padStart(2, '0')}/${units}`
}

/** A finish time typed as h:mm:ss or mm:ss, in seconds. Null when it isn't one. */
export function parseFinish(text: string): number | null {
  const parts = /^(?:(\d{1,2}):)?(\d{1,2}):(\d{2})$/.exec(text.trim())
  if (!parts) return null
  const [hours, minutes, seconds] = [Number(parts[1] ?? 0), Number(parts[2]), Number(parts[3])]
  const total = hours * 3600 + minutes * 60 + seconds
  return seconds > 59 || (parts[1] !== undefined && minutes > 59) || total < 60 ? null : total
}
