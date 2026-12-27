import type { PlannedHoliday } from '../../lib/types'

export type HolidayDraft = Required<PlannedHoliday>
export const MAX_HOLIDAYS = 6

/** What's wrong with the holidays, if anything. Half-filled ones are asked about, never dropped. */
export function holidayProblem(holidays: readonly HolidayDraft[], today: string, raceDate: string | null): string | undefined {
  const inOrder = [...holidays].sort((a, b) => a.from.localeCompare(b.from))
  for (const [i, h] of inOrder.entries()) {
    if (!h.from || !h.back) return 'Choose both dates for each holiday, or remove it.'
    if (h.back <= h.from) return 'Choose a return date after your holiday starts.'
    if (h.back <= today) return 'Choose dates that are still to come.'
    if (raceDate && h.back > raceDate) return 'Your race falls during a holiday. Choose an earlier return date.'
    if (i > 0 && h.from < inOrder[i - 1]!.back) return 'Two of your holidays overlap.'
  }
  return undefined
}
