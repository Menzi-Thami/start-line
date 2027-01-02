using System.Globalization;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

public enum RecoveryState { Unknown, Good, Strained, Stop }

public enum SpeedStatus { Unknown, Struggling, Holding, Improving }

public enum EnduranceStatus { Unknown, Building, Durable, Fading }

public sealed record SpeedRead(SpeedStatus Status, int QualitySessions, int OnPace, int ShortOfPace, TimeTrialResult? Benchmark, string Summary);

/// <param name="RecentWeeklyKm">Average of the completed weeks inside the review window (recorded running, not plan).</param>
/// <param name="LongestRecentKm">Longest recorded run in the last 30 days.</param>
/// <param name="HistoricalLongestKm">Longest run from older history. Shown, never used as the current baseline.</param>
/// <param name="Decoupling">Pace-to-heart-rate drift between the halves of the longest easy long run, when the trace allows it.</param>
public sealed record EnduranceRead(EnduranceStatus Status, double? RecentWeeklyKm, double? LongestRecentKm, double? HistoricalLongestKm,
    double? Decoupling, string Summary);

public sealed record RecoveryRead(RecoveryState Status, int Observations, double? RestingHeartRateChange, int HrvOffNights, double? SleepHours,
    double? LoadRatio, IReadOnlyList<string> Reasons);

/// <summary>The three reads a coach takes before changing next week: speed, endurance and recovery.</summary>
public sealed record WeeklyAssessment(SpeedRead Speed, EnduranceRead Endurance, RecoveryRead Recovery)
{
    public IReadOnlyList<string> Coverage { get; init; } = [];
}

/// <summary>
/// Everything one weekly proposal may use, for one runner and their active private plan. Reviews must belong to this
/// plan. Runs and recovery come from the runner's own watch: never Strava. Missing data stays missing.
/// </summary>
public sealed record WeeklyEvidence(
    DateOnly Today,
    DateOnly ForWeek,
    PrivatePrescription Plan,
    IReadOnlyList<PersonalWeekReview> Reviews,
    IReadOnlyList<PersonalRun> Runs,
    IReadOnlyList<PersonalRecovery> Recovery,
    IReadOnlyList<PersonalFeedback> Feedback,
    IReadOnlySet<DateOnly> ProtectedDates,
    int GoalSeconds)
{
    public bool PlannedCutback { get; init; }

    /// <summary>Next week is lighter on purpose, or has another race in it or just behind it. The plan was written around that, so nothing is added.</summary>
    public bool AsWritten => PlannedCutback || HasEvent(ForWeek) || HasEvent(ForWeek.AddDays(-7));

    /// <summary>Another race on the way in the week from this Monday.</summary>
    public bool HasEvent(DateOnly monday) => Plan.Sessions.Concat(Written).Any(s => s.Event == true && s.Date >= monday && s.Date < monday.AddDays(7));

    /// <summary>Longest run of an earlier training cycle, kept apart from recent load.</summary>
    public double? HistoricalLongestKm { get; init; }

    public int MaxHeartRate { get; init; } = 190;

    /// <summary>Gym the runner moved or finished, and runs they moved.</summary>
    public GymFacts Gym { get; init; } = GymFacts.None;

    /// <summary>What was planned before <see cref="ForWeek"/>, each day from the plan of that day. Null when there was only this plan.</summary>
    public IReadOnlyList<PrivateSession>? PastSessions { get; init; }

    /// <summary>The sessions to compare finished training with.</summary>
    public IReadOnlyList<PrivateSession> Written => PastSessions ?? Plan.Sessions;

    public PrivateSession Race => Plan.Sessions.Single(s => s.Type == SessionType.Race);
}

/// <summary>Pure reads of speed, endurance and recovery. No clock and no I/O.</summary>
public static class WeeklyAssessments
{
    public const int MinimumRecoveryObservations = 5;
    public const double DecouplingFading = 0.05;
    public const int MinimumDecouplingMinutes = 60;
    public const int LongestWindowDays = 30;

    public static WeeklyAssessment Assess(WeeklyEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        var reviews = evidence.Reviews.OrderByDescending(r => r.WeekStart).Take(6).ToList();
        var coverage = new List<string>();
        if (reviews.Count == 0) coverage.Add("No completed weekly review for this plan yet.");
        var windowStart = evidence.ForWeek.AddDays(-28);
        var runs = Deduplicate(evidence.Runs.Where(r => r.Date >= windowStart && r.Date < evidence.ForWeek));
        if (runs.Count == 0) coverage.Add("No watch runs were available for the last four weeks.");
        var recovery = evidence.Recovery.Where(r => r.Date >= windowStart && r.Date < evidence.ForWeek).ToList();
        if (recovery.Count < MinimumRecoveryObservations) coverage.Add("Too few sleep, HRV or resting heart rate readings to compare with your usual.");
        return new WeeklyAssessment(Speed(reviews, evidence), Endurance(evidence, runs), Recovery(evidence, reviews, recovery))
        {
            Coverage = coverage,
        };
    }

    /// <summary>One recording per date and distance: a retry or a second device must not count twice.</summary>
    public static List<PersonalRun> Deduplicate(IEnumerable<PersonalRun> runs) =>
        [.. runs.Where(r => double.IsFinite(r.Kilometres) && r.Kilometres > 0)
            .GroupBy(r => (r.Date, Km: Math.Round(r.Kilometres, 1)))
            .Select(g => g.OrderByDescending(r => r.Samples.Count).First())
            .OrderBy(r => r.Date)];

    private static SpeedRead Speed(List<PersonalWeekReview> reviews, WeeklyEvidence evidence)
    {
        // Another race on the way is a result, not a quality session that was held or missed.
        var races = evidence.Written.Where(s => s.Event == true).Select(s => s.Id).ToHashSet();
        var quality = reviews.Take(3).SelectMany(r => r.Sessions).Where(s => s.WorkMinutesPlanned is > 0 && s.WorkMinutesAtPace is not null && !races.Contains(s.SessionId)).ToList();
        var onPace = quality.Count(s => s.WorkMinutesAtPace >= PersonalCoach.WorkShareHeld * s.WorkMinutesPlanned);
        var short_ = quality.Count(s => s.WorkMinutesAtPace < PersonalCoach.WorkShareFailed * s.WorkMinutesPlanned);
        var benchmark = reviews.Select(r => r.TimeTrial).FirstOrDefault(t => t is not null);
        var repped = quality.Where(s => s.Reps is not null).Select(s => s.Reps!).ToList();
        var faded = repped.Count(r => !r.Repeatable);
        var status = quality.Count == 0 ? SpeedStatus.Unknown
            : short_ > 0 ? SpeedStatus.Struggling
            : faded > 0 ? SpeedStatus.Holding
            : onPace >= 2 && reviews.Take(2).Count(r => r.Sessions.Any(s => s.WorkMinutesPlanned is > 0 && s.WorkMinutesAtPace >= PersonalCoach.WorkShareHeld * s.WorkMinutesPlanned)) >= 2
                ? SpeedStatus.Improving
                : SpeedStatus.Holding;
        var summary = status switch
        {
            SpeedStatus.Unknown => "No measured quality work to judge pace yet.",
            SpeedStatus.Struggling => $"{short_} of {quality.Count} recent quality sessions fell short of their work pace.",
            SpeedStatus.Improving => $"Work pace held in {onPace} of {quality.Count} quality sessions across two weeks.",
            _ => $"Work pace held in {onPace} of {quality.Count} recent quality sessions.",
        };
        if (repped.FirstOrDefault(r => !r.Repeatable) is { } uneven)
            summary += string.Create(CultureInfo.InvariantCulture,
                $" Reps weren't even yet: {uneven.Found} of {uneven.Planned} found{(uneven.FadeSeconds is { } fade ? $", the last {fade:0} s/km slower than the first" : "")}.");
        return new SpeedRead(status, quality.Count, onPace, short_, benchmark, summary);
    }

    private static EnduranceRead Endurance(WeeklyEvidence evidence, List<PersonalRun> runs)
    {
        if (runs.Count == 0)
            return new EnduranceRead(EnduranceStatus.Unknown, null, null, evidence.HistoricalLongestKm, null,
                "No recent recorded runs, so endurance is unknown.");
        var weeks = Enumerable.Range(1, 4).Select(k => evidence.ForWeek.AddDays(-7 * k))
            .Select(monday => runs.Where(r => r.Date >= monday && r.Date < monday.AddDays(7)).Sum(r => r.Kilometres)).ToList();
        var recent = Math.Round(weeks.Where(km => km > 0).DefaultIfEmpty(0).Average(), 1);
        var longest = runs.Where(r => r.Date >= evidence.ForWeek.AddDays(-LongestWindowDays)).Select(r => r.Kilometres).DefaultIfEmpty(0).Max();
        var durability = WatchDurability.Read(evidence);
        var decoupling = durability.Decoupling;
        var history = evidence.HistoricalLongestKm is { } h && h > longest
            ? string.Create(CultureInfo.InvariantCulture, $" Your longest run from earlier history ({h:0.#} km) isn't used as the current starting point.") : "";
        var drift = decoupling is { } d
            ? string.Create(CultureInfo.InvariantCulture, $" Pace-to-heart-rate drift on your longest easy one: {d:0.0%}.") : " Heart-rate drift couldn't be measured on an easy long run.";
        return new EnduranceRead(durability.Status, recent, Math.Round(longest, 1), evidence.HistoricalLongestKm, decoupling is null ? null : Math.Round(decoupling.Value, 3),
            string.Create(CultureInfo.InvariantCulture, $"Recent running about {recent:0.#} km a week; longest run in 30 days {longest:0.#} km.") + drift + " " + durability.Summary + history);
    }

    /// <summary>
    /// Aerobic decoupling: how much the speed per heartbeat fell from the first half of the steady running to the second.
    /// Measured on sample pairs, never from averages over the whole run, and only on a complete trace of an hour or more.
    /// </summary>
    public static double? Decoupling(PersonalRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var samples = run.Samples;
        if (samples.Count < 2 || (samples[^1].Elapsed - samples[0].Elapsed).TotalMinutes < MinimumDecouplingMinutes) return null;
        var middle = samples[0].Elapsed + ((samples[^1].Elapsed - samples[0].Elapsed) / 2);
        double[] metres = [0, 0], seconds = [0, 0], beats = [0, 0];
        foreach (var (a, b) in samples.Zip(samples.Skip(1)))
        {
            var dt = (b.Elapsed - a.Elapsed).TotalSeconds;
            var dm = b.DistanceMetres - a.DistanceMetres;
            // Stops and gaps aren't steady running.
            if (dt is <= 0 or > PersonalCoach.MaximumPaceSampleGapSeconds || !double.IsFinite(dm) || dm <= 0 || dm / dt < 1.5 || a.HeartRate is not (>= 60 and var hr))
                continue;
            var half = a.Elapsed < middle ? 0 : 1;
            metres[half] += dm;
            seconds[half] += dt;
            beats[half] += hr * dt;
        }

        if (seconds[0] < 900 || seconds[1] < 900) return null;
        var first = metres[0] / beats[0];
        var second = metres[1] / beats[1];
        return (first - second) / first;
    }

    private static RecoveryRead Recovery(WeeklyEvidence evidence, List<PersonalWeekReview> reviews, List<PersonalRecovery> recovery)
    {
        var reasons = new List<string>();
        static string Days(IEnumerable<DateOnly> days) => string.Join(", ", days.Distinct().Order().Select(d => d.ToString("ddd d MMM", CultureInfo.InvariantCulture)));
        var pain = evidence.Feedback.Where(f => f.Pain && f.Date >= evidence.ForWeek.AddDays(-14)).Select(f => f.Date).ToList();
        var ill = evidence.Feedback.Where(f => f.Ill && f.Date >= evidence.ForWeek.AddDays(-7)).Select(f => f.Date).ToList();
        if (pain.Count > 0) reasons.Add($"Pain that changed your running on {Days(pain)}.");
        if (ill.Count > 0) reasons.Add($"You were ill on {Days(ill)}: no quality or extra distance until you're well.");
        if (pain.Count > 0 || ill.Count > 0)
            return new RecoveryRead(RecoveryState.Stop, recovery.Count, null, 0, null, null, reasons);

        var lastWeek = evidence.Feedback.Where(f => f.Date >= evidence.ForWeek.AddDays(-7)).ToList();
        var heavy = lastWeek.Where(f => f.Soreness == LegSoreness.Heavy).Select(f => f.Date).ToList();
        var mild = lastWeek.Count(f => f.Soreness == LegSoreness.Mild);
        if (heavy.Count > 0) reasons.Add($"Heavy leg soreness on {Days(heavy)}.");
        else if (mild >= 2) reasons.Add($"Leg soreness after {mild} runs last week.");
        var cramps = lastWeek.Where(f => f.Cramps).Select(f => f.Date).ToList();

        var latest = reviews.FirstOrDefault();
        var signals = latest?.Signals;
        if (latest is { Verdict: PersonalVerdict.Ease })
        {
            // Work that keeps falling short in one kind of session is that session's problem. In both kinds, it's tiredness.
            var (threshold, speed) = PrivateWeekFocus.Misses(evidence);
            reasons.AddRange(latest.EaseSignals.Where(r => threshold == speed || !PersonalCoach.IsQualityMiss(r)));
        }

        var harder = evidence.Feedback.Count(f => f.Date >= evidence.ForWeek.AddDays(-7) && f.Effort is { } e
            && evidence.Written.FirstOrDefault(s => s.Date == f.Date && s.Type != SessionType.Strength) is { } s && e >= s.TargetRpe + PersonalCoach.EffortMargin);
        if (harder >= PersonalCoach.HarderDays) reasons.Add($"{harder} runs last week felt harder than planned.");
        if (recovery.Count < MinimumRecoveryObservations && signals is null)
            return new RecoveryRead(RecoveryState.Unknown, recovery.Count, null, 0, null, null, reasons);
        var strained = reasons.Count > 0 || signals is { LoadRatio: > PersonalCoach.LoadJump }
            || signals is { RestingHeartRateChange: >= PersonalCoach.RestingHeartRateUp } || signals is { HrvOffNights: >= PersonalCoach.HrvOffNights }
            || signals is { SleepHours: < PersonalCoach.ShortSleepHours };
        var status = strained ? RecoveryState.Strained : recovery.Count < MinimumRecoveryObservations ? RecoveryState.Unknown : RecoveryState.Good;
        // Cramps are recorded, not diagnosed: they hold progression of the long run but say nothing about salt.
        if (cramps.Count > 0)
        {
            reasons.Add($"Cramps on {Days(cramps)}. Pace, heat and fatigue can all cause them; the coach doesn't treat them as a salt problem.");
            if (status == RecoveryState.Good) status = RecoveryState.Strained;
        }
        return new RecoveryRead(status, recovery.Count, signals?.RestingHeartRateChange, signals?.HrvOffNights ?? 0, signals?.SleepHours, signals?.LoadRatio, reasons);
    }

    public static bool IsLong(SessionType type) => type is SessionType.LongRun or SessionType.LongRunFastFinish or SessionType.LongRunRacePace;
}

public enum TrainingLimiter { Unclear, Recovery, Endurance, Threshold, Speed, Mixed }

public enum PrivatePhase { Build, Recovery, Taper, Race }

/// <summary>Only compare measured work against the workout written for that day.</summary>
public static class PrivateWeekFocus
{
    public static TrainingLimiter Limiter(WeeklyEvidence evidence, WeeklyAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        if (assessment.Recovery.Status is RecoveryState.Stop or RecoveryState.Strained) return TrainingLimiter.Recovery;
        var (threshold, speed) = Misses(evidence);
        var fading = assessment.Endurance.Status == EnduranceStatus.Fading;
        if ((threshold && speed) || (fading && (threshold || speed))) return TrainingLimiter.Mixed;
        if (fading) return TrainingLimiter.Endurance;
        if (threshold) return TrainingLimiter.Threshold;
        return speed ? TrainingLimiter.Speed : TrainingLimiter.Unclear;
    }

    /// <summary>Whether tempo and interval work each fell short in two of the last three weeks.</summary>
    internal static (bool Threshold, bool Speed) Misses(WeeklyEvidence evidence)
    {
        var misses = (from review in evidence.Reviews
                      where review.WeekStart >= evidence.ForWeek.AddDays(-21) && review.WeekStart < evidence.ForWeek
                      from outcome in review.Sessions
                      where outcome.WorkMinutesPlanned > 0 && outcome.WorkMinutesAtPace < PersonalCoach.WorkShareFailed * outcome.WorkMinutesPlanned
                      join session in evidence.Written on outcome.SessionId equals session.Id
                      where !session.IsTimeTrial && session.Event != true && session.Date == outcome.Date && session.Date >= review.WeekStart && session.Date < review.TargetWeek
                      select (Threshold: IsThreshold(session.Type), Speed: session.Type == SessionType.Intervals, review.WeekStart)).Distinct().ToList();
        return (misses.Count(m => m.Threshold) >= 2, misses.Count(m => m.Speed) >= 2);
    }

    /// <summary>Tempo running in one piece or in reps: the same ability, so a miss in either counts as the same miss.</summary>
    internal static bool IsThreshold(SessionType type) => type is SessionType.Tempo or SessionType.CruiseIntervals;

    public static PrivatePhase Phase(WeeklyEvidence evidence, WeeklyAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        var days = evidence.Race.Date.DayNumber - evidence.ForWeek.DayNumber;
        if (days < 7) return PrivatePhase.Race;
        if (days < WeeklyProposalRules.TaperDays) return PrivatePhase.Taper;
        if (evidence.PlannedCutback || assessment.Recovery.Status is RecoveryState.Strained or RecoveryState.Stop)
            return PrivatePhase.Recovery;
        if (TrainingBlock.LighterWeekDue(evidence)) return PrivatePhase.Recovery;
        // Three successive increases in actual completed distance earn a consolidation week.
        var weeks = Enumerable.Range(1, 3).Select(i => evidence.Reviews.Where(r => r.WeekStart == evidence.ForWeek.AddDays(-7 * i)).ToList()).ToList();
        return weeks.All(w => w.Count == 1 && w[0].Verdict == PersonalVerdict.Progress && w[0].Signals.DoneKm > 0)
            && weeks[0][0].Signals.DoneKm > weeks[1][0].Signals.DoneKm && weeks[1][0].Signals.DoneKm > weeks[2][0].Signals.DoneKm
            ? PrivatePhase.Recovery : PrivatePhase.Build;
    }

    public static bool NearLegDay(WeeklyEvidence evidence, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        bool InTheLegs(DateOnly day) => date.DayNumber - day.DayNumber is >= 0 and <= GymAdaptation.DaysInTheLegs;
        // Done counts as it felt. Without an effort, as it was written. Still to do counts from the day it's really on.
        return evidence.Plan.Sessions.Any(s => s.Gym == GymClass.Lower && (evidence.Gym.Completions.SingleOrDefault(c => c.SessionId == s.Id) is { } done
                ? InTheLegs(done.Date) && (done.Effort is { } effort ? effort >= GymAdaptation.HardEffort : GymAdaptation.IsHardLegDay(s))
                : GymAdaptation.IsHardLegDay(s) && evidence.Gym.DayOf(s) >= evidence.Today && InTheLegs(evidence.Gym.DayOf(s))))
            || evidence.Feedback.Any(f => f.SessionType == SessionType.Strength && !f.NotAsPlanned && f.Effort >= GymAdaptation.HardEffort
                && InTheLegs(f.Date) && evidence.Written.Any(s => s.Date == f.Date && s.Gym == GymClass.Lower));
    }

    public static bool Conflict(WeeklyEvidence evidence, PrivateSession session)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(session);
        return GymAdaptation.IsDemanding(session) && NearLegDay(evidence, evidence.Gym.DayOf(session));
    }
}
