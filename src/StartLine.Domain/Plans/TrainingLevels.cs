using System.Globalization;
using StartLine.Domain.Coaching;

namespace StartLine.Domain.Plans;

/// <summary>A level the app suggests, and why in the runner's own numbers. The runner decides; nothing is chosen for them.</summary>
public sealed record LevelSuggestion(TrainingLevel Level, string Reason);

/// <summary>
/// What a plan really asks for at its biggest: the longest of each kind of run in it, so a runner can compare levels in the
/// distances they would run. Null when the plan has no run of that kind.
/// </summary>
/// <param name="HardDays">The most hard days in a week, a long run with goal pace in it included.</param>
public sealed record PlanEffort(
    double BiggestWeekKm, double LongestRunKm, int HardDays, double? EverydayKm, double? RecoveryKm, double? TempoKm, double? IntervalsKm)
{
    /// <param name="from">Only the weeks from this Monday on. Null: the whole plan.</param>
    public static PlanEffort Of(TrainingPlan plan, DateOnly? from = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var weeks = plan.Weeks.Where(w => w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak && !(w.StartDate < from)).ToList();
        var runs = weeks.SelectMany(w => w.Sessions).ToList();
        double? Longest(Func<SessionType, bool> kind) => runs.Where(s => kind(s.Type)).Max(s => (double?)s.DistanceKm);
        return new(
            weeks.Select(w => w.PlannedKm).DefaultIfEmpty().Max(),
            Longest(WeeklyAssessments.IsLong) ?? 0,
            weeks.Select(w => w.Sessions.Count(s => ExpectedEffort.IsHard(s.Type) || s.Type is SessionType.LongRunFastFinish or SessionType.LongRunRacePace)).DefaultIfEmpty().Max(),
            Longest(t => t is SessionType.Easy or SessionType.EasyWithStrides),
            Longest(t => t == SessionType.Recovery),
            Longest(t => t is SessionType.Tempo or SessionType.CruiseIntervals or SessionType.ProgressionRun or SessionType.RacePace),
            Longest(t => t is SessionType.Intervals or SessionType.Fartlek or SessionType.Hills));
    }
}

public static partial class TrainingPlanGenerator
{
    // How much of a level's biggest week, and of its longest run, a runner should already have before it's suggested.
    private const double HardFromShareOfWeek = 0.7;
    private const double HardFromShareOfLongRun = 0.5;
    private const double MediumFromShareOfWeek = 0.5;
    private const int HardFromRuns = 5;

    // Someone who runs this far on most days has the base for Hard, however short their long runs are: those grow on their own.
    private const double DailyRunnerKm = 10;

    // Until a longest run is known, the first long run the plan would give them stands in for it.
    private const double LongRunOverAverage = 1.5;

    /// <summary>
    /// The level that fits what the runner does now. Null when they haven't said how far they run, unless they're new.
    /// </summary>
    /// <param name="p">The plan's answers; <see cref="PlanParameters.CurrentWeeklyKm"/> is what they run in a normal week.</param>
    /// <param name="longestRunKm">Their longest recent run, when it's known.</param>
    public static LevelSuggestion? SuggestLevel(PlanParameters p, double? longestRunKm = null)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (p.CurrentWeeklyKm is not ({ } weekKm and > 0))
        {
            return p.Experience == Experience.New ? new(TrainingLevel.Easy, "You’re new to this, so a gentle start suits you best.") : null;
        }

        var profile = PlanProfile.For(p.RaceDistance);
        double PeakAt(TrainingLevel level) => LevelPeakKm(profile, p.RunsPerWeek, p.Experience, level);
        var week = $"about {weekKm.ToString("0", CultureInfo.InvariantCulture)} km a week";
        var averageKm = weekKm / p.RunsPerWeek;
        if (p.Experience != Experience.New)
        {
            if (p.RunsPerWeek >= DailyRunDays && averageKm >= DailyRunnerKm)
            {
                return new(TrainingLevel.Hard, $"You already run about {averageKm.ToString("0", CultureInfo.InvariantCulture)} km on most days, so you have the base for it.");
            }

            var hasTheWeek = weekKm >= PeakAt(TrainingLevel.Hard) * HardFromShareOfWeek;
            var hasTheLongRun = (longestRunKm ?? averageKm * LongRunOverAverage) >= LongestRunKm(profile, p.RaceDistance.Kilometres, TrainingLevel.Hard) * HardFromShareOfLongRun;
            if (hasTheWeek && hasTheLongRun && p.RunsPerWeek >= HardFromRuns)
            {
                return new(TrainingLevel.Hard, $"You already run {week}, so you have the base for it.");
            }

            if (hasTheWeek && !hasTheLongRun)
            {
                return new(TrainingLevel.Medium, $"You run {week}, but your long runs are still short.");
            }
        }

        return weekKm >= PeakAt(TrainingLevel.Medium) * MediumFromShareOfWeek
            ? new(TrainingLevel.Medium, $"You run {week}, a good base to build on steadily.")
            : new(TrainingLevel.Easy, $"You run {week} now, and this builds up from there gently.");
    }
}
