import type { components } from './api-schema'

// Aliases over the generated OpenAPI types. Regenerate with `npm run gen:api`; never hand-edit shapes here.
type Schemas = components['schemas']

export type DayOfWeek = Schemas['DayOfWeek']
export type PrivateDays = Schemas['PrivateDays']
/** A plan made for this runner, waiting for them with the clips that explain it. */
export type PreparedPlan = Schemas['PreparedPlanDto']
export type WalkthroughScene = Schemas['WalkthroughScene']
export type Experience = Schemas['Experience']
/** How hard a plan is. The runner picks it; nothing is chosen for them. */
export type TrainingLevel = Schemas['TrainingLevel']
export type PaceZone = Schemas['PaceZone']
export type SessionType = Schemas['SessionType']
export type TrainingPhase = Schemas['TrainingPhase']
export type DistanceCategory = Schemas['DistanceCategory']
export type Race = Schemas['RaceDto']
export type TrainingPlan = Schemas['TrainingPlanDto']
export type PlanWeek = Schemas['PlanWeekDto']
export type Session = Schemas['SessionDto']
export type SessionStep = Schemas['SessionStepDto']
export type Exercise = Schemas['Exercise']
export type StrengthExercise = Schemas['StrengthExerciseDto']
export type PaceZoneRange = Schemas['PaceZoneDto']
export type Prediction = Schemas['PredictionDto']
export type GeneratePlanRequest = Schemas['GeneratePlanQuery']
export type GoalOutlook = Schemas['GoalOutlookDto']
export type GoalVerdict = Schemas['GoalVerdict']
export type GoalFeasibility = Schemas['GoalFeasibility']
export type GoalFactor = Schemas['GoalFactor']
export type NextGoal = Schemas['NextGoal']
export type NextGoals = Schemas['NextGoalsDto']
export type Runner = Schemas['RunnerDto']
export type Units = Schemas['Units']
export type SaveProfileRequest = Schemas['SaveProfileCommand']
export type AcceptPrivacyRequest = Schemas['AcceptPrivacyNoticeCommand']
export type SavedPlanSummary = Schemas['SavedPlanSummaryDto']
export type SavedPlan = Schemas['SavedPlanDto']
export type SavedPlanStatus = Schemas['SavedPlanStatus']
export type CoachNote = Schemas['CoachNoteDto']
export type CoachVerdict = Schemas['CoachVerdict']
export type CoachReason = Schemas['CoachReason']
export type CoachingProposal = Schemas['CoachingProposalDto']
/** A goal the rules suggest, with the plan now and the plan it would give. No suggestion: only the current goal. */
export type GoalReview = Schemas['GoalReviewDto']
/** What a plan asks for at its biggest: the longest of each kind of run in it. */
export type PlanEffort = Schemas['PlanEffort']
/** This runner's own plan at each level, and the level that fits what they do now. */
export type LevelGuide = Schemas['LevelChoicesDto']
export type PlanLevel = Schemas['PlanLevelDto']
/** A plan made easier or harder, previewed. Nothing changes until it's applied with its token. */
export type LevelPreview = Schemas['LevelPreviewDto']
export type LevelRequest = Schemas['LevelRequest']
export type RemainingWeekProposal = Schemas['RemainingWeekProposalDto']
export type LifeChange = Schemas['LifeChange']
export type MatchRunRequest = Schemas['MatchRunRequest']
export type LifeProposal = Schemas['LifeProposalDto']
export type LifeSituation = Schemas['LifeSituation']
// `type` is additive: when set, the run keeps that steady type (a long run stays a long run) instead of becoming easy.
export type SessionRevision = Schemas['SessionRevision'] & { type?: SessionType | null }
/** Time off the runner planned. The plan is laid around it; nothing in it counts as missed. */
export type TrainingBreak = Schemas['BreakDto']
export type BreakReason = Schemas['BreakReason']
export type BreakActivity = Schemas['BreakActivity']
export type BreakRequest = Schemas['BreakRequest']
export type BreakPreview = Schemas['BreakPreviewDto']
export type PlannedHoliday = Schemas['PlannedHoliday']
export type RecoveryReadiness = Schemas['RecoveryReadiness']
/** How the legs felt after a run. Optional recovery answers for the private coach. */
export type LegSoreness = Schemas['LegSoreness']
/** The recovery answers the private coach reads. Optional to send. */
export interface RecoveryAnswers { soreness?: LegSoreness; ill?: boolean; cramps?: boolean }
export type CheckIn = Schemas['CheckInDto'] & RecoveryAnswers
export type CheckInRequest = Omit<Schemas['CheckInRequest'], 'independentMetrics' | 'expectMissing' | keyof RecoveryAnswers> & { independentMetrics?: boolean; expectMissing?: boolean } & RecoveryAnswers
export type CheckInStatus = Schemas['CheckInStatus']
export type PainLevel = Schemas['PainLevel']
export type BodyArea = Schemas['BodyArea']
export type Setback = Schemas['Setback']
export type RunWalkMode = Schemas['RunWalkMode']
export type RunWalk = Schemas['RunWalkDto']
export type Replan = Schemas['ReplanDto']
export type StageExecution = Schemas['StageExecution']
export type WorkoutExecution = Schemas['WorkoutExecution']
export type SessionAssessment = Schemas['SessionAssessment']
export type RunRating = Schemas['RunRating']
export type RunAnalysis = Schemas['RunAnalysisDto']
export type Activity = Schemas['ActivityDto']
export type ActivitySummary = Schemas['ActivitySummaryDto']
export type DetectedRun = Schemas['DetectedRunDto']
export type ActivityKind = Schemas['ActivityKind']
export type Split = Schemas['SplitDto']
export type BestEffort = Schemas['BestEffortDto']
export type PlannedVsActual = Schemas['PlannedVsActualDto']
export type Halves = Schemas['HalvesDto']
export type Review = Schemas['ReviewDto']
export type HeartRate = Schemas['HeartRateDto']
export type HeartRateZone = Schemas['HeartRateZoneDto']
export type BulkImport = Schemas['BulkImportDto']
export type BulkImportFile = Schemas['BulkImportFileDto']
export type ImportStatus = Schemas['ImportStatus']
export type ActivitySource = Schemas['ActivitySource']
export type RunSource = Schemas['SourceDto']
export type RecordingFormat = Schemas['RecordingFormat']
export type RunData = Schemas['RunDataDto']
export type TrainingInsights = Schemas['TrainingInsightsDto']
export type SyncedCompletion = Schemas['SyncedCompletionDto']
export type ProgressStory = Schemas['ProgressStoryDto']
export type ProgressStoryResult = Schemas['ProgressStoryResult']
export type ProgressGap = Schemas['ProgressGap']
export type Readiness = Schemas['ReadinessDto']
export type Feeling = Schemas['Feeling']
export type SleepQuality = Schemas['SleepQuality']
export type Soreness = Schemas['Soreness']
export type TrainingTrends = Schemas['TrainingTrendsResult']
export type CoachingDecision = Schemas['CoachingDecisionDto']
export type InsightGap = Schemas['InsightGap']
export type NextStepReason = Schemas['NextStepReason']
export type TotalsBreakdown = Schemas['TotalsBreakdownDto']
export type SyncIssue = Schemas['SyncIssueDto']
export type Shoe = Schemas['ShoeDto']
export type ShoeWear = Schemas['ShoeWear']
export type SaveShoe = Schemas['SaveShoeRequest']
export type UnwornRun = Schemas['UnassignedRunDto']
export type PersonalBest = Schemas['PersonalBestDto']
// Older responses omit this additive availability flag.
export type LoggedRun = Omit<Schemas['LoggedRunDto'], 'distanceUnreported' | 'cachedUntil'> & { distanceUnreported?: boolean; cachedUntil?: string | null }
export type PaceVerdict = Schemas['PaceVerdict']
export type StravaStatus = Schemas['StravaStatusDto']
export type StravaDisconnected = Schemas['StravaDisconnectedDto']
export type Reminders = Schemas['RemindersDto']
export type CalendarLink = Schemas['CalendarLinkDto']
export type ReminderDevice = Schemas['ReminderDeviceDto']
export type TurnOnRemindersRequest = Schemas['TurnOnRemindersCommand']
export type TestNotificationResult = Schemas['TestNotificationDto']

/** Monday first, the way most runners plan a week. */
export const WEEK: readonly DayOfWeek[] = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']

export const SHORT_DAY: Record<DayOfWeek, string> = {
  Monday: 'Mon',
  Tuesday: 'Tue',
  Wednesday: 'Wed',
  Thursday: 'Thu',
  Friday: 'Fri',
  Saturday: 'Sat',
  Sunday: 'Sun',
}

export type NotificationPreferences = Schemas['NotificationPreferencesDto']

/** The personal coach's weekly review (GET /me/personal-coach). Only the one runner it is switched on for gets one. */
export interface PersonalCoachReview {
  weekStart: string
  verdict: 'Ease' | 'Hold' | 'Progress'
  easeSignals: string[]
  flags: string[]
  wins: string[]
  signals: { plannedKm: number; doneKm: number; runsDone: number; runsMatched?: number | null; runsPlanned: number; sleepHours: number | null; restingHeartRateChange: number | null }
  change: { kind: 'None' | 'LighterWeek' | 'EasyInstead' | 'Paces' | 'AddDistance' | 'MarathonBlock' | 'MarathonGoal' | 'WeeklyPlan'; summary: string }
  timeTrial: { metres: number; seconds: number; vdot: number; predictedHalfSeconds: number; predictedRaceSeconds?: number | null; raceKm?: number | null } | null
  evidenceNotes?: string[]
}

/** One step of a private session, as the server stores it. */
export interface PrivateStep {
  kind: 'WarmUp' | 'Run' | 'Recover' | 'CoolDown' | 'Repeat'
  distanceKm: number | null
  durationSeconds: number | null
  zone: string | null
  fastestSecondsPerKm: number | null
  slowestSecondsPerKm: number | null
  effort: string | null
  times: number
  steps: PrivateStep[]
}

/** A private session: a run with steps, or a gym session with its class and minutes. */
export interface PrivateSession {
  id: string
  date: string
  type: string
  title: string
  targetRpe: number
  steps: PrivateStep[]
  notes?: string | null
  gym?: 'Upper' | 'Lower' | null
  durationMinutes?: number | null
  reducedLoad?: boolean
  sets?: number | null
  timeTrial?: boolean | null
}

/** One future session as it is and as the weekly recommendation would make it. */
export interface SessionEdit {
  sessionId: string
  before: PrivateSession
  after: PrivateSession
  reason: string
  /** The day a gym session is really on, when the runner moved it. */
  movedTo?: string | null
}

/** The coach's complete recommendation for one week, accepted or declined as a whole. */
export interface WeeklyProposal {
  forWeek: string
  source: 'Rules' | 'Provider'
  expiresAfter: string
  rationale: string[]
  uncertainty: string[]
  goal: {
    goalSeconds: number
    estimateFastSeconds: number | null
    estimateSlowSeconds: number | null
    confidence: 'low' | 'medium' | 'high'
    testPaceSecondsPerKm: number | null
    gaps: string[]
  }
  edits: SessionEdit[]
  weekKmBefore: number
  weekKmAfter: number
  longRun?: string | null
  providerOutcome?: string | null
}

/** The coach's suggestion for the week after the one reviewed. Nothing changes in the plan unless the runner accepts. */
export interface PersonalCoachSuggestion {
  weekStart: string
  forWeek: string
  kind: 'LighterWeek' | 'EasyInstead' | 'Paces' | 'AddDistance' | 'MarathonBlock' | 'MarathonGoal' | 'WeeklyPlan'
  summary: string
  status: 'Pending' | 'Accepted' | 'Declined' | 'Expired' | 'NeedsReview'
  proposal?: WeeklyProposal | null
  /** Every run a new marathon target would change. */
  edits?: SessionEdit[]
  /** Edited sessions already downloaded to the watch as they are now. */
  onWatch?: string[]
}

export interface PersonalCoachChange {
  weekStart: string
  at: string
  kind: string
  summary: string
  undoable?: boolean
  undoneAt?: string | null
  edits?: SessionEdit[]
  /** Sessions this change rewrote after they were downloaded: the watch still has the old copy. */
  onWatch?: string[]
}

/** Owner-only: whether each part of the coach is switched on and working. Yes/no and names only. */
export interface CoachStatus {
  coachOn: boolean
  weeklyEngineOn: boolean
  garminConfigured: boolean
  aiConfigured: boolean
  aiModel: string | null
  pilotOn: boolean
  assistantConsent: boolean
  privatePlan: boolean
  lastReviewWeek: string | null
  lastReviewAt: string | null
  lastOutcome: string | null
  lastAiReviewWeek: string | null
  aiWillRun: boolean
}

/** A live check: a reason code (ok, not_configured, timeout, rate_limited, unavailable, refused, malformed) and when. */
export interface CoachCheck {
  check: 'ai' | 'garmin'
  outcome: string
  at: string
  runs?: number | null
}

/** Provisional feedback on the latest checked-in run; Sunday's review decides any change. */
export interface PostRunNote {
  date: string
  session: string
  at: string
  lines: string[]
  nextWeek: string
}

export interface PersonalCoach {
  latest: PersonalCoachReview | null
  changes: PersonalCoachChange[]
  suggestion?: PersonalCoachSuggestion | null
  afterRun?: PostRunNote | null
}

/** Private owner pilot contract. These results are explicitly recorded elapsed measurements. */
export interface PrivateBenchmarkResult {
  id: string
  date: string
  distanceKm: number
  elapsedSeconds: number
  effort: number
  kind: 'Benchmark' | 'Race'
}

export interface PrivateTrainingOutlook {
  evidenceRequirement?: string
  projectionOnly?: boolean
  reviewSlowerGoal?: boolean
  status: 'Estimate' | 'InsufficientEvidence'
  goalVerdict: GoalVerdict
  goalSeconds: number
  lowerSeconds?: number | null
  upperSeconds?: number | null
  centralSeconds?: number | null
  confidence: 'Low' | 'Moderate' | 'Unknown'
  evidenceCount: number
  latestResultDate?: string | null
  summary: string
  reasons: string[]
}

export type PrivatePilotChangeKind = 'EaseWeek' | 'EaseSession' | 'CalibratePaces'
/** autoEase is a legacy field: current responses return false and the pilot requires owner acceptance. */
export interface PrivatePilotConsent { assistantAccess: boolean; autoEase: boolean }
export interface PrivatePilotRevision {
  id: string
  at: string
  kind: PrivatePilotChangeKind | 'Undo'
  reason: string
  assistant: boolean
  automatic?: boolean
  undoes: string | null
  dates: string[]
}

export interface PrivateRecordingCandidate {
  activityId: string; date: string; distanceKm: number; elapsedSeconds: number; source: 'Strava' | 'Upload'
  cachedUntil: string | null; recordedOnGarmin: boolean; viewUrl: string | null; used: boolean; trainingOnly: boolean; canConfirm: boolean; hasFeedback: boolean; effort: number | null; reason: string
}
export interface PrivateTrainingSnapshot {
  from: string; through: string; runs: number; stravaRuns: number; uploads: number; distanceKm: number
  longestRunKm: number; typicalWeeklyKm: number; completeWeeks: number; longRuns: number; qualityRuns: number
  ratedRuns: number; heartRateRuns: number; medianEasyDriftPercent: number | null; advice: string
  reasons: string[]; weeks: { start: string; distanceKm: number; runs: number; complete: boolean; known?: boolean }[]
  recordings: PrivateRecordingCandidate[]; expiresAt: string | null; stravaStatus: string
}

/** Any runner's outlook for their own plan, worked out from held runs on each read. */
export interface PerformanceOutlook {
  raceAim: string | null; raceAimVerdict?: GoalVerdict; outlook: PrivateTrainingOutlook; runs: number; stravaRuns: number
  longestRunKm: number; typicalWeeklyKm: number | null; expiresAt: string | null
}

export interface RaceAimPreview { plan: TrainingPlan; notes: string[]; stamp: string }

export interface PrivateCoachPilot {
  timeTrial?: {
    plannedOn: string; date: string; distanceKm: number; elapsedSeconds: number
    estimatedRaceSeconds: number | null
    reach: 'WithinReach' | 'Stretch' | 'Beyond' | 'NotAssessed'
    fasterPacesHeld: boolean
  } | null
  paceReview?: PrivatePilotChange | null
  paceReviewNote?: string | null
  importedTraining?: PrivateTrainingSnapshot | null
  /** The finish the runner dreams of, as a time span. */
  raceAim?: string | null
  raceAimVerdict?: GoalVerdict
  planId: string
  consent: PrivatePilotConsent
  benchmarks: PrivateBenchmarkResult[]
  outlook: PrivateTrainingOutlook
  plan: TrainingPlan
  revisions: PrivatePilotRevision[]
}

export interface PrivatePilotChange {
  fitnessReview?: boolean
  kind: PrivatePilotChangeKind
  reason: string
  sessionId?: string | null
  weekStart?: string | null
  paceShiftSeconds?: number | null
  benchmarkId?: string | null
}

export interface PrivatePilotPreview {
  token: string
  expiresAt: string
  reviewRequired: boolean
  summary: string
  before: TrainingPlan
  proposed: TrainingPlan
  reason: string
  /** Made by the owner's assistant; it still needs the owner's own Apply. */
  fromAssistant: boolean
}

export interface PrivatePilotApplied {
  applied: boolean
  reviewRequired: boolean
  revisionId: string | null
  message: string
  context: PrivateCoachPilot
}

