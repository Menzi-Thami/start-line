using System.Globalization;
using StartLine.Domain.Coaching;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

public static partial class TrainingPlanGenerator
{
    /// <summary>
    /// The coach's read on the goal as of <paramref name="asOf"/>: is it realistic, and why. One plan never gives two
    /// verdicts on the same goal, so this defers to what already judges one and adds a read only where nothing has:
    /// <list type="bullet">
    /// <item>A rebuild's own call: <see cref="TrainingPlan.SuggestedGoal"/> slower than the goal (it cost more training than
    /// there is time to win back) is <see cref="GoalVerdict.AtRisk"/>, with that very goal.</item>
    /// <item>The coach's: <see cref="TrainingPlan.SuggestedGoal"/> faster than the goal (three strong weeks) is
    /// <see cref="GoalVerdict.AheadOfGoal"/>, with that very goal. Recorded runs never say it sooner.</item>
    /// <item>A fresh plan's <c>low-volume</c> warning, which the plan's own shape decides: the build is never better than a stretch.</item>
    /// <item>Otherwise, the runner's fitness against the goal: the coach's estimate from recorded runs, or a
    /// <paramref name="recent"/> result they gave (judged by the same <see cref="Fitness"/> and Riegel as the coach).</item>
    /// </list>
    /// Nothing here changes the plan.
    /// </summary>
    public static GoalOutlook AssessGoal(PlanParameters p, TrainingPlan plan, DateOnly asOf, RecentResult? recent = null, TrainingPlan? withoutBreaks = null)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(plan);

        var profile = PlanProfile.For(p.RaceDistance);
        var calls = (p.Coaching ?? []).OrderBy(c => c.WeekStart).ToList();
        var adjusted = p.Replan is not null || calls.Any(c => c.ChangesThePlan);
        var asWritten = p.Replan is null && p.Coaching is null ? plan : Generate(p with { Replan = null, Coaching = null });

        var peakKm = BuildingPeakKm(plan);
        var writtenPeakKm = BuildingPeakKm(asWritten);
        var usualPeakKm = UsualPeakKm(p, profile);
        var kept = writtenPeakKm > 0 ? Math.Min(1, peakKm / writtenPeakKm) : 1;
        if (HasLevels(p) && p.Level == TrainingLevel.Easy)
        {
            // Less training brings less, whether a setback took it or the runner chose it.
            var (easyKm, mediumKm) = (LevelPeakKm(p, profile), LevelPeakKm(p with { Level = TrainingLevel.Medium }, profile));
            kept *= Math.Clamp(peakKm / mediumKm, easyKm / mediumKm, 1);
        }

        var buildWeeksLeft = plan.Weeks.Count(w => w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak && w.StartDate.AddDays(6) >= asOf);
        var gain = GoalCheck.Gain(p.Experience, buildWeeksLeft) * kept * TrainingKept(plan, withoutBreaks, asOf);

        // The generator's own call, which the plan's own shape decides (a rebuild drops it and makes its own call below).
        var lowVolume = p.Replan is null && plan.Warnings.Any(w => w.Code == "low-volume");

        var reasons = new List<OutlookReason>();
        if (p.Replan is { } replan)
        {
            reasons.Add(new("replanned",
                $"After {Describe(replan.Setback)}, the rest of the plan was rebuilt from {replan.From.ToString("d MMMM", CultureInfo.InvariantCulture)}. " +
                $"{WeeksLeft(plan, asOf)} to race day."));
        }

        var changed = calls.Count(c => c.ChangesThePlan);
        if (changed > 0)
        {
            reasons.Add(new("coach-adjusted",
                $"The coach has changed {changed} {(changed == 1 ? "week" : "weeks")} so far to fit how you’re running."));
        }

        if (plan.Breaks?.Where(b => b.Back > asOf).Sum(b => b.Length) is > 0 and var daysOff)
        {
            reasons.Add(new("training-break",
                $"You have {daysOff} {(daysOff == 1 ? "day" : "days")} off planned, so this looks at the training either side of {(daysOff == 1 ? "it" : "them")}."));
        }

        reasons.Add(BuildReason(profile, peakKm, writtenPeakKm, usualPeakKm, adjusted, lowVolume, choseLess: StaysLow(p, profile, p.CurrentWeeklyKm ?? 0)));

        GoalVerdict verdict;
        TimeSpan? suggested = null;
        TimeSpan? fitness = null;
        var atLeast = AtLeast(profile, recent, calls, lowVolume);
        var reliable = profile.Category is not (DistanceCategory.Ultra or DistanceCategory.LongUltra);

        if ((p.Replan is not null || plan.Breaks is not null) && plan.SuggestedGoal is { } slower && slower > p.GoalTime)
        {
            // The rebuild's own call: there isn't time to win back the training the setback cost.
            (verdict, suggested) = (GoalVerdict.AtRisk, slower);
            reasons.Add(new("lost-training", "There isn't time to win back all the training you lost before race day."));
        }
        else if (plan.SuggestedGoal is { } faster && faster < p.GoalTime)
        {
            // The coach's own call: three strong weeks, and fitness has run ahead of the goal.
            (verdict, suggested) = (GoalVerdict.AheadOfGoal, faster);
            reasons.Add(new("three-strong-weeks", $"Three strong weeks, and your recent runs point to about {Clock(faster)}."));
        }
        else
        {
            // What the runner could race today: the coach's estimate from recorded runs, else a result they gave us.
            var recorded = calls.LastOrDefault(c => c.Fitness is not null)?.Fitness;
            fitness = recorded;
            var evidence = recorded is null ? null : "recent runs";
            if (fitness is null && recent is not null)
            {
                fitness = Fitness.Estimate(p.RaceDistance, asOf.AddDays(1), [new Effort(recent.Date, recent.Distance.Kilometres * 1000, recent.Time)]);
                evidence = $"{Kilometres(recent.Distance.Kilometres)} in {Clock(recent.Time)}";
                if (fitness is null)
                {
                    reasons.Add(new("result-too-old",
                        $"That result can't be used: it needs to be at least {Fitness.ShortestEffortMetres / 1000:0} km and from the last {Fitness.WindowDays / 7} weeks."));
                }
            }

            GoalVerdict? read = null;
            if (!reliable)
            {
                fitness = null;
                reasons.Add(new("ultra-prediction",
                    "Race-time predictions are least reliable beyond the marathon, so this looks at the build, not the time itself."));
            }
            else if (fitness is { } today)
            {
                // Recorded runs never say "aim higher" sooner than the coach does; a result given on day one can, as no coach has spoken yet.
                (read, suggested) = PaceVerdict(p, profile, today, gain, atLeast, evidence!, buildWeeksLeft, canAimHigher: recorded is null && SaysEnough(profile, recent, calls), reasons);
            }
            else if (recent is null && !adjusted)
            {
                reasons.Add(new("no-result",
                    $"Add a recent race or hard effort (at least {Fitness.ShortestEffortMetres / 1000:0} km, from the last {Fitness.WindowDays / 7} weeks) " +
                    $"and I can tell you whether {Clock(p.GoalTime)} is realistic, or whether you could aim higher."));
            }

            verdict = read ?? (adjusted ? GoalVerdict.OnTrack : GoalVerdict.NotAssessed);
        }

        // Speed over a shorter distance doesn't make up for a build that can't reach the volume the race needs.
        if (lowVolume && verdict is GoalVerdict.AheadOfGoal or GoalVerdict.OnTrack or GoalVerdict.NotAssessed)
        {
            (verdict, suggested) = (GoalVerdict.Stretch, null);
        }

        // Fitness on record even when a rule above spoke first, so the size of the ask is always judged the same way.
        var known = !reliable ? null : fitness ?? calls.LastOrDefault(c => c.Fitness is not null)?.Fitness;
        var feasibility = known is { } now ? GoalCheck.Classify(now, p.GoalTime, gain, atLeast) : GoalFeasibility.InsufficientEvidence;
        feasibility = verdict switch
        {
            GoalVerdict.AheadOfGoal => GoalFeasibility.Comfortable,
            // A rebuild with too little time left is a big ask even for a runner whose pace isn't known.
            GoalVerdict.AtRisk when feasibility < GoalFeasibility.Aggressive => GoalFeasibility.Aggressive,
            GoalVerdict.Stretch when lowVolume && feasibility == GoalFeasibility.InsufficientEvidence => GoalFeasibility.Ambitious,
            _ => feasibility,
        };
        return new GoalOutlook(verdict, Summary(verdict, feasibility, p.GoalTime, suggested, adjusted, lowVolume), reasons, verdict is GoalVerdict.AheadOfGoal or GoalVerdict.AtRisk ? suggested : null, fitness)
        {
            Feasibility = feasibility,
            Factors = Factors(p, profile, plan, calls, recent, known, gain, buildWeeksLeft, usualPeakKm, asOf),
            Options = known is { } today2 ? GoalCheck.Options(p.RaceDistance, today2, gain, atLeast, p.GoalTime) : [],
            Steps = reliable ? Steps(p, profile, plan, calls, recent, kept, lowVolume, feasibility, asOf) : [],
        };
    }

    /// <summary>
    /// A fast 5 km says little about a marathon. A result only points to a faster one from 10 km up, or when
    /// long runs have been holding up.
    /// </summary>
    private static bool SaysEnough(PlanProfile profile, RecentResult? recent, IReadOnlyList<CoachDecision> calls) =>
        profile.Category != DistanceCategory.Marathon
        || recent?.Distance.Kilometres >= GoalCheck.FarEnoughForAMarathonKm
        || calls.LastOrDefault(c => c.Durability is not null)?.Durability is EnduranceStatus.Building or EnduranceStatus.Durable;

    /// <summary>
    /// What besides pace holds a goal back. It can make a goal ambitious at most: only pace, or a rebuild without the time,
    /// ever says a goal is too much.
    /// </summary>
    private static GoalFeasibility AtLeast(PlanProfile profile, RecentResult? recent, IReadOnlyList<CoachDecision> calls, bool lowVolume)
    {
        var fading = Durability.Matters(profile.Category) && calls.LastOrDefault(c => c.Durability is not null)?.Durability == EnduranceStatus.Fading;
        var struggling = calls.Count >= 2 && calls.TakeLast(2).All(c => c.Verdict is CoachVerdict.Struggling or CoachVerdict.Hurting);
        return lowVolume || fading || struggling ? GoalFeasibility.Ambitious
            : SaysEnough(profile, recent, calls) ? GoalFeasibility.Comfortable
            // Recorded runs carry no distance with them, so a marathon runner without long runs to show for it isn't there yet either.
            : GoalFeasibility.Realistic;
    }

    private static List<GoalFactor> Factors(PlanParameters p, PlanProfile profile, TrainingPlan plan, List<CoachDecision> calls, RecentResult? recent,
        TimeSpan? fitness, double gain, int buildWeeksLeft, double usualPeakKm, DateOnly asOf)
    {
        List<GoalFactor> factors = [];
        if (fitness is { } today)
        {
            factors.Add(new(GoalFactorKind.Speed, GoalCheck.Classify(today, p.GoalTime, gain) switch
            {
                GoalFeasibility.Comfortable => GoalFactorLevel.Strong,
                GoalFeasibility.Realistic => GoalFactorLevel.Good,
                GoalFeasibility.Ambitious => GoalFactorLevel.Developing,
                _ => GoalFactorLevel.NeedsWork,
            }));
        }

        // Where the build has got to, or before the first full week, what the runner says they run now.
        var reached = calls.Count == 0 ? null : plan.Weeks.LastOrDefault(w => w.StartDate.AddDays(7) <= asOf && !w.IsCutback)?.PlannedKm;
        if ((reached ?? p.CurrentWeeklyKm) is { } km && usualPeakKm > 0)
        {
            factors.Add(new(GoalFactorKind.WeeklyDistance, (km / usualPeakKm) switch
            {
                >= 0.8 => GoalFactorLevel.Strong,
                >= 0.6 => GoalFactorLevel.Good,
                >= 0.4 => GoalFactorLevel.Developing,
                _ => GoalFactorLevel.NeedsWork,
            }));
        }

        if (Durability.Matters(profile.Category) && calls.LastOrDefault(c => c.Durability is not null)?.Durability is { } endurance and not EnduranceStatus.Unknown)
        {
            factors.Add(new(GoalFactorKind.Endurance, endurance switch
            {
                EnduranceStatus.Durable => GoalFactorLevel.Strong,
                EnduranceStatus.Building => GoalFactorLevel.Developing,
                _ => GoalFactorLevel.NeedsWork,
            }));
        }

        if (recent is not null && recent.Distance.Kilometres >= p.RaceDistance.Kilometres * 0.95)
        {
            factors.Add(new(GoalFactorKind.RaceExperience, GoalFactorLevel.Strong));
        }

        // Only a question before training starts: once it has, the time left shrinks for everyone.
        if (calls.Count == 0)
        {
            factors.Add(new(GoalFactorKind.PreparationTime, buildWeeksLeft >= GoalCheck.FullBuildWeeks ? GoalFactorLevel.Good
                : buildWeeksLeft >= 8 ? GoalFactorLevel.Developing : GoalFactorLevel.NeedsWork));
        }
        else
        {
            factors.Add(new(GoalFactorKind.Consistency, StrongWeeks.Enough(calls) ? GoalFactorLevel.Strong
                : calls[^1].Verdict is CoachVerdict.Thriving or CoachVerdict.OnTrack ? GoalFactorLevel.Good
                : calls[^1].Verdict == CoachVerdict.NotEnoughToGoOn ? GoalFactorLevel.NeedsWork : GoalFactorLevel.Developing));
        }

        return factors;
    }

    /// <summary>How today's goal looked at the start and after each of the coach's calls, one step for each change.</summary>
    private static List<GoalStep> Steps(PlanParameters p, PlanProfile profile, TrainingPlan plan, List<CoachDecision> calls, RecentResult? recent,
        double kept, bool lowVolume, GoalFeasibility now, DateOnly asOf)
    {
        List<GoalStep> steps = [];
        void Add(DateOnly from, TimeSpan? fitness, IReadOnlyList<CoachDecision> soFar)
        {
            if (fitness is not { } then) return;
            var weeks = plan.Weeks.Count(w => w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak && w.StartDate.AddDays(6) >= from);
            var kind = GoalCheck.Classify(then, p.GoalTime, GoalCheck.Gain(p.Experience, weeks) * kept, AtLeast(profile, recent, soFar, lowVolume));
            if (steps.Count == 0 || steps[^1].Feasibility != kind) steps.Add(new(from, kind));
        }

        if (calls.Count == 0) return steps;
        if (recent is not null) Add(plan.StartDate, Fitness.Estimate(p.RaceDistance, plan.StartDate.AddDays(1), [new Effort(recent.Date, recent.Distance.Kilometres * 1000, recent.Time)]), []);
        for (var i = 0; i < calls.Count; i++) Add(calls[i].WeekStart, calls[i].Fitness, [.. calls.Take(i + 1)]);
        if (now != GoalFeasibility.InsufficientEvidence && steps.Count > 0 && steps[^1].Feasibility != now) steps.Add(new(asOf, now));
        return steps.Count > 1 ? steps : [];
    }

    private static (GoalVerdict Verdict, TimeSpan? Suggested) PaceVerdict(
        PlanParameters p, PlanProfile profile, TimeSpan fitness, double gain, GoalFeasibility atLeast, string evidence, int buildWeeksLeft, bool canAimHigher, List<OutlookReason> reasons)
    {
        var need = (fitness.TotalSeconds - p.GoalTime.TotalSeconds) / fitness.TotalSeconds;
        var reach = TimeSpan.FromSeconds(fitness.TotalSeconds * (1 - gain));

        reasons.Add(new("fitness-today",
            $"Your {evidence} points to about {Clock(fitness)} for this race today. " +
            $"{Clock(p.GoalTime)} is {Percent(Math.Abs(need))} {(need >= 0 ? "faster" : "slower")} than that."));
        if (gain > 0.001)
        {
            reasons.Add(new("training-gain",
                $"With {buildWeeksLeft} {(buildWeeksLeft == 1 ? "week" : "weeks")} of building left, runners like you typically gain up to about {Percent(gain)}, " +
                $"which would take you towards {Clock(reach)}."));
        }

        // The coach's own test and rounding for "fitter than the goal": a faster goal is what the runner could run today.
        if (need <= -FasterGoalMargin)
        {
            var higher = RoundedGoal(fitness, profile);
            return canAimHigher && higher < p.GoalTime ? (GoalVerdict.AheadOfGoal, higher) : (atLeast >= GoalFeasibility.Ambitious ? GoalVerdict.Stretch : GoalVerdict.OnTrack, null);
        }

        var kind = GoalCheck.Classify(fitness, p.GoalTime, gain, atLeast);
        if (kind <= GoalFeasibility.Realistic)
        {
            return (GoalVerdict.OnTrack, null);
        }

        if (kind == GoalFeasibility.Ambitious)
        {
            return (GoalVerdict.Stretch, null);
        }

        var realistic = RoundedUp(TimeSpan.FromSeconds(fitness.TotalSeconds * (1 - gain * GoalCheck.RealisticShareOfGain)), profile);
        return (GoalVerdict.AtRisk, realistic > p.GoalTime ? realistic : null);
    }

    private static OutlookReason BuildReason(PlanProfile profile, double peakKm, double writtenPeakKm, double usualPeakKm, bool adjusted, bool lowVolume, bool choseLess)
    {
        var race = Label(profile.Category);
        var share = Percent(usualPeakKm <= 0 ? 1 : peakKm / usualPeakKm);
        if (lowVolume && choseLess)
        {
            return new("build-thin",
                $"Your Easy plan builds to {Km(peakKm)} a week, less than the {Km(usualPeakKm)} {WithArticle(race)} usually needs. " +
                "It can still get you round; choose Medium if the time matters.");
        }

        if (lowVolume)
        {
            return new("build-thin",
                $"Building safely from where you are can't reach the {Km(usualPeakKm)} a week {WithArticle(race)} usually needs in the time left. " +
                "More weeks or a more forgiving goal would help.");
        }

        if (adjusted && writtenPeakKm > 0 && peakKm < writtenPeakKm * 0.95)
        {
            return new("build-kept",
                $"The plan now builds to {Km(peakKm)} a week, {Percent(peakKm / writtenPeakKm)} of the {Km(writtenPeakKm)} it was first written for. " +
                $"That's {share} of the {Km(usualPeakKm)} {WithArticle(race)} usually needs.");
        }

        return adjusted
            ? new("build-kept", $"The changes barely touch your peak: the plan still builds to {Km(peakKm)} a week, enough for {WithArticle(race)}.")
            : new("build-enough", $"The plan builds to {Km(peakKm)} a week at its peak, {share} of the {Km(usualPeakKm)} {WithArticle(race)} usually needs: enough.");
    }

    private static string Summary(GoalVerdict verdict, GoalFeasibility feasibility, TimeSpan goal, TimeSpan? suggested, bool adjusted, bool lowVolume) => verdict switch
    {
        GoalVerdict.AheadOfGoal =>
            $"You look fitter than {Clock(goal)} asks for. Around {Clock(suggested!.Value)} looks achievable: aim for it if you'd like the plan to ask more of you.",
        GoalVerdict.OnTrack when feasibility == GoalFeasibility.InsufficientEvidence =>
            $"Your plan still has the training {Clock(goal)} needs. Add a recent result and I can tell you whether the time itself is realistic.",
        GoalVerdict.OnTrack when feasibility == GoalFeasibility.Comfortable => $"{Clock(goal)} is comfortably within reach on how you’re running now.",
        GoalVerdict.OnTrack when adjusted => $"{Clock(goal)} is still realistic after the changes.",
        GoalVerdict.OnTrack => $"{Clock(goal)} looks realistic for this race.",
        GoalVerdict.Stretch => $"{Clock(goal)} is ambitious: possible, but it needs most of the training to go to plan.",
        GoalVerdict.AtRisk when suggested is { } realistic =>
            $"{Ask(goal, feasibility)} {Clock(realistic)} is a more realistic goal. Your plan keeps your goal until you change it.",
        GoalVerdict.AtRisk => $"{Ask(goal, feasibility)} More weeks, or a more forgiving goal, would help.",
        _ when lowVolume => $"The plan is built for {Clock(goal)}, but the build is thin for this race.",
        _ => $"The plan is built for {Clock(goal)} and has the time and distance this race needs. Add a recent result and I can tell you whether the time itself is realistic.",
    };

    private static string Ask(TimeSpan goal, GoalFeasibility feasibility) => feasibility == GoalFeasibility.BigReach
        ? $"{Clock(goal)} is a big reach from where you are now."
        : $"{Clock(goal)} is aggressive: it asks for more than training usually brings in this time.";

    /// <summary>How much of the build still ahead is left once the runner's breaks, and the way back from them, are taken out.</summary>
    private static double TrainingKept(TrainingPlan plan, TrainingPlan? withoutBreaks, DateOnly asOf)
    {
        if (withoutBreaks is null) return 1;
        double Ahead(TrainingPlan of) => of.Weeks.Where(w => w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak)
            .SelectMany(w => w.Sessions).Where(s => s.Date >= asOf).Sum(s => s.DistanceKm);
        var written = Ahead(withoutBreaks);
        return written > 0 ? Math.Min(1, Ahead(plan) / written) : 1;
    }

    /// <summary>The biggest week the plan has. After a change of level, of the weeks since and the one it started from.</summary>
    private static double BuildingPeakKm(TrainingPlan plan) =>
        plan.Weeks.Where(w => w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak && !(w.StartDate < plan.ChangedLevel?.From))
            .Select(w => w.PlannedKm).Append(plan.ChangedLevel?.FromKm ?? 0).Max();

    /// <summary>A slower goal rounded up the way a rebuild's is (<see cref="SuggestedGoal"/>): to 10 s for a 5K or 10K, to the minute beyond.</summary>
    private static TimeSpan RoundedUp(TimeSpan time, PlanProfile profile)
    {
        var step = profile.Category is DistanceCategory.FiveK or DistanceCategory.TenK ? 10 : 60;
        return TimeSpan.FromSeconds(Math.Ceiling(time.TotalSeconds / step) * step);
    }

    private static string WeeksLeft(TrainingPlan plan, DateOnly asOf)
    {
        var weeks = plan.Weeks.Count(w => w.StartDate.AddDays(6) >= asOf);
        return $"{weeks} {(weeks == 1 ? "week remains" : "weeks remain")}";
    }

    private static string Describe(Setback setback) => setback switch
    {
        Setback.Illness => "illness",
        Setback.Injury => "injury",
        Setback.Behind => "running less than planned",
        _ => "missed training",
    };

    private static string WithArticle(string race) => (race.StartsWith('u') ? "an " : "a ") + race;

    private static string Label(DistanceCategory category) => category switch
    {
        DistanceCategory.FiveK => "5K",
        DistanceCategory.TenK => "10K",
        DistanceCategory.HalfMarathon => "half marathon",
        DistanceCategory.Marathon => "marathon",
        DistanceCategory.Ultra => "ultra",
        _ => "long ultra",
    };

    private static string Percent(double fraction) => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(fraction * 100, fraction < 0.1 ? 1 : 0)}%");

    private static string Km(double km) => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(km)} km");

    private static string Kilometres(double km) => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(km, 1)} km");
}
