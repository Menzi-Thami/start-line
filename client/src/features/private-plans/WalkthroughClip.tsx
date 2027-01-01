import type { ReactNode } from 'react'
import { Runner, type RunnerPose } from '../shared/Runner'
import type { PreparedPlan, WalkthroughScene } from '../../lib/types'

const GROUND = 166

/** The runner standing at x, feet on the ground. The class moves them; without motion they simply stand there. */
function Athlete({ pose = 'sprint', x, size = 76, className = '' }: { pose?: RunnerPose; x: number; size?: number; className?: string }) {
  return <g className={className}><g transform={`translate(${x} ${GROUND - size * (pose === 'sleep' ? 0.96 : 0.99)})`}><Runner pose={pose} size={size} /></g></g>
}

/** The road, with dashes that slide by at the speed of the run. */
const Road = () => <g className="walk-road"><path d="M-10 168 H370" /><path className="walk-dashes" d="M-40 183 H410" /></g>

const Speech = ({ children }: { children: string }) => <g className="walk-speech"><path d="M196 34 h122 a14 14 0 0 1 14 14 v22 a14 14 0 0 1 -14 14 h-96 l-18 15 3 -15 h-11 a14 14 0 0 1 -14 -14 v-22 a14 14 0 0 1 14 -14 z" /><text x="257" y="64" textAnchor="middle">{children}</text></g>

const Wind = () => <g className="walk-wind"><path d="M92 112 h34" /><path d="M78 128 h40" /><path d="M96 144 h28" /></g>

const Confetti = () => <g className="walk-confetti">{Array.from({ length: 16 }, (_, i) => <rect key={i} className={`tone-${i % 3}`} x={(i * 53 + 17) % 352} y={12 + (i * 29) % 70} width="6" height="9" rx="1.5" style={{ animationDelay: `${0.9 + (i % 6) * 0.14}s` }} />)}</g>

type Weeks = PreparedPlan['weeks']

/** Every week as a bar, growing one by one while the runner passes underneath. Race weeks carry a flag. */
function Program({ weeks }: { weeks: Weeks }) {
  const most = Math.max(1, ...weeks.map(week => week.km))
  const width = 324 / Math.max(1, weeks.length)
  return <>
    {weeks.map((week, i) => {
      const height = Math.max(6, (week.km / most) * 68)
      const x = 18 + i * width
      const delay = { animationDelay: `${0.25 + i * (2.6 / weeks.length)}s` }
      return <g key={i}>
        <rect className={`walk-week${week.raceKm ? ' is-race' : ''}`} style={delay} x={x + width * 0.14} y={112 - height} width={width * 0.72} height={height} rx="3" />
        {week.raceKm && <g className="walk-flag" style={delay}><path d={`M${x + width / 2} ${108 - height} v-18`} /><text x={Math.min(x + width / 2, 336)} y={86 - height} textAnchor="middle">{`${Math.round(week.raceKm)}K`}</text></g>}
      </g>
    })}
    <path className="walk-base" d="M14 113 H346" />
    <Athlete x={286} size={44} className="walk-cross" />
  </>
}

const CLIPS: Record<WalkthroughScene, (weeks: Weeks) => ReactNode> = {
  Hello: () => <><Confetti /><g className="walk-arch"><path d="M110 168 V62 H250 V168" /><text x="180" y="52" textAnchor="middle">YOUR NEW PLAN</text></g><Athlete x={152} className="walk-arrive" /><Athlete x={152} pose="victory" className="walk-cheer" /></>,
  Program: weeks => <Program weeks={weeks} />,
  Reasons: () => <>{[0, 1, 2].map(i => <g key={i} className="walk-reason" style={{ animationDelay: `${0.4 + i * 0.7}s` }}><circle cx={92 + i * 88} cy="62" r="24" /><path d={`M${81 + i * 88} 63 l8 8 l14 -17`} /></g>)}<path className="walk-line" d="M238 156 V180" /><Athlete x={142} pose="crouch" size={60} /></>,
  Easy: () => <><g className="walk-clouds"><path d="M40 52 a12 12 0 0 1 22 -6 a10 10 0 0 1 16 6 z" /><path d="M120 34 a10 10 0 0 1 18 -5 a8 8 0 0 1 13 5 z" /></g><Speech>I can still chat</Speech><Athlete x={150} className="walk-bob" /></>,
  LongRun: () => <><circle className="walk-sun" cx="180" cy="42" r="15" />{[0, 1, 2].map(i => <g key={i} className="walk-post" style={{ animationDelay: `${i * -2}s` }}><g transform={`translate(${60 + i * 120} 0)`}><path d="M0 168 v-34" /><circle cx="0" cy="124" r="13" /><text x="0" y="128" textAnchor="middle">{[10, 20, 30][i]}</text></g></g>)}<Athlete x={150} className="walk-bob" /></>,
  // Hard pieces with easy running between them: the runner speeds up while the marker crosses a tall block.
  Strong: () => <><g className="walk-efforts">{[0, 1, 2].map(i => <g key={i}><rect className="is-easy" x={18 + i * 108} y="58" width="48" height="12" rx="3" /><rect className="is-hard" x={70 + i * 108} y="26" width="52" height="44" rx="4" /></g>)}</g><g className="walk-marker"><path d="M18 76 l-6 9 h12 z" /></g><g className="walk-only-hard"><Wind /></g><Athlete x={150} className="walk-only-easy walk-bob" /><Athlete x={150} className="walk-only-hard walk-fast" /></>,
  // One even speed: the dot stays inside the band.
  Goal: () => <><g className="walk-gauge"><rect x="40" y="34" width="280" height="20" rx="10" /><rect className="is-band" x="140" y="34" width="80" height="20" rx="10" /><text x="62" y="76">too slow</text><text x="180" y="76" textAnchor="middle">just right</text><text x="298" y="76" textAnchor="end">too fast</text><circle className="walk-dot" cx="180" cy="44" r="8" /></g><Athlete x={150} className="walk-steady" /></>,
  TimeTrial: () => <><g className="walk-watch"><path d="M270 38 v-12 M260 26 h20" /><circle cx="270" cy="72" r="34" /><path className="walk-hand" d="M270 72 V48" /></g><Wind /><Athlete x={130} className="walk-fast" /></>,
  Hills: () => <><path className="walk-hill" d="M-10 168 C80 168 110 84 180 84 S280 168 370 168 V210 H-10 Z" /><Athlete x={154} size={62} className="walk-climb" /></>,
  Rest: () => <><path className="walk-moon" d="M286 30 a24 24 0 1 0 22 34 a19 19 0 0 1 -22 -34 z" />{[0, 1, 2].map(i => <text key={i} className="walk-z" x={134 + i * 20} y={112 - i * 20} style={{ animationDelay: `${i * 0.6}s`, fontSize: 14 + i * 5 }}>z</text>)}<Athlete x={92} pose="sleep" size={62} /></>,
  Race: () => <><Confetti /><g className="walk-arch is-finish"><path d="M110 168 V62 H250 V168" /><text x="180" y="52" textAnchor="middle">FINISH</text></g><Athlete x={152} className="walk-arrive" /><Athlete x={152} pose="victory" className="walk-cheer" /></>,
}

/** One short scene. It only illustrates: everything it means is in the words beside it, so it's hidden from screen readers.
 * `still` shows the finished picture without playing, for a clip that opens while the runner has motion paused. */
export function WalkthroughClip({ scene, weeks, paused, still }: { scene: WalkthroughScene; weeks: Weeks; paused: boolean; still: boolean }) {
  return <svg className={`walk-clip is-${scene.toLowerCase()}${still ? ' is-still' : paused ? ' is-paused' : ''}`} viewBox="0 0 360 200" aria-hidden="true" focusable="false">
    {scene !== 'Hills' && <Road />}
    {CLIPS[scene]?.(weeks)}
  </svg>
}
