import { useEffect, useId, useLayoutEffect, useRef, type CSSProperties } from 'react'
import { createPortal } from 'react-dom'
import { Runner } from '../shared/Runner'
import { finishTier, type FinishTier } from './journey-model'
import './journey.css'

/**
 * One film, four sizes. A 5K gets the short version; each longer race adds a beat before the runner comes in: a race
 * bib from 10K, the route drawing itself and the block's weeks filling in from the half, and for a marathon (or longer)
 * the finish arch, the markers along the route, a medal and a second wave of confetti. `lead` is how long those extra
 * beats take, so everything after them waits its turn. With reduced motion every beat is simply there, still.
 */
const TIERS: Record<FinishTier, { lead: number; confetti: number; waves: number; bib: boolean; route: boolean; markers: number; arch: boolean; medal: boolean }> = {
  '5k': { lead: 0, confetti: 12, waves: 1, bib: false, route: false, markers: 0, arch: false, medal: false },
  '10k': { lead: 0.35, confetti: 18, waves: 1, bib: true, route: false, markers: 0, arch: false, medal: false },
  half: { lead: 1, confetti: 26, waves: 1, bib: true, route: true, markers: 0, arch: false, medal: false },
  marathon: { lead: 1.9, confetti: 40, waves: 2, bib: true, route: true, markers: 3, arch: true, medal: true },
}
const MAX_WEEK_DOTS = 40

// Volt, sage and ink pieces that drift down for a moment: no flashing, no strobe, and none at all with reduced motion.
const confetti = (count: number, waves: number, lead: number) => Array.from({ length: count }, (_, i) => ({
  left: `${(i * 41 + 7) % 100}%`,
  delay: `${Math.round(lead * 1000) + 900 + (i % 6) * 110 + (waves > 1 && i % 2 ? 1300 : 0)}ms`,
  duration: `${1600 + (i % 5) * 220}ms`,
  tone: i % 3,
}))

export interface FilmProps {
  variant: 'training' | 'race'
  /** "YOU DID IT." for training; the race's own words for a race. */
  heading: string
  lede: string
  raceName: string
  metrics: { value: string; label: string }[]
  /** The race the block trained for: it decides how big the film plays. Unknown plays the smallest. */
  distanceKm?: number | null
  /** Weeks in the block, shown filling in on the half and marathon films. */
  weeks?: number
  primaryLabel: string
  onPrimary: () => void
  onClose: () => void
  /** Where focus goes afterwards. Needed in Safari, which doesn't focus a button when it's clicked. */
  returnFocus?: () => HTMLElement | null | undefined
}

/**
 * The Finish Line moment, in five beats (more for longer races, see TIERS): the runner comes in along the course, breaks the tape (a medal swings in for a
 * race instead), a little confetti, "YOU DID IT." with the saved numbers, then the way on. It's a real dialog: focus
 * moves in and stays in, Escape or Close leaves at any time, the page behind doesn't scroll, and focus goes back to
 * where it was. With reduced motion every beat is simply there, still.
 */
export function FinishLineFilm({ variant, heading, lede, raceName, metrics, distanceKm, weeks, primaryLabel, onPrimary, onClose, returnFocus }: FilmProps) {
  const tier = finishTier(distanceKm)
  const size = TIERS[tier]
  const pieces = confetti(size.confetti, size.waves, size.lead)
  const weekDots = size.route && weeks && weeks > 0 ? Math.min(Math.round(weeks), MAX_WEEK_DOTS) : 0
  const showMedal = variant === 'race' || size.medal
  const titleId = useId()
  const dialog = useRef<HTMLDivElement>(null)
  const primary = useRef<HTMLButtonElement>(null)
  const close = useRef(onClose)
  const back = useRef(returnFocus)
  useLayoutEffect(() => { close.current = onClose; back.current = returnFocus })

  useEffect(() => {
    const previous = document.activeElement instanceof HTMLElement ? document.activeElement : null
    const overflow = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    primary.current?.focus({ preventScroll: true })
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault()
        close.current()
        return
      }
      if (event.key !== 'Tab') return
      const controls = dialog.current?.querySelectorAll<HTMLElement>('button:not(:disabled), [href]')
      if (!controls?.length) return
      const first = controls[0]!
      const last = controls[controls.length - 1]!
      if (!dialog.current?.contains(document.activeElement)) { event.preventDefault(); first.focus() }
      else if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus() }
      else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus() }
    }
    document.addEventListener('keydown', onKey)
    return () => {
      document.removeEventListener('keydown', onKey)
      document.body.style.overflow = overflow
      const target = back.current?.() ?? (previous && previous !== document.body ? previous : null)
      target?.focus({ preventScroll: true })
    }
  }, [])

  return createPortal(
    <div className={`finish-film is-${variant} is-tier-${tier}`} data-tier={tier} role="dialog" aria-modal="true" aria-labelledby={titleId} ref={dialog}
      style={{ '--lead': `${size.lead}s` } as CSSProperties}>
      <div className="finish-film-stage">
        <button type="button" className="finish-film-close button button-quiet" onClick={onClose} aria-label="Close the finish line">Close</button>
        <p className="finish-film-kicker">Taperday · {variant === 'race' ? 'Race finished' : 'Finish line'}</p>
        <div className="finish-film-course" aria-hidden="true">
          {size.route && (
            <span className="finish-film-route">
              <svg viewBox="0 0 600 48" preserveAspectRatio="none" focusable="false">
                {/* Crosses the middle at a quarter, half and three-quarters of the way, where the markers sit. */}
                <path d="M4 24 C 120 10, 180 38, 300 24 S 480 38, 596 24" pathLength={1} />
              </svg>
              {Array.from({ length: size.markers }, (_, i) => (
                <i key={i} className="finish-film-marker" style={{ left: `${Math.round(((i + 1) / (size.markers + 1)) * 100)}%`, animationDelay: `${(size.lead * (i + 1)) / (size.markers + 1)}s` } as CSSProperties} />
              ))}
              <i className="finish-film-flag" />
            </span>
          )}
          <span className="finish-film-confetti">
            {pieces.map((piece, i) => (
              <i key={i} className={`tone-${piece.tone}`} style={{ left: piece.left, animationDelay: piece.delay, animationDuration: piece.duration } as CSSProperties} />
            ))}
          </span>
          {size.arch && <span className="finish-film-arch" />}
          {(variant === 'training' || size.arch) && <span className="finish-film-post is-left" />}
          {variant === 'training' && <><span className="finish-film-tape is-left" /><span className="finish-film-tape is-right" /></>}
          {(variant === 'training' || size.arch) && <span className="finish-film-post is-right" />}
          {showMedal && <span className="finish-film-medal"><span className="finish-film-ribbon" /><span className="finish-film-disc">★</span></span>}
          {/* A race bib carries a number, not a word: 21K or 42K reads the same in any units. */}
          {size.bib && distanceKm != null && <span className="finish-film-bib">{Math.round(distanceKm)}K</span>}
          <span className={`finish-film-runner${variant === 'race' ? ' is-still' : ''}`}><Runner pose="victory" size={96} /></span>
          <span className="finish-film-ground" />
        </div>
        {weekDots > 0 && (
          <ol className="finish-film-weeks" aria-hidden="true">
            {Array.from({ length: weekDots }, (_, i) => (
              <li key={i} style={{ animationDelay: `${(size.lead * 0.9 * i) / weekDots}s` } as CSSProperties} />
            ))}
          </ol>
        )}
        <h2 id={titleId} className="finish-film-title">{heading}</h2>
        <p className="finish-film-lede">{lede}</p>
        <p className="finish-film-race">{raceName}</p>
        {metrics.length > 0 && (
          <dl className="finish-film-metrics">
            {metrics.map(metric => (
              <div key={metric.label}><dt>{metric.label}</dt><dd className="mono">{metric.value}</dd></div>
            ))}
          </dl>
        )}
        <div className="finish-film-actions">
          <button ref={primary} type="button" className="button button-primary" onClick={onPrimary}>{primaryLabel}</button>
        </div>
      </div>
    </div>,
    document.body,
  )
}
