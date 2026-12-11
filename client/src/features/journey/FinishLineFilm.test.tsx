import { render, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { FinishLineFilm, type FilmProps } from './FinishLineFilm'

const film = (props: Partial<FilmProps>) => render(
  <FinishLineFilm variant="training" heading="YOU DID IT." lede="Every planned training run, confirmed." raceName="Cape Peninsula Marathon"
    metrics={[]} primaryLabel="See my training story" onPrimary={() => undefined} onClose={() => undefined} {...props} />,
)
const dialog = () => screen.getByRole('dialog', { name: /YOU DID IT|RACE FINISHED/ })

describe('FinishLineFilm tiers', () => {
  it('keeps a 5K short: tape and runner, no bib, route, weeks or medal', () => {
    film({ distanceKm: 5, weeks: 8 })
    expect(dialog()).toHaveAttribute('data-tier', '5k')
    expect(dialog().querySelector('.finish-film-tape')).not.toBeNull()
    for (const extra of ['.finish-film-bib', '.finish-film-route', '.finish-film-weeks', '.finish-film-medal', '.finish-film-arch']) {
      expect(dialog().querySelector(extra)).toBeNull()
    }
  })

  it('gives a 10K its race bib', () => {
    film({ distanceKm: 10 })
    expect(dialog()).toHaveAttribute('data-tier', '10k')
    expect(dialog().querySelector('.finish-film-bib')).toHaveTextContent('10K')
    expect(dialog().querySelector('.finish-film-route')).toBeNull()
  })

  it('draws the route and fills in every week of a half block', () => {
    film({ distanceKm: 21.1, weeks: 12 })
    expect(dialog()).toHaveAttribute('data-tier', 'half')
    expect(dialog().querySelector('.finish-film-bib')).toHaveTextContent('21K')
    expect(dialog().querySelector('.finish-film-route')).not.toBeNull()
    expect(dialog().querySelectorAll('.finish-film-weeks li')).toHaveLength(12)
    expect(dialog().querySelector('.finish-film-arch')).toBeNull()
  })

  it('plays the full marathon film: arch, route markers, medal and the weeks', () => {
    film({ distanceKm: 42.195, weeks: 11 })
    expect(dialog()).toHaveAttribute('data-tier', 'marathon')
    expect(dialog().querySelector('.finish-film-arch')).not.toBeNull()
    expect(dialog().querySelector('.finish-film-medal')).not.toBeNull()
    expect(dialog().querySelectorAll('.finish-film-marker')).toHaveLength(3)
    expect(dialog().querySelectorAll('.finish-film-weeks li')).toHaveLength(11)
    // Twice the confetti of a half, in two waves.
    expect(dialog().querySelectorAll('.finish-film-confetti i')).toHaveLength(40)
  })

  it('keeps the decoration out of the accessible story and plays the smallest film when the distance is unknown', () => {
    film({ variant: 'race', heading: 'RACE FINISHED.', distanceKm: null, weeks: 10 })
    expect(dialog()).toHaveAttribute('data-tier', '5k')
    expect(dialog().querySelector('.finish-film-course')).toHaveAttribute('aria-hidden', 'true')
    expect(screen.queryByText('Cape Peninsula Marathon')).toBeInTheDocument()
  })
})
