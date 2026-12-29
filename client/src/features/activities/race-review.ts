import type { Split } from '../../lib/types'

type Sample = Pick<Split, 'number' | 'distanceKm' | 'paceSecondsPerKm' | 'averageHeartRate' | 'elevationChangeMetres'>

export function distanceGap(actual: number, planned: number, scale: number) {
  return (Math.round(actual / scale * 10) - Math.round(planned / scale * 10)) / 10
}

export function paceGap(actual: number, fast: number | null, slow: number | null, scale: number) {
  if (!fast || !slow || fast > slow || !(actual > 0)) return null
  const nearest = Math.min(slow, Math.max(fast, actual))
  return Math.round(actual * scale) - Math.round(nearest * scale)
}

// Compare equal blocks only. A short finish remains visible in the split chart.
export function raceBlocks(samples: Sample[], km: number) {
  if (samples.some((s, i) => s.number !== i + 1 || !Number.isFinite(s.paceSecondsPerKm)
    || s.paceSecondsPerKm <= 0 || !(s.distanceKm > 0 && s.distanceKm <= 1.005)
    || (i < samples.length - 1 && s.distanceKm < 0.995))) return []
  if (Math.abs(samples.reduce((d, s) => d + s.distanceKm, 0) - km) > 0.05) return []
  const full = samples.filter(s => s.distanceKm >= 0.995)
  const size = full.length >= 10 ? 5 : 1
  const blocks = []
  for (let i = 0; i + size <= full.length; i += size) {
    const group = full.slice(i, i + size)
    const metres = group.reduce((sum, s) => sum + (s.elevationChangeMetres ?? 0), 0)
    const bpm = group.reduce((sum, s) => sum + (s.averageHeartRate ?? 0), 0)
    blocks.push({
      start: i, end: i + size,
      pace: group.reduce((sum, s) => sum + s.paceSecondsPerKm, 0) / size,
      hr: group.every(s => s.averageHeartRate != null && s.averageHeartRate > 0) ? Math.round(bpm / size) : null,
      elevation: group.every(s => s.elevationChangeMetres != null) ? Math.round(metres) : null,
    })
  }
  return blocks
}
