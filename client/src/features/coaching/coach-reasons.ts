import type { CoachReason } from '../../lib/types'

/** Why, in Taperday's voice. The API sends the reasons as codes so the words live in one place. */
export const WHY: Record<CoachReason, string> = {
  FewCheckIns: 'Check in after your runs and I’ll fit each week to you.',
  RanAsPlanned: 'Last week went to plan.',
  FeltHarderThanPlanned: 'Several runs last week felt harder than they should.',
  MissedVolume: 'Last week came in well short of the plan.',
  HighHeartRateDrift: 'Your heart rate drifted up on easy runs, a sign of tiredness.',
  Niggles: 'Something niggled on more than one run.',
  Pain: 'Something hurt enough to change how you ran.',
  FeltEasierThanPlanned: 'Your hard sessions felt easier than they should.',
  FasterThanPlanned: 'You ran your hard sessions faster than planned.',
  StrugglingTwice: 'That’s two tough weeks in a row, so the easier week comes now.',
  ThrivingTwice: 'That’s two strong weeks in a row.',
  BackFromABreak: 'You were on a planned break, so nothing from it counts against you.',
  JustReplanned: 'You rebuilt your plan last week, so this week follows it as it is.',
  BuildingConsistency: 'Keep building consistency. Progression needs three strong weeks, complete logs and a positive recovery check.',
  RecoveryFatigue: 'You reported that you still feel tired, so recovery comes first.',
  RecoveryIllness: 'You reported feeling unwell or not ready to train. Rest and use the illness replan when ready.',
  RecoveryWeek: 'This is a recovery or taper week. Feeling good is a reason to respect it.',
  OneDemandAtATime: 'Only one demand increases: distance, workout difficulty or pace.',
  LighterWeekDone: 'You kept the lighter week light, so your strong weeks still count.',
  TimeTrialNext: 'Want to know if you could aim higher? Run a timed 5 or 10 km in place of a hard session, then log it as an extra run with its distance and time.',
}
