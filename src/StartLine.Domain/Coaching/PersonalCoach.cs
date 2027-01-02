using System.Globalization;
using StartLine.Domain.Activities;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

public enum PersonalVerdict
{
    /// <summary>Recovery or load says back off: next week gets lighter.</summary>
    Ease,

    /// <summary>Keep the plan as written and fix the things flagged.</summary>
    Hold,

    /// <summary>Everything went well. The plan already builds; after repeated good work the coach may suggest quicker work paces.</summary>
    Progress,
}

/// <summary>What the runner did with the coach's suggestion. The coach never changes the plan by itself.</summary>
public enum CoachSuggestionStatus
{
    /// <summary>Nothing to decide: the review suggests keeping the plan as written.</summary>
    None,

    Pending,
    Accepted,
    Declined,
}

/// <summary>
/// The runner's own word on a run, from a check-in. Optional: it adds to what the watch saw and never replaces it.
/// <paramref name="Pain"/> means it hurt enough to change the run or stop.
/// </summary>
public sealed record PersonalFeedback(DateOnly Date, int? Effort, bool Pain, SessionType? SessionType = null)
{
    public LegSoreness Soreness { get; init; }

    public bool Ill { get; init; }

    public bool Cramps { get; init; }

    /// <summary>Some pain, but not enough to change the run.</summary>
    public bool Niggle { get; init; }

    /// <summary>They cut it short, swapped it for an easy run or skipped it.</summary>
    public bool NotAsPlanned { get; init; }
}

public enum CoachChangeKind
{
    None,

    /// <summary>The easy and long running of one week scaled down (never below <see cref="PersonalCoach.LightestWeek"/>).</summary>
    LighterWeek,

    /// <summary>One quality session becomes an easy run.</summary>
    EasyInstead,

    /// <summary>The Tempo, Interval and Race pace bands move after a time trial (capped per week).</summary>
    Paces,
    AddDistance,
    MarathonBlock,
    MarathonGoal,

    /// <summary>A coordinated set of edits for one week (<see cref="WeeklyProposal"/>), accepted or declined as one.</summary>
    WeeklyPlan,
}

/// <summary>A run from the runner's watch: when, how far, the watch's training load and its samples.</summary>
public sealed record PersonalRun(DateOnly Date, double Kilometres, double TrainingLoad, IReadOnlyList<ActivitySample> Samples);

/// <summary>One night and morning: resting heart rate, whether HRV was in its balanced range, hours slept.</summary>
public sealed record PersonalRecovery(DateOnly Date, int? RestingHeartRate, bool? HrvBalanced, double? SleepHours);

/// <summary>The heart-rate caps that keep easy days easy.</summary>
public sealed record PersonalCoachLimits(int EasyHeartRateCap, int LongRunHeartRateCap)
{
    /// <summary>Easy at about 76.5% of max heart rate, long runs 5 beats more: 150 and 155 for a max of 196.</summary>
    public static PersonalCoachLimits FromMaxHeartRate(int maxHeartRate) =>
        new(HeartRateZones.EasyLimit(maxHeartRate), HeartRateZones.LongRunLimit(maxHeartRate));
}

/// <param name="WeekStart">Monday of the week being reviewed.</param>
/// <param name="Today">The runner's local today (the Monday after that week): only sessions after it may change.</param>
/// <param name="Runs">Runs from four weeks before <paramref name="WeekStart"/> to the end of that week.</param>
/// <param name="Recovery">Daily recovery for the same span.</param>
/// <param name="ProtectedDates">Dates the runner already changed themselves: the coach leaves those sessions alone.</param>
/// <param name="Previous">Last week's review, for "the same signal two weeks running".</param>
public sealed record PersonalWeekInput(
    DateOnly WeekStart,
    DateOnly Today,
    DateOnly RaceDate,
    PrivatePrescription Plan,
    IReadOnlyList<PersonalRun> Runs,
    IReadOnlyList<PersonalRecovery> Recovery,
    PersonalCoachLimits Limits,
    IReadOnlySet<DateOnly> ProtectedDates,
    PersonalWeekReview? Previous)
{
    /// <summary>The race distance, for the time trial's race prediction.</summary>
    public double RaceKm { get; init; } = 21.0975;

    /// <summary>The time the plan trains for. In a marathon plan it limits how quick a time trial can make tempo and intervals.</summary>
    public TimeSpan? Goal { get; init; }

    /// <summary>Days with a run the runner marked as training only: never a time trial.</summary>
    public IReadOnlySet<DateOnly> TrainingOnlyDays { get; init; } = new HashSet<DateOnly>();

    /// <summary>Check-ins for the reviewed week. Missing feedback is unknown, never a failure.</summary>
    public IReadOnlyList<PersonalFeedback> Feedback { get; init; } = [];

    /// <summary>
    /// What was planned on each day up to the end of the reviewed week, when the runner changed plans in that time: each
    /// day from the plan they were on. Null when <see cref="Plan"/> was the only one.
    /// </summary>
    public IReadOnlyList<PrivateSession>? PastSessions { get; init; }

    /// <summary>Part of the reviewed week was run on an earlier plan: it can ease this plan, never earn quicker paces on it.</summary>
    public bool PlanChanged { get; init; }

    /// <summary>The Monday of the week the review prepares: the week after the one reviewed.</summary>
    public DateOnly TargetWeek => WeekStart.AddDays(7);
}

public sealed record SessionOutcome(Guid SessionId, DateOnly Date, string Title, double PlannedKm, double DoneKm, DateOnly? DoneOn,
    double? ShareAboveCap, double? WorkMinutesPlanned, double? WorkMinutesAtPace)
{
    /// <summary>Rep by rep, for sessions with two or more work reps and one complete recording.</summary>
    public RepRead? Reps { get; init; }
}

public sealed record PersonalSignals(double PlannedKm, double DoneKm, int RunsDone, int RunsPlanned, double AcuteLoad, double ChronicLoad,
    double? LoadRatio, double? RestingHeartRateChange, int HrvOffNights, double? SleepHours, double? EasyPaceAtCap, double? EasyPaceAtCapBefore)
{
    /// <summary>A matched recording is distinct from reaching the planned-distance completion threshold.</summary>
    public int? RunsMatched { get; init; }
}

public sealed record CoachChange(CoachChangeKind Kind, DateOnly? WeekStart = null, double? Factor = null, Guid? SessionId = null,
    int? PaceShiftSeconds = null, string Summary = "", int? GoalSeconds = null, string? PlanStamp = null)
{
    public static readonly CoachChange None = new(CoachChangeKind.None);
}

public sealed record TimeTrialResult(int Metres, int Seconds, double Vdot, int PredictedHalfSeconds)
{
    /// <summary>The predicted time over the plan's own race distance (null on reviews saved before it was added).</summary>
    public int? PredictedRaceSeconds { get; init; }

    public double? RaceKm { get; init; }
}

/// <param name="EaseSignals">The reasons to ease found this week, kept so next week can tell a repeat from a one-off.</param>
public sealed record PersonalWeekReview(DateOnly WeekStart, PersonalVerdict Verdict, IReadOnlyList<string> EaseSignals,
    IReadOnlyList<string> Flags, IReadOnlyList<string> Wins, PersonalSignals Signals, IReadOnlyList<SessionOutcome> Sessions,
    CoachChange Change, TimeTrialResult? TimeTrial)
{
    public IReadOnlyList<string> EvidenceNotes { get; init; } = [];

    /// <summary>A change is only ever suggested; it waits here until the runner accepts or declines it.</summary>
    public CoachSuggestionStatus Suggestion { get; init; }

    public DateTimeOffset? SuggestionAnsweredAt { get; init; }

    /// <summary>The complete recommendation behind a <see cref="CoachChangeKind.WeeklyPlan"/> change.</summary>
    public WeeklyProposal? Proposal { get; init; }

    /// <summary>How the weekly engine decided, as a reason code (rules_only, provider_used, timeout, …). Null before the engine.</summary>
    public string? WeeklyOutcome { get; init; }

    /// <summary>The first day the week was compared with, when earlier plans were read too. Null when only this plan was.</summary>
    public DateOnly? PlannedFrom { get; init; }

    /// <summary>The Monday of the week the suggestion is for.</summary>
    public DateOnly TargetWeek => WeekStart.AddDays(7);
}

/// <summary>
/// A weekly coach for one runner's private plan, from their own watch data. It reads the week like a coach (did the runs
/// happen, were easy runs easy, was the work done at pace, how is load and recovery), adds the runner's optional check-ins
/// (effort, pain), and suggests at most one small change to the following week. The runner decides; nothing is applied here.
/// Pure: no clock, no I/O. Every threshold is a named constant with a test.
/// </summary>
public static class PersonalCoach
{
    public const double LightestWeek = 0.85;
    public const double EasyShareAboveCapAllowed = 0.20;
    public const double WorkShareFailed = 0.60;
    public const double WorkShareHeld = 0.90;
    public const double OverDistance = 1.30;
    public const double LoadJump = 1.40;
    public const double LoadSteadyLow = 0.80;
    public const double LoadSteadyHigh = 1.30;
    public const double RestingHeartRateUp = 4;
    public const int HrvOffNights = 3;
    public const double ShortSleepHours = 5.5;
    public const double DoneShare = 0.60;
    public const double MaximumMovedDistanceShare = 1.50;
    public const double ProgressCompliance = 0.80;
    public const int MaxPaceShiftAfterTimeTrial = 8;
    public const int TaperDays = 14;
    public const int MinimumWorkStepSeconds = 45;
    public const int MaximumPaceSampleGapSeconds = 10;
    public const int MaximumPaceEndpointMetres = 20;
    private const int PaceWindowSeconds = 30;

    /// <summary>With a paused watch, rest inside the work may go over what was planned by this share of the work.</summary>
    public const double ExtraRestShare = 0.10;

    /// <summary>Seconds per km quicker for work paces after repeated on-pace quality work.</summary>
    public const int ProgressPaceStep = 3;

    /// <summary>A check-in this many RPE points above or below the session's target counts as harder or easier.</summary>
    public const int EffortMargin = 2;

    /// <summary>"Felt harder" on at least this many days is a reason to ease; a single day holds progression.</summary>
    public const int HarderDays = 2;

    private static readonly SessionType[] EasyTypes =
        [SessionType.Easy, SessionType.Recovery, SessionType.EasyWithStrides, SessionType.LongRun, SessionType.Shakeout, SessionType.MediumLongRun];

    public static PersonalWeekReview Review(PersonalWeekInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var weekEnd = input.WeekStart.AddDays(6);
        var written = input.PastSessions ?? input.Plan.Sessions;
        var planned = written.Where(s => s.Type != SessionType.Strength && s.Date >= input.WeekStart && s.Date <= weekEnd)
            .OrderBy(s => s.Date).ToList();
        var runsByDate = input.Runs.Where(r => r.Date >= input.WeekStart && r.Date <= weekEnd)
            .GroupBy(r => r.Date).ToDictionary(g => g.Key, g => g.ToList());
        var plannedDates = planned.Select(s => s.Date).ToHashSet();
        var planStart = written.Select(s => s.Date).DefaultIfEmpty(input.WeekStart).Min();
        var flags = new List<string>();
        var wins = new List<string>();
        var outcomes = new List<SessionOutcome>();
        TimeTrialResult? timeTrial = null;
        var trialDays = new HashSet<DateOnly>();
        var done = 0;
        var qualityFailed = 0;

        foreach (var session in planned)
        {
            var (runs, movedTo) = Take(session, runsByDate, plannedDates, planStart);
            var plannedKm = session.DistanceKm;
            var doneKm = runs.Sum(r => r.Kilometres);
            // A run a day either side stands in for the session: say which day was actually run, not just the planned one.
            var when = movedTo is { } ran
                ? string.Create(CultureInfo.InvariantCulture, $"run {ran:ddd d MMM}, planned {session.Date:ddd d MMM}")
                : string.Create(CultureInfo.InvariantCulture, $"{session.Date:ddd d MMM}");
            if (doneKm >= DoneShare * plannedKm) done++;
            if (plannedKm > 0 && doneKm > OverDistance * plannedKm)
                flags.Add(string.Create(CultureInfo.InvariantCulture, $"{session.Title} ({when}): {doneKm:0.0} km against {plannedKm:0.0} planned."));

            double? share = null;
            var samples = runs.SelectMany(r => r.Samples).ToList();
            if (runs.Count > 0 && EasyTypes.Contains(session.Type))
            {
                var cap = IsLong(session.Type) ? input.Limits.LongRunHeartRateCap : input.Limits.EasyHeartRateCap;
                share = ShareAbove(runs, cap);
                if (share > EasyShareAboveCapAllowed)
                    flags.Add(string.Create(CultureInfo.InvariantCulture, $"{session.Title} ({when}): {share:0%} of recorded time above an estimated {cap} bpm easy-effort guide."));
            }

            double? workPlanned = null, workAtPace = null;
            RepRead? reps = null;
            var work = WorkSteps(session.Steps, 1).ToList();
            if (runs.Count > 0 && work.Count > 0)
            {
                var wanted = work.Sum(w => w.Seconds);
                var slowest = work.Max(w => w.Slowest);
                workPlanned = wanted / 60;
                double held = 0, observed = 0;
                foreach (var run in runs)
                {
                    var pace = ObserveWorkPace(run.Samples, slowest);
                    held += pace.Held;
                    observed += pace.Observed;
                }

                // A complete stream is needed: warm-up and cool-down samples cannot stand in for missing work.
                // This checks coverage, not rep alignment. Summary distance still counts for completion.
                if (runs.All(HasCompletePaceTrace) && observed >= wanted && PausesSettled(runs, session.Steps, slowest, held, wanted))
                {
                    workAtPace = held / 60;
                    // A time trial or a race on the way is a measurement: a slow one is a result, not a session gone wrong.
                    if (held < WorkShareFailed * wanted && !session.IsTimeTrial && session.Event != true)
                    {
                        qualityFailed++;
                        flags.Add(string.Create(CultureInfo.InvariantCulture, $"{session.Title}: {held / 60:0} of {wanted / 60:0} min at work pace ({Clock(slowest)}/km or faster)."));
                    }
                    else if (held >= WorkShareHeld * wanted)
                        wins.Add(string.Create(CultureInfo.InvariantCulture, $"{session.Title}: work pace held for {held / 60:0} of {wanted / 60:0} min."));

                    // Rep by rep needs one recording without pauses: two files can't be lined up into one set of reps, and a pause
                    // can be a recovery, a traffic light or a rep that wasn't recorded.
                    if (runs.Count == 1 && PausedSeconds(runs[0]) <= 0 && RepAnalysis.Read(runs[0].Samples, session.Steps) is { } read)
                    {
                        reps = read;
                        if (read.Repeatable)
                            wins.Add(string.Create(CultureInfo.InvariantCulture, $"{session.Title}: {read.Found} reps within {read.SpreadSeconds:0} s/km of each other."));
                    }
                }
            }

            if (runs.Count > 0 && session is { IsTimeTrial: true, TrialKm: { } km } && km * 1000 is var metres && TrialSeconds(runs, metres) is { } seconds
                && WasTheTrial(input, session.Date, movedTo, seconds / km))
            {
                trialDays.UnionWith([session.Date, movedTo ?? session.Date]);
                var vdot = Daniels.Vdot(metres, seconds);
                timeTrial = new TimeTrialResult((int)metres, (int)Math.Round(seconds), Math.Round(vdot, 1), (int)Math.Round(Daniels.RaceSeconds(vdot, 21097.5)))
                {
                    PredictedRaceSeconds = (int)Math.Round(Daniels.RaceSeconds(vdot, input.RaceKm * 1000)),
                    RaceKm = input.RaceKm,
                };
            }

            outcomes.Add(new SessionOutcome(session.Id, session.Date, session.Title, Math.Round(plannedKm, 1), Math.Round(doneKm, 1), movedTo,
                share is null ? null : Math.Round(share.Value, 2), workPlanned is null ? null : Math.Round(workPlanned.Value, 1),
                workAtPace is null ? null : Math.Round(workAtPace.Value, 1))
            { Reps = reps });
        }

        // Load: the watch's training load this week against the average of the four weeks before.
        var acute = input.Runs.Where(r => r.Date >= input.WeekStart && r.Date <= weekEnd).Sum(r => r.TrainingLoad);
        var chronic = input.Runs.Where(r => r.Date >= input.WeekStart.AddDays(-28) && r.Date < input.WeekStart).Sum(r => r.TrainingLoad) / 4;
        double? ratio = chronic > 0 ? acute / chronic : null;

        var week = input.Recovery.Where(r => r.Date >= input.WeekStart && r.Date <= weekEnd).ToList();
        var before = input.Recovery.Where(r => r.Date >= input.WeekStart.AddDays(-28) && r.Date < input.WeekStart).ToList();
        double? restingChange = Mean(week.Select(r => r.RestingHeartRate)) is { } now && Mean(before.Select(r => r.RestingHeartRate)) is { } then ? now - then : null;
        var hrvOff = week.Count(r => r.HrvBalanced == false);
        var sleep = Mean(week.Select(r => r.SleepHours));

        var easyNow = PaceAtCap(input.Runs.Where(r => r.Date >= input.WeekStart && r.Date <= weekEnd), input.Limits.EasyHeartRateCap);
        var easyBefore = PaceAtCap(input.Runs.Where(r => r.Date >= input.WeekStart.AddDays(-28) && r.Date < input.WeekStart), input.Limits.EasyHeartRateCap);

        var ease = new List<string>();
        if (ratio > LoadJump) ease.Add(string.Create(CultureInfo.InvariantCulture, $"Training load jumped: {acute:0} this week against a {chronic:0} average."));
        if (restingChange >= RestingHeartRateUp) ease.Add(string.Create(CultureInfo.InvariantCulture, $"Resting heart rate is up {restingChange:0.0} bpm on your usual."));
        if (hrvOff >= HrvOffNights) ease.Add($"HRV was out of its normal range on {hrvOff} nights.");
        if (sleep < ShortSleepHours) ease.Add(string.Create(CultureInfo.InvariantCulture, $"Sleep averaged {sleep:0.0} hours."));
        if (qualityFailed > 0) ease.Add(qualityFailed == 1 ? $"A quality session {ShortOfPace}" : $"{qualityFailed} quality sessions {ShortOfPaces}");

        // Pace achieved and effort required are separate observations. A hard rating must not need a failed pace
        // comparison to be heard. It holds progression on its own; easing still needs the existing pattern/recovery rules.
        var feedback = input.Feedback.Where(f => f.Date >= input.WeekStart && f.Date <= weekEnd && f.SessionType != SessionType.Strength).ToList();
        var pain = feedback.Where(f => f.Pain).Select(f => f.Date).Distinct().Order().ToList();
        if (pain.Count > 0)
            ease.Add($"Pain reported on {string.Join(", ", pain.Select(d => d.ToString("ddd d MMM", CultureInfo.InvariantCulture)))}.");
        var harder = new HashSet<DateOnly>();
        var feltEasyOnPace = false;
        foreach (var f in feedback.Where(f => f.Effort is >= 1 and <= 10))
        {
            var session = planned.FirstOrDefault(s => MatchesFeedback(s, f));
            var outcome = outcomes.FirstOrDefault(o => o.Date == f.Date);
            if (session is null || outcome is null) continue;
            var onPace = outcome is { WorkMinutesPlanned: > 0, WorkMinutesAtPace: { } held } && held >= WorkShareHeld * outcome.WorkMinutesPlanned.Value;
            if (AbovePlannedEffort(session, f) && harder.Add(f.Date))
                flags.Add(string.Create(CultureInfo.InvariantCulture, $"Effort on {session.Date:ddd d MMM}: {HistoricalLabel(session.Title)} felt {f.Effort}/10 against {session.TargetRpe}/10 planned. Keep the current work paces."));
            if (f.Effort <= session.TargetRpe - EffortMargin && onPace && !session.IsTimeTrial)
            {
                feltEasyOnPace = true;
                wins.Add($"{session.Title}: on pace, and you rated it easier than planned.");
            }
        }

        if (harder.Count >= HarderDays)
            ease.Add($"Effort: {harder.Count} runs felt harder than planned.");

        var compliance = planned.Count > 0 ? (double)done / planned.Count : 0;
        var repeated = input.Previous is { } previous && ease.Any(e => previous.EaseSignals.Any(p => SameKind(p, e)));
        var verdict = planned.Count == 0 ? PersonalVerdict.Hold
            : pain.Count > 0 || ease.Count >= 2 || (ease.Count == 1 && repeated) ? PersonalVerdict.Ease
            : ease.Count == 0 && flags.Count == 0 && compliance >= ProgressCompliance && ratio is null or (>= LoadSteadyLow and <= LoadSteadyHigh) ? PersonalVerdict.Progress
            : PersonalVerdict.Hold;

        var signals = new PersonalSignals(Math.Round(planned.Sum(s => s.DistanceKm), 1),
            Math.Round(input.Runs.Where(r => r.Date >= input.WeekStart && r.Date <= weekEnd).Sum(r => r.Kilometres), 1), done, planned.Count,
            Math.Round(acute), Math.Round(chronic), ratio is null ? null : Math.Round(ratio.Value, 2), restingChange is null ? null : Math.Round(restingChange.Value, 1),
            hrvOff, sleep is null ? null : Math.Round(sleep.Value, 1), easyNow, easyBefore);
        var onPaceWork = outcomes.Any(o => o is { WorkMinutesPlanned: > 0, WorkMinutesAtPace: { } held } && held >= WorkShareHeld * o.WorkMinutesPlanned.Value);
        var progress = verdict == PersonalVerdict.Progress && !input.PlanChanged && onPaceWork && harder.Count == 0
            && (feltEasyOnPace || (input.Previous is { Verdict: PersonalVerdict.Progress } previousGood && previousGood.Change.Kind != CoachChangeKind.Paces));
        var change = Decide(input, verdict, ease, timeTrial, progress, harder.Count > 0 || pain.Count > 0 || feedback.Any(f => f.Ill || f.Cramps || f.Niggle && trialDays.Contains(f.Date)) || verdict == PersonalVerdict.Ease);
        return ForDisplay(new PersonalWeekReview(input.WeekStart, verdict, ease, flags, wins, signals, outcomes, change, timeTrial)
        {
            Suggestion = change.Kind == CoachChangeKind.None ? CoachSuggestionStatus.None : CoachSuggestionStatus.Pending,
            PlannedFrom = input.PastSessions is null ? null : planStart,
            EvidenceNotes = input.PlanChanged ? ["You changed plans during this week. Each run is compared with the plan you were on that day."] : [],
        }, input.Plan);
    }

    /// <summary>
    /// Rechecks older saved matches without changing their stored review or any plan. A missing distance or an
    /// ineligible nearby run cannot establish a planned session's heart-rate/pace feedback or completion.
    /// </summary>
    public static PersonalWeekReview ForDisplay(PersonalWeekReview review, PrivatePrescription plan)
    {
        var start = review.PlannedFrom ?? plan.Sessions.Select(s => s.Date).DefaultIfEmpty(review.WeekStart).Min();
        var unknownDistance = review.Sessions.Where(s => s.DoneKm <= 0 && (s.ShareAboveCap is not null || s.WorkMinutesAtPace is not null)).ToList();
        var unsupported = review.Sessions.Where(s => s.DoneOn is { } day && !CanMove(day, s.DoneKm, s.PlannedKm, start))
            .Concat(unknownDistance).Distinct().ToList();
        bool Unsupported(string text) => unsupported.Any(s => text.StartsWith(s.Title + " (", StringComparison.Ordinal)
            || text.StartsWith(s.Title + ":", StringComparison.Ordinal));
        var sessions = review.Sessions.Select(s => unsupported.Contains(s)
            ? s with { Title = HistoricalLabel(s.Title), DoneKm = 0, DoneOn = null, ShareAboveCap = null, WorkMinutesAtPace = null }
            : s with { Title = HistoricalLabel(s.Title) }).ToList();
        var qualityFailed = sessions.Any(s => s.WorkMinutesPlanned is > 0 && s.WorkMinutesAtPace is { } held && held < WorkShareFailed * s.WorkMinutesPlanned.Value);
        var notes = review.EvidenceNotes.ToList();
        if (start > review.WeekStart && start <= review.WeekStart.AddDays(6))
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"This plan covers only part of the reviewed week, from {start:ddd d MMM}. Earlier Garmin runs count in the weekly total, outside this plan's session count."));
        if (unsupported.Count > 0)
            notes.Add("Some session feedback is unavailable because a Garmin recording could not be reliably matched to this plan.");
        if (unknownDistance.Count > 0)
            notes.Add("A Garmin recording has heart-rate or pace data without a usable distance. The recorded distance total may be incomplete.");
        foreach (var partial in sessions.Where(s => s.DoneKm > 0 && s.DoneKm < DoneShare * s.PlannedKm))
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"{partial.Title} ({partial.Date:ddd d MMM}): Garmin recorded {partial.DoneKm:0.#} km of {partial.PlannedKm:0.#} km scheduled."));
        return review with
        {
            Sessions = sessions,
            Signals = review.Sessions.Count == 0 ? review.Signals : review.Signals with
            {
                RunsDone = sessions.Count(s => s.PlannedKm > 0 && s.DoneKm >= DoneShare * s.PlannedKm),
                RunsMatched = sessions.Count(s => s.DoneKm > 0),
            },
            Flags = [.. review.Flags.Where(f => !Unsupported(f)).Select(HistoricalLabel)],
            Wins = [.. review.Wins.Where(f => !Unsupported(f)).Select(HistoricalLabel)],
            EaseSignals = [.. review.EaseSignals.Where(e => !Unsupported(e) && (qualityFailed || !e.Contains("quality session", StringComparison.Ordinal))).Select(HistoricalLabel)],
            TimeTrial = unsupported.Any(s => s.Title.Contains("time trial", StringComparison.OrdinalIgnoreCase)) ? null : review.TimeTrial,
            EvidenceNotes = [.. notes.Distinct(StringComparer.Ordinal)],
        };
    }

    private static string HistoricalLabel(string text)
    {
        foreach (var prefix in new[] { "Today:", "Tomorrow:", "Yesterday:" })
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { text = text[prefix.Length..].TrimStart(); break; }
        return text.Replace("Easy should stay under.", "Treat this as an estimated effort guide.", StringComparison.Ordinal);
    }

    /// <summary>Fresh owner feedback can invalidate an older faster-pace suggestion without changing any plan.</summary>
    public static bool FeedbackBlocksProgression(PrivatePrescription plan, IEnumerable<PersonalFeedback> feedback) =>
        feedback.Where(f => f.SessionType != SessionType.Strength).Any(f => f.Pain || f.Ill || f.Cramps || f.Soreness == LegSoreness.Heavy
            || plan.Sessions.Any(s => MatchesFeedback(s, f) && (AbovePlannedEffort(s, f) || f.Niggle && s.IsTimeTrial)));

    private static bool MatchesFeedback(PrivateSession session, PersonalFeedback feedback) =>
        session.Type != SessionType.Strength && session.Date == feedback.Date
            && (feedback.SessionType is null || session.Type == feedback.SessionType);

    private static bool AbovePlannedEffort(PrivateSession session, PersonalFeedback feedback) =>
        !session.IsTimeTrial && feedback.Effort is >= 1 and <= 10 && feedback.Effort >= session.TargetRpe + EffortMargin;

    /// <summary>
    /// At most one suggestion, and a small one, for the week after the one reviewed. Nothing for a week inside the taper;
    /// a time trial moves paces part-way at most; repeated on-pace work earns a small pace step.
    /// </summary>
    private static CoachChange Decide(PersonalWeekInput input, PersonalVerdict verdict, List<string> ease, TimeTrialResult? timeTrial, bool progress, bool blockQuickerPaces)
    {
        var taperFrom = input.RaceDate.AddDays(-TaperDays);
        var target = input.TargetWeek;
        if (input.Today >= taperFrom || target >= taperFrom) return CoachChange.None;
        if (timeTrial is not null && input.Plan.Paces.SingleOrDefault(p => p.Zone == PaceZone.Tempo) is { } tempo)
        {
            // In a marathon plan tempo gets no quicker than the target needs, as when the runner reviews their speed work.
            var marathon = GoalTraining.IsMarathon(input.RaceKm);
            var which = marathon ? "tempo and interval paces" : "threshold, interval and race paces";
            var gap = PrivateCoachPilotRevisionRules.TempoGap(tempo, [timeTrial.Vdot], marathon ? input.Goal : null);
            var shift = (int)Math.Round(Math.Clamp(gap, -MaxPaceShiftAfterTimeTrial, MaxPaceShiftAfterTimeTrial));
            if (shift != 0 && (shift < 0 || !blockQuickerPaces))
                return new CoachChange(CoachChangeKind.Paces, target, PaceShiftSeconds: shift, Summary: shift > 0
                    ? $"Your time trial says you're fitter: make {which} {shift} s/km quicker from Monday."
                    : $"Your time trial came in slower than the plan's paces: make {which} {-shift} s/km easier from Monday.");
        }

        if (progress && verdict == PersonalVerdict.Progress)
            return new CoachChange(CoachChangeKind.Paces, target, PaceShiftSeconds: ProgressPaceStep,
                Summary: $"The work has been on pace: try {(GoalTraining.IsMarathon(input.RaceKm) ? "tempo and interval paces" : "threshold, interval and race paces")} {ProgressPaceStep} s/km quicker from Monday. Distances stay as written.");

        if (verdict != PersonalVerdict.Ease) return CoachChange.None;
        var future = input.Plan.Sessions.Where(s => s.Date > input.Today && s.Date >= target && s.Date < target.AddDays(7) && s.Date < taperFrom
            && s.Type is not SessionType.Strength and not SessionType.Race && !input.ProtectedDates.Contains(s.Date)).OrderBy(s => s.Date).ToList();
        if (future.Count == 0) return CoachChange.None;
        var strong = ease.Count >= 3 || ease.Any(e => e.StartsWith("Pain", StringComparison.Ordinal));
        if (strong && future.FirstOrDefault(s => PrivatePrescription.IsHard(s) && !IsLong(s.Type)) is { } quality)
            return new CoachChange(CoachChangeKind.EasyInstead, target, SessionId: quality.Id,
                Summary: string.Create(CultureInfo.InvariantCulture, $"Make {quality.Title} on {quality.Date:dddd} an easy run, and keep the rest of next week as planned."));
        return new CoachChange(CoachChangeKind.LighterWeek, target, LightestWeek,
            Summary: "Make next week's easy and long runs 15% shorter. Quality sessions stay, so the build carries on.");
    }

    private static (List<PersonalRun> Runs, DateOnly? MovedTo) Take(PrivateSession session, Dictionary<DateOnly, List<PersonalRun>> byDate, HashSet<DateOnly> plannedDates, DateOnly planStart)
    {
        if (byDate.Remove(session.Date, out var same)) return (same, null);
        var reach = EasyTypes.Contains(session.Type) && !IsLong(session.Type) ? 2 : 1;
        var candidates = Enumerable.Range(1, reach).SelectMany(k => new[] { -k, k }).Select(session.Date.AddDays)
            .Where(day => !plannedDates.Contains(day) && byDate.TryGetValue(day, out var runs)
                && CanMove(day, runs.Sum(r => r.Kilometres), session.DistanceKm, planStart)).ToList();
        if (candidates.Count != 1) return ([], null); // No credible match, or competing nearby runs: remain unknown.
        var movedTo = candidates[0];
        var moved = byDate[movedTo];
        byDate.Remove(movedTo);
        return (moved, movedTo);
    }

    private static bool CanMove(DateOnly day, double km, double plannedKm, DateOnly planStart) =>
        day >= planStart && double.IsFinite(km) && plannedKm > 0 && km >= DoneShare * plannedKm && km <= MaximumMovedDistanceShare * plannedKm;

    private static bool IsLong(SessionType type) => type is SessionType.LongRun or SessionType.LongRunFastFinish or SessionType.LongRunRacePace;

    private const string ShortOfPace = "fell short of its pace.";
    private const string ShortOfPaces = "fell short of their pace.";

    /// <summary>A reason to ease that is about one kind of workout, not about recovery.</summary>
    internal static bool IsQualityMiss(string easeSignal) => easeSignal.EndsWith(ShortOfPace, StringComparison.Ordinal) || easeSignal.EndsWith(ShortOfPaces, StringComparison.Ordinal);

    private static bool SameKind(string a, string b) => a.Split(' ')[0] == b.Split(' ')[0];

    private static double? Mean(IEnumerable<double?> values) => values.Where(v => v is not null).Select(v => v!.Value).DefaultIfEmpty(double.NaN).Average() is var m && !double.IsNaN(m) ? m : null;
    private static double? Mean(IEnumerable<int?> values) => Mean(values.Select(v => (double?)v));

    private static IEnumerable<(double Seconds, double Slowest)> WorkSteps(IReadOnlyList<PrivateStep> steps, int times)
    {
        foreach (var step in steps)
        {
            if (step.Kind == StepKind.Repeat)
            {
                foreach (var inner in WorkSteps(step.Steps, times * step.Times)) yield return inner;
                continue;
            }

            if (step.Kind != StepKind.Run || step.Zone is not (PaceZone.Tempo or PaceZone.Interval or PaceZone.Race)
                || step.DurationSeconds is < MinimumWorkStepSeconds
                || step.FastestSecondsPerKm is not { } fast || step.SlowestSecondsPerKm is not { } slow) continue;
            var seconds = step.DurationSeconds ?? step.DistanceKm!.Value * (fast + slow) / 2;
            yield return (seconds * times, slow);
        }
    }

    /// <summary>
    /// Whether a recording with pauses still says how the work went. It's only read when the answer is clear. It was held when
    /// the rest inside it, jogged or paused, was about what was planned. It fell short when it would have even if every paused
    /// second had been run at pace. Anything between stays unassessed.
    /// </summary>
    private static bool PausesSettled(List<PersonalRun> runs, IReadOnlyList<PrivateStep> steps, double slowest, double held, double wanted)
    {
        var paused = runs.Sum(PausedSeconds);
        if (paused <= 0) return true;
        var work = runs.Select(run => WorkAndRest(run.Samples, slowest)).ToList();
        return held >= WorkShareHeld * wanted ? work.Sum(w => w.Resting) <= RestInside(steps) + ExtraRestShare * wanted
            : work.Sum(w => w.Working) + paused < WorkShareFailed * wanted;
    }

    /// <summary>Seconds a session plans between its first and last work that aren't work themselves.</summary>
    private static double RestInside(IReadOnlyList<PrivateStep> steps)
    {
        double rest = 0, since = 0;
        var started = false;
        foreach (var step in Expanded(steps))
        {
            if (WorkSteps([step], 1).Any()) (rest, since, started) = (rest + since, 0, true);
            else if (started) since += step.DurationSeconds ?? step.DistanceKm * step.SlowestSecondsPerKm ?? 0;
        }

        return rest;
    }

    private static IEnumerable<PrivateStep> Expanded(IReadOnlyList<PrivateStep> steps) => steps.SelectMany(step =>
        step.Kind == StepKind.Repeat ? Enumerable.Repeat(step.Steps, step.Times).SelectMany(Expanded) : [step]);

    /// <summary>The watch was paused between these two samples: time passed and the distance hardly moved. Missing running isn't a pause.</summary>
    internal static bool IsPaused(ActivitySample from, ActivitySample to)
    {
        var (seconds, metres) = ((to.Elapsed - from.Elapsed).TotalSeconds, to.DistanceMetres - from.DistanceMetres);
        return seconds > MaximumPaceSampleGapSeconds && metres >= 0 && WorkoutExecution.IsPause(metres, seconds);
    }

    private static double PausedSeconds(PersonalRun run) =>
        run.Samples.Zip(run.Samples.Skip(1)).Where(p => IsPaused(p.First, p.Second)).Sum(p => (p.Second.Elapsed - p.First.Elapsed).TotalSeconds);

    /// <summary>Share of the moving time with heart rate above the cap, over the runs' samples.</summary>
    public static double? ShareAbove(IEnumerable<PersonalRun> runs, int cap)
    {
        double above = 0, total = 0;
        foreach (var run in runs)
        {
            foreach (var (a, b) in run.Samples.Zip(run.Samples.Skip(1)))
            {
                var step = (b.Elapsed - a.Elapsed).TotalSeconds;
                if (step is <= 0 or > 10 || a.HeartRate is not { } hr) continue;
                total += step;
                if (hr > cap) above += step;
            }
        }

        return total > 0 ? above / total : null;
    }

    /// <summary>Seconds spent at the work pace or faster, on 30-second stretches, with 8 s/km of slack for GPS.</summary>
    public static double SecondsAtOrFaster(IReadOnlyList<ActivitySample> samples, double slowestSecondsPerKm) =>
        ObserveWorkPace(samples, slowestSecondsPerKm).Held;

    private static bool HasCompletePaceTrace(PersonalRun run)
    {
        var samples = run.Samples;
        if (!double.IsFinite(run.Kilometres) || run.Kilometres <= 0 || samples.Count < 2) return false;
        var first = samples[0];
        var last = samples[^1];
        // FIT elapsed time can be rebased to the first record, so check cumulative distance at both ends too.
        if (first.Elapsed.TotalSeconds is < 0 or > MaximumPaceSampleGapSeconds
            || !double.IsFinite(first.DistanceMetres) || first.DistanceMetres is < 0 or > MaximumPaceEndpointMetres
            || !double.IsFinite(last.DistanceMetres)
            || Math.Abs(last.DistanceMetres - run.Kilometres * 1000) > MaximumPaceEndpointMetres) return false;

        for (var i = 1; i < samples.Count; i++)
        {
            var step = (samples[i].Elapsed - samples[i - 1].Elapsed).TotalSeconds;
            if (step <= 0 || step > MaximumPaceSampleGapSeconds && !IsPaused(samples[i - 1], samples[i])
                || !double.IsFinite(samples[i].DistanceMetres)
                || samples[i].DistanceMetres < samples[i - 1].DistanceMetres) return false;
        }

        return true;
    }

    private static (double Held, double Observed) ObserveWorkPace(IReadOnlyList<ActivitySample> samples, double slowestSecondsPerKm)
    {
        ArgumentNullException.ThrowIfNull(samples);
        double held = 0, observed = 0;
        var j = 0;
        for (var i = 0; i < samples.Count - 1; i++)
        {
            if (j < i) j = i;
            while (j < samples.Count - 1 && (samples[j].Elapsed - samples[i].Elapsed).TotalSeconds < PaceWindowSeconds
                && !IsPaused(samples[j], samples[j + 1])) j++; // a pause isn't slow running
            var seconds = (samples[j].Elapsed - samples[i].Elapsed).TotalSeconds;
            var metres = samples[j].DistanceMetres - samples[i].DistanceMetres;
            var step = (samples[i + 1].Elapsed - samples[i].Elapsed).TotalSeconds;
            if (seconds <= 0 || !double.IsFinite(metres) || metres <= 0 || step is <= 0 or > MaximumPaceSampleGapSeconds) continue;

            observed += step;
            if (1000 * seconds / metres <= slowestSecondsPerKm + 8) held += step;
        }

        return (held, observed);
    }

    /// <summary>
    /// Seconds of work, and of everything else between the first and the last of it. Looking only ahead, the last half minute
    /// before a jog seems slow, so a second at pace over the half minute before it is work too.
    /// </summary>
    private static (double Working, double Resting) WorkAndRest(IReadOnlyList<ActivitySample> samples, double slowestSecondsPerKm)
    {
        bool AtPace(int from, int to) => samples[to].DistanceMetres - samples[from].DistanceMetres is > 0 and var metres
            && 1000 * (samples[to].Elapsed - samples[from].Elapsed).TotalSeconds / metres <= slowestSecondsPerKm + 8;
        double working = 0;
        TimeSpan? first = null;
        var last = TimeSpan.Zero;
        var (behind, ahead) = (0, 0);
        for (var i = 0; i < samples.Count - 1; i++)
        {
            if (IsPaused(samples[i], samples[i + 1]))
            {
                behind = i + 1;
                continue;
            }

            while ((samples[i + 1].Elapsed - samples[behind].Elapsed).TotalSeconds > PaceWindowSeconds && behind < i) behind++;
            ahead = Math.Max(ahead, i + 1);
            while (ahead < samples.Count - 1 && (samples[ahead].Elapsed - samples[i].Elapsed).TotalSeconds < PaceWindowSeconds
                && !IsPaused(samples[ahead], samples[ahead + 1])) ahead++;
            if (!AtPace(i, ahead) && !AtPace(behind, i + 1)) continue;
            working += (samples[i + 1].Elapsed - samples[i].Elapsed).TotalSeconds;
            first ??= samples[i].Elapsed;
            last = samples[i + 1].Elapsed;
        }

        return (working, first is { } from ? (last - from).TotalSeconds - working : 0);
    }

    /// <summary>The quickest time over <paramref name="metres"/> inside any of the runs.</summary>
    public static double? BestEffort(IEnumerable<PersonalRun> runs, double metres)
    {
        double? best = null;
        foreach (var run in runs)
        {
            var s = run.Samples;
            var j = 0;
            for (var i = 0; i < s.Count; i++)
            {
                while (j < s.Count && s[j].DistanceMetres - s[i].DistanceMetres < metres) j++;
                if (j >= s.Count) break;
                var t = (s[j].Elapsed - s[i].Elapsed).TotalSeconds;
                if (best is null || t < best) best = t;
            }
        }

        return best;
    }

    /// <summary>
    /// The same rules as everywhere else a trial is read: not when they said they didn't do it, and never an easy run that
    /// happened to be that day.
    /// </summary>
    private static bool WasTheTrial(PersonalWeekInput input, DateOnly planned, DateOnly? movedTo, double secondsPerKm)
    {
        var day = movedTo ?? planned;
        if (input.TrainingOnlyDays.Contains(day) || input.Feedback.Any(f => f.NotAsPlanned && f.SessionType != SessionType.Strength && (f.Date == planned || f.Date == day))) return false;
        var paces = input.Plan.Paces;
        return (movedTo is null ? paces.FirstOrDefault(p => p.Zone == PaceZone.Easy)?.FastestSecondsPerKm
            : paces.FirstOrDefault(p => p.Zone == PaceZone.Tempo)?.SlowestSecondsPerKm) is not { } slowest || secondsPerKm < slowest;
    }

    /// <summary>The time over a trial's distance, allowing for a watch that reads a few metres short.</summary>
    private static double? TrialSeconds(IReadOnlyList<PersonalRun> runs, double metres) => BestEffort(runs, metres)
        ?? (BestEffort(runs, metres * PlannedTimeTrial.WholeDistanceShare) is { } seconds ? seconds / PlannedTimeTrial.WholeDistanceShare : null);

    /// <summary>Median pace (s/km) of steady kilometres held within 10 bpm under the easy cap: lower means fitter.</summary>
    public static double? PaceAtCap(IEnumerable<PersonalRun> runs, int cap)
    {
        var paces = new List<double>();
        foreach (var run in runs)
        {
            var s = run.Samples;
            var i = 0;
            while (i < s.Count)
            {
                if (s[i].DistanceMetres < 1500) { i++; continue; }
                var j = i;
                while (j < s.Count && s[j].DistanceMetres - s[i].DistanceMetres < 1000) j++;
                if (j >= s.Count) break;
                var hrs = s.Skip(i).Take(j - i).Where(x => x.HeartRate is not null).Select(x => x.HeartRate!.Value).ToList();
                if (hrs.Count > 0 && hrs.Average() >= cap - 10 && hrs.Average() <= cap && hrs.Max() - hrs.Min() <= 15)
                    paces.Add((s[j].Elapsed - s[i].Elapsed).TotalSeconds);
                i = j;
            }
        }

        if (paces.Count == 0) return null;
        paces.Sort();
        return paces[paces.Count / 2];
    }

    internal static string Clock(double secondsPerKm)
    {
        var total = (int)Math.Round(secondsPerKm);
        return string.Create(CultureInfo.InvariantCulture, $"{total / 60}:{total % 60:00}");
    }
}

/// <summary>Jack Daniels' VDOT: fitness from a race effort, and the pace at a share of it.</summary>
public static class Daniels
{
    public static double Vdot(double metres, double seconds)
    {
        var minutes = seconds / 60;
        var velocity = metres / minutes;
        var vo2 = -4.60 + (0.182258 * velocity) + (0.000104 * velocity * velocity);
        var share = 0.8 + (0.1894393 * Math.Exp(-0.012778 * minutes)) + (0.2989558 * Math.Exp(-0.1932605 * minutes));
        return vo2 / share;
    }

    /// <summary>Seconds per kilometre at <paramref name="intensity"/> of VDOT (threshold is about 0.87).</summary>
    public static double SecondsPerKm(double vdot, double intensity)
    {
        var vo2 = vdot * intensity;
        var velocity = (-0.182258 + Math.Sqrt((0.182258 * 0.182258) + (4 * 0.000104 * (vo2 + 4.60)))) / (2 * 0.000104);
        return 60000 / velocity;
    }

    /// <summary>The time this VDOT predicts over <paramref name="metres"/>, in seconds.</summary>
    public static double RaceSeconds(double vdot, double metres)
    {
        double low = 300, high = 8 * 3600;
        for (var i = 0; i < 60; i++)
        {
            var mid = (low + high) / 2;
            if (Vdot(metres, mid) > vdot) low = mid;
            else high = mid;
        }

        return (low + high) / 2;
    }
}
