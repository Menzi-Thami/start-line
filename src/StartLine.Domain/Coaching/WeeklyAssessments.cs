using System.Globalization;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <summary>What one fuelled run recorded. Every value is optional: missing is unknown, never zero.</summary>
/// <param name="CarbsFromFoodGrams">Gels, chews and food.</param>
/// <param name="CarbsFromDrinkGrams">Carbohydrate inside drinks, counted once here and never again from the fluid.</param>
/// <param name="FluidMillilitres">All fluid drunk, plain and carbohydrate drinks together.</param>
/// <param name="SodiumMilligramsPerLitre">Concentration of the fluid drunk, when that is how the product is labelled.</param>
/// <param name="SodiumMilligrams">Total sodium from capsules or food, added to what the fluid held.</param>
/// <param name="GutComfortable">False when the runner reports stomach trouble.</param>
public sealed record FuelLog(DateOnly Date, double DurationMinutes, double? CarbsFromFoodGrams, double? CarbsFromDrinkGrams,
    double? FluidMillilitres, double? SodiumMilligramsPerLitre, double? SodiumMilligrams, bool? GutComfortable, bool? Cramps, bool? Hot);

/// <summary>Observed hourly intake for one run. Null where the runner didn't say.</summary>
public sealed record FuelIntake(DateOnly Date, double Hours, double? CarbsPerHour, double? FluidPerHour, double? SodiumPerHour, bool? Tolerated)
{
    public static FuelIntake Observe(FuelLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (!double.IsFinite(log.DurationMinutes) || log.DurationMinutes <= 0)
            throw new Common.DomainException("A fuel log needs the run's duration.");
        var hours = log.DurationMinutes / 60;
        static bool Known(double? value) => value is { } v && double.IsFinite(v) && v >= 0;
        double? carbs = Known(log.CarbsFromFoodGrams) || Known(log.CarbsFromDrinkGrams)
            ? ((Known(log.CarbsFromFoodGrams) ? log.CarbsFromFoodGrams!.Value : 0) + (Known(log.CarbsFromDrinkGrams) ? log.CarbsFromDrinkGrams!.Value : 0)) / hours
            : null;
        double? fluid = Known(log.FluidMillilitres) ? log.FluidMillilitres!.Value / hours : null;
        double? sodiumFromFluid = Known(log.FluidMillilitres) && Known(log.SodiumMilligramsPerLitre)
            ? log.FluidMillilitres!.Value / 1000 * log.SodiumMilligramsPerLitre!.Value : null;
        double? sodium = sodiumFromFluid is null && !Known(log.SodiumMilligrams) ? null
            : ((sodiumFromFluid ?? 0) + (Known(log.SodiumMilligrams) ? log.SodiumMilligrams!.Value : 0)) / hours;
        bool? tolerated = log.GutComfortable is null ? null : log.GutComfortable == true && log.Cramps != true;
        return new FuelIntake(log.Date, Math.Round(hours, 2), Round(carbs), Round(fluid), Round(sodium), tolerated);
    }

    private static double? Round(double? value) => value is { } v ? Math.Round(v) : null;
}

public enum RecoveryState { Unknown, Good, Strained, Stop }

public enum SpeedStatus { Unknown, Struggling, Holding, Improving }

public enum EnduranceStatus { Unknown, Building, Durable, Fading }

public sealed record SpeedRead(SpeedStatus Status, int QualitySessions, int OnPace, int ShortOfPace, TimeTrialResult? Benchmark, string Summary);

/// <param name="RecentWeeklyKm">Average of the completed weeks inside the review window (recorded running, not plan).</param>
/// <param name="LongestRecentKm">Longest recorded run in the last 30 days.</param>
/// <param name="HistoricalLongestKm">Longest run from older history. Shown, never used as the current baseline.</param>
/// <param name="Decoupling">Pace-to-heart-rate drift between the halves of the longest steady run, when the trace allows it.</param>
public sealed record EnduranceRead(EnduranceStatus Status, double? RecentWeeklyKm, double? LongestRecentKm, double? HistoricalLongestKm,
    double? Decoupling, string Summary);

public sealed record RecoveryRead(RecoveryState Status, int Observations, double? RestingHeartRateChange, int HrvOffNights, double? SleepHours,
    double? LoadRatio, IReadOnlyList<string> Reasons);

public sealed record StrengthRead(int LowerBodySessions, IReadOnlyList<Guid> ClashingLowerBody, string Summary);

public sealed record FuelRead(FuelIntake? LatestTolerated, int Logs, string Summary);

/// <summary>The five reads a coach takes before changing next week.</summary>
public sealed record WeeklyAssessment(SpeedRead Speed, EnduranceRead Endurance, RecoveryRead Recovery, FuelRead Fuel, StrengthRead Strength)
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
    public IReadOnlyList<FuelLog> Fuel { get; init; } = [];

    /// <summary>Longest run of an earlier training cycle, kept apart from recent load.</summary>
    public double? HistoricalLongestKm { get; init; }

    public int MaxHeartRate { get; init; } = 190;

    public PrivateSession Race => Plan.Sessions.Single(s => s.Type == SessionType.Race);
}

/// <summary>Pure reads of speed, endurance, recovery, fuel and strength. No clock and no I/O.</summary>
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
        return new WeeklyAssessment(Speed(reviews), Endurance(evidence, runs), Recovery(evidence, reviews, recovery), Fuel(evidence), Strength(evidence))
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

    private static SpeedRead Speed(List<PersonalWeekReview> reviews)
    {
        var quality = reviews.Take(3).SelectMany(r => r.Sessions).Where(s => s.WorkMinutesPlanned is > 0 && s.WorkMinutesAtPace is not null).ToList();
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
        var longRun = runs.Where(r => r.Date >= evidence.ForWeek.AddDays(-LongestWindowDays)).OrderByDescending(r => r.Kilometres).FirstOrDefault();
        var decoupling = longRun is null ? null : Decoupling(longRun);
        var status = decoupling > DecouplingFading ? EnduranceStatus.Fading
            : decoupling is not null && longest >= 0.35 * recent ? EnduranceStatus.Durable
            : EnduranceStatus.Building;
        var history = evidence.HistoricalLongestKm is { } h && h > longest
            ? string.Create(CultureInfo.InvariantCulture, $" Your longest run from earlier history ({h:0.#} km) isn't used as the current starting point.") : "";
        var drift = decoupling is { } d
            ? string.Create(CultureInfo.InvariantCulture, $" Pace-to-heart-rate drift on that run: {d:0.0%}.") : " Heart-rate drift couldn't be measured from that run.";
        return new EnduranceRead(status, recent, Math.Round(longest, 1), evidence.HistoricalLongestKm, decoupling is null ? null : Math.Round(decoupling.Value, 3),
            string.Create(CultureInfo.InvariantCulture, $"Recent running about {recent:0.#} km a week; longest run in 30 days {longest:0.#} km.") + drift + history);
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
            reasons.AddRange(latest.EaseSignals);
        var harder = evidence.Feedback.Count(f => f.Date >= evidence.ForWeek.AddDays(-7) && f.Effort is { } e
            && evidence.Plan.Sessions.FirstOrDefault(s => s.Date == f.Date && s.Type != SessionType.Strength) is { } s && e >= s.TargetRpe + PersonalCoach.EffortMargin);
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

    private static FuelRead Fuel(WeeklyEvidence evidence)
    {
        var intakes = evidence.Fuel.Where(f => f.Date < evidence.ForWeek && f.DurationMinutes > 0).OrderByDescending(f => f.Date).Select(FuelIntake.Observe).ToList();
        var tolerated = intakes.FirstOrDefault(i => i.Tolerated == true && i.CarbsPerHour is not null);
        var summary = intakes.Count == 0 ? "No fuelling logged yet. Log what you take on long runs to build a tested race-day plan."
            : tolerated is null ? "Your logged fuelling hasn't yet had a comfortable run to build on."
            : string.Create(CultureInfo.InvariantCulture, $"Tolerated {tolerated.CarbsPerHour:0} g carbohydrate an hour on {tolerated.Date:d MMM}.");
        return new FuelRead(tolerated, intakes.Count, summary);
    }

    private static StrengthRead Strength(WeeklyEvidence evidence)
    {
        var week = evidence.Plan.Sessions.Where(s => s.Date >= evidence.ForWeek && s.Date < evidence.ForWeek.AddDays(7)).ToList();
        var lower = week.Where(s => s.Type == SessionType.Strength && s.Gym == GymClass.Lower).ToList();
        var key = week.Where(s => s.Type != SessionType.Strength && (PrivatePrescription.IsHard(s) || IsLong(s.Type))).Select(s => s.Date).ToHashSet();
        var clashing = lower.Where(g => key.Contains(g.Date.AddDays(1)) || key.Contains(g.Date)).Select(g => g.Id).ToList();
        var summary = lower.Count == 0 ? "No lower-body gym next week."
            : clashing.Count == 0 ? $"{lower.Count} lower-body gym session(s) next week, away from key runs."
            : $"{clashing.Count} lower-body gym session(s) fall on or the day before a key run.";
        return new StrengthRead(lower.Count, clashing, summary);
    }

    public static bool IsLong(SessionType type) => type is SessionType.LongRun or SessionType.LongRunFastFinish or SessionType.LongRunRacePace;
}
