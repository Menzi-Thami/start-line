import { fireEvent, render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { planFixture } from '../../test/server'
import { PlanView } from './PlanView'

const view = () =>
  render(<PlanView plan={planFixture} units="km" shareUrl="https://taperday.run/x" today="2026-10-01" />)

// jsdom has no layout, so give the row and its tabs the measurements a phone would: a 360px row, with the tabs laid
// out one after another from the start of the row and the last ones beyond its edge.
const layOut = (list: HTMLElement) => {
  const tabs = [...list.querySelectorAll<HTMLElement>('[role="tab"]')]
  vi.spyOn(list, 'getBoundingClientRect').mockReturnValue({ left: 0, right: 360, width: 360 } as DOMRect)
  tabs.forEach((tab, i) => vi.spyOn(tab, 'getBoundingClientRect').mockReturnValue({ left: i * 200, right: i * 200 + 90, width: 90 } as DOMRect))
  Object.defineProperty(list, 'clientWidth', { configurable: true, value: 360 })
  Object.defineProperty(list, 'scrollWidth', { configurable: true, value: 900 })
}

afterEach(() => {
  vi.restoreAllMocks()
  delete (Element.prototype as { scrollBy?: unknown }).scrollBy
})


describe('adaptive coaching does not ask runners to talk to AI', () => {
  it('has no conversational coach entry, question input or AI opt-in control', () => {
    view()
    expect(screen.queryByRole('button', { name: /ask the coach/i })).not.toBeInTheDocument()
    expect(screen.queryByRole('textbox', { name: /what would you like help with/i })).not.toBeInTheDocument()
    expect(screen.queryByRole('switch', { name: /AI/i })).not.toBeInTheDocument()
    // Training and progress remain ordinary parts of the running plan.
    expect(screen.getByRole('tab', { name: 'Calendar' })).toBeInTheDocument()
    expect(screen.getByRole('tab', { name: 'Progress' })).toBeInTheDocument()
  })
})

describe('plan navigation and progress clarity', () => {
  it('returns directly to the starting week after browsing later weeks', async () => {
    view()
    const user = userEvent.setup()
    await user.click(screen.getByRole('button', { name: /Next week/ }))
    expect(screen.getByRole('button', { name: 'Back to your first week' })).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Back to your first week' }))
    expect(screen.queryByRole('button', { name: 'Back to your first week' })).not.toBeInTheDocument()
  })

  it('names each week browsed by its number, and only the last one race week', async () => {
    view()
    const user = userEvent.setup()
    await user.selectOptions(screen.getByRole('combobox', { name: 'Jump to week' }), '2')
    expect(screen.getByRole('heading', { name: new RegExp(`^Week 3 of ${planFixture.weeks.length}`) })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: /Race week/ })).not.toBeInTheDocument()
  })

  it('jumps to any week, with race week named', async () => {
    view()
    const user = userEvent.setup()
    const jump = screen.getByRole('combobox', { name: 'Jump to week' })
    const last = planFixture.weeks.length - 1
    expect(screen.getByRole('option', { name: /^Week 1$/ })).toBeInTheDocument()
    expect(screen.getByRole('option', { name: /· race week/ })).toBeInTheDocument()
    await user.selectOptions(jump, String(last))
    expect(screen.getByRole('heading', { name: 'Race week' })).toBeInTheDocument()
    expect((jump as HTMLSelectElement).value).toBe(String(last))
    expect(screen.getByRole('button', { name: 'Next week' })).toBeDisabled()
  })

  it('names the workout inside each calendar day for wide screens', async () => {
    view()
    await userEvent.setup().click(screen.getByRole('tab', { name: 'Calendar' }))
    const session = planFixture.weeks[0]!.sessions.find(s => s.type !== 'Strength')!
    const day = document.querySelector(`.plan-calendar [data-date="${session.date}"]`)!
    expect(day.getAttribute('data-what')).toContain(session.title)
    expect(day.getAttribute('aria-label')).toContain(session.title)
  })

  it('leads progress with one weekly chart and keeps the rest behind More detail', async () => {
    view()
    await userEvent.setup().click(screen.getByRole('tab', { name: 'Progress' }))
    expect(screen.getByRole('heading', { name: 'Weekly distance' })).toBeInTheDocument()
    expect(screen.getByText('More detail', { selector: 'summary', exact: false })).toBeInTheDocument()
  })
})

describe('the plan’s tab row on a narrow screen', () => {
  it('scrolls a chosen tab into view when it was hidden at the edge', async () => {
    const scrollBy = vi.fn()
    Element.prototype.scrollBy = scrollBy
    view()
    const list = screen.getByRole('tablist', { name: 'Your plan' })
    layOut(list)

    await userEvent.setup().click(screen.getByRole('tab', { name: 'Progress' }))

    // With the dedicated Strength tab, Progress spans 600–690: 690 - (360 - 28) = 358px, and no animation under test.
    expect(scrollBy).toHaveBeenLastCalledWith({ left: 358, behavior: 'auto' })
  })

  it('leaves the row alone when the chosen tab is already in view', async () => {
    const scrollBy = vi.fn()
    Element.prototype.scrollBy = scrollBy
    view()
    layOut(screen.getByRole('tablist', { name: 'Your plan' }))

    await userEvent.setup().click(screen.getByRole('tab', { name: 'Calendar' }))

    expect(scrollBy).not.toHaveBeenCalled()
  })

  it('fades the edge with more tabs beyond it, and only while there are some', () => {
    view()
    const list = screen.getByRole('tablist', { name: 'Your plan' })
    expect(list).toHaveAttribute('data-fade', 'none')

    layOut(list)
    list.scrollLeft = 0
    fireEvent.scroll(list)
    expect(list).toHaveAttribute('data-fade', 'end')

    list.scrollLeft = 70
    fireEvent.scroll(list)
    expect(list).toHaveAttribute('data-fade', 'both')

    list.scrollLeft = 540
    fireEvent.scroll(list)
    expect(list).toHaveAttribute('data-fade', 'start')
  })

  it('keeps every tab reachable by keyboard, as a single tab stop', async () => {
    view()
    const tabs = screen.getAllByRole('tab')
    expect(tabs.filter((t) => t.tabIndex === 0)).toHaveLength(1)

    tabs[0]!.focus()
    await userEvent.setup().keyboard('{End}')
    expect(tabs.at(-1)).toHaveFocus()
    expect(tabs.at(-1)).toHaveAttribute('aria-selected', 'true')
  })

  // Q296-01: a different plan focuses its title; an in-place change to the same plan leaves focus (and scroll) alone.
  it('focuses the title when a plan opens, then leaves focus alone when the same plan changes in place', () => {
    const { rerender } = view()
    expect(screen.getByRole('heading', { level: 2, name: planFixture.race.name })).toHaveFocus()

    const control = screen.getByRole('button', { name: /Next week/ })
    control.focus()
    expect(control).toHaveFocus()
    const changed = { ...planFixture, weeks: planFixture.weeks.map((week, i) => i === 0 ? { ...week, sessions: week.sessions.map(s => ({ ...s })) } : week) }
    rerender(<PlanView plan={changed} units="km" shareUrl="https://taperday.run/x" today="2026-10-01" />)
    expect(control).toHaveFocus()
  })
})
