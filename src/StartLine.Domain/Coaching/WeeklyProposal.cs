using System.Globalization;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

public enum SpeedWorkout { SixtyOneTwenty, FourHundreds, EightHundreds, FourByFour, Threshold, Faster, Slower, LongerRecovery }

public static class WeeklySpeed
{
    public static bool Eligible(PrivateSession session) => session is not null &&
        session.Type is SessionType.Intervals or SessionType.Tempo or SessionType.CruiseIntervals or SessionType.Fartlek
        && !session.IsTimeTrial && WeeklyOperations.WorkMinutes(session) >= 8;

    /// <summary>
    /// The same workout made more doable: no work step longer or quicker, no rest shorter or quicker, no more reps and no
    /// higher effort. The distance may only move between the easy steps.
    /// </summary>
    public static bool IsEasier(PrivateSession before, PrivateSession after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        static bool Work(PrivateStep step) => step.Zone is PaceZone.Tempo or PaceZone.Interval or PaceZone.Race;
        // How long a rest lasts. By feel over a distance there is no telling, so then it has to stay as written.
        static double? Rest(PrivateStep s) => s.DurationSeconds ?? s.DistanceKm * (s.FastestSecondsPerKm + s.SlowestSecondsPerKm) / 2;
        static bool Steps(IReadOnlyList<PrivateStep> was, IReadOnlyList<PrivateStep> now, bool inSet = false) => was.Count == now.Count && was.Zip(now).All(pair =>
        {
            var (old, step) = pair;
            if (old.Kind != step.Kind || old.Zone != step.Zone || step.Times > old.Times || !Steps(old.Steps, step.Steps, inSet: true)) return false;
            if (old.Kind == StepKind.Repeat) return true;
            // A missing pace is running by feel, which can't be compared.
            if (old.FastestSecondsPerKm is null != step.FastestSecondsPerKm is null || old.SlowestSecondsPerKm is null != step.SlowestSecondsPerKm is null
                || step.FastestSecondsPerKm < old.FastestSecondsPerKm || step.SlowestSecondsPerKm < old.SlowestSecondsPerKm) return false;
            if (Work(old)) return old.DistanceKm == step.DistanceKm && old.DurationSeconds == step.DurationSeconds;
            return !inSet && old.Kind != StepKind.Recover || Rest(step) is { } rest && Rest(old) is { } before && rest >= before - 0.01
                || old.DistanceKm == step.DistanceKm && old.DurationSeconds == step.DurationSeconds;
        });
        return before.Type == after.Type && before.Zone == after.Zone && before.IsTimeTrial == after.IsTimeTrial && after.TargetRpe <= before.TargetRpe
            && Steps(before.Steps, after.Steps) && after.DistanceKm <= before.DistanceKm + 0.001;
    }

    public static PrivateSession Build(PrivateSession session, IReadOnlyList<PrivatePace> paces, SpeedWorkout workout)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(paces);
        if (!Eligible(session)) throw new DomainException("Only existing quality sessions can change.");
        PrivateStep Step(StepKind kind, PaceZone zone, double? km, double? seconds)
        {
            var pace = paces.Single(p => p.Zone == zone);
            return new PrivateStep(kind, km, seconds, zone, pace.FastestSecondsPerKm, pace.SlowestSecondsPerKm, null, 1, []);
        }

        if (workout is SpeedWorkout.Faster or SpeedWorkout.Slower or SpeedWorkout.LongerRecovery)
        {
            var changed = false;
            PrivateStep Adjust(PrivateStep step)
            {
                if (step.Kind == StepKind.Repeat) return step with { Steps = [.. step.Steps.Select(Adjust)] };
                if (step.FastestSecondsPerKm is not { } fast || step.SlowestSecondsPerKm is not { } slow) return step;
                if (workout == SpeedWorkout.LongerRecovery)
                {
                    if (step.Kind != StepKind.Recover || step.Zone is not (PaceZone.Recovery or PaceZone.Easy)) return step;
                    var seconds = step.DurationSeconds ?? step.Kilometres * (fast + slow) / 2;
                    if (seconds is < 30 or > 210) return step;
                    changed = true;
                    return step with { DistanceKm = null, DurationSeconds = Math.Ceiling(seconds) + 30, Effort = null };
                }
                if (step.Kind != StepKind.Run || step.Zone is not (PaceZone.Interval or PaceZone.Tempo)) return step;
                var shift = workout == SpeedWorkout.Faster ? -2 : 3;
                if (fast + shift < 90 || slow + shift > 1800) throw new DomainException("Pace out of range.");
                changed = true;
                return step with { FastestSecondsPerKm = fast + shift, SlowestSecondsPerKm = slow + shift, Effort = null };
            }

            var steps = session.Steps.Select(Adjust).ToArray();
            if (!changed) throw new DomainException("No matching measured step.");
            var delta = session.DistanceKm - steps.Sum(s => s.Kilometres);
            if (Math.Abs(delta) > 0.00049)
            {
                var i = Array.FindLastIndex(steps, s => s.Kind == StepKind.CoolDown && s.Zone == PaceZone.Easy && s.DistanceKm != null);
                if (i < 0 || steps[i].Kilometres + delta < 1) throw new DomainException("Keep at least one kilometre to cool down.");
                steps[i] = steps[i] with { DistanceKm = Math.Round(steps[i].Kilometres + delta, 3), Effort = null };
            }
            return session with
            {
                Title = workout switch
                {
                    SpeedWorkout.Faster => "Work reps 2 seconds per km faster",
                    SpeedWorkout.Slower => "Work reps 3 seconds per km slower",
                    _ => "Extra 30 seconds between reps",
                },
                Steps = steps,
                Notes = "Follow the revised lap targets. Stop if pain changes your stride.",
            };
        }

        PrivateStep Reps(int count, double? km, double? seconds, int recovery) =>
            new(StepKind.Repeat, null, null, null, null, null, null, count,
                [Step(StepKind.Run, PaceZone.Interval, km, seconds), Step(StepKind.Recover, PaceZone.Recovery, null, recovery)]);
        var (title, block) = workout switch
        {
            SpeedWorkout.SixtyOneTwenty => ("8 x 60 seconds with 120 seconds recovery", Reps(8, null, 60, 120)),
            SpeedWorkout.FourHundreds => ("8 x 400 m with 90 seconds recovery", Reps(8, 0.4, null, 90)),
            SpeedWorkout.EightHundreds => ("5 x 800 m with 2 minutes recovery", Reps(5, 0.8, null, 120)),
            SpeedWorkout.FourByFour => ("4 x 4 minutes with 3 minutes recovery", Reps(4, null, 240, 180)),
            SpeedWorkout.Threshold => ("20 minutes at threshold", Step(StepKind.Run, PaceZone.Tempo, null, 1200)),
            _ => throw new DomainException("Unknown speed workout."),
        };
        var cool = Math.Round(session.DistanceKm - 2 - block.Kilometres, 3);
        if (cool < 1) throw new DomainException("Too little room for warm-up and cool-down.");
        var tempo = workout == SpeedWorkout.Threshold;
        var result = session with
        {
            Type = tempo ? SessionType.Tempo : SessionType.Intervals,
            Zone = tempo ? PaceZone.Tempo : PaceZone.Interval,
            Title = title,
            TargetRpe = tempo ? 7 : 8,
            Notes = "Use lap pace and keep the work even. Stop if pain changes your stride.",
            Steps = [Step(StepKind.WarmUp, PaceZone.Easy, 2, null), block, Step(StepKind.CoolDown, PaceZone.Easy, cool, null)],
        };
        if (WeeklyOperations.WorkMinutes(result) > WeeklyOperations.WorkMinutes(session) + 2)
            throw new DomainException("Too much additional fast running.");
        static bool SameTargets(IReadOnlyList<PrivateStep> left, IReadOnlyList<PrivateStep> right) =>
            left.Count == right.Count && left.Zip(right).All(pair =>
                pair.First.Kind == pair.Second.Kind && pair.First.Zone == pair.Second.Zone && pair.First.Times == pair.Second.Times
                && pair.First.DistanceKm == pair.Second.DistanceKm && pair.First.DurationSeconds == pair.Second.DurationSeconds
                && pair.First.FastestSecondsPerKm == pair.Second.FastestSecondsPerKm && pair.First.SlowestSecondsPerKm == pair.Second.SlowestSecondsPerKm
                && SameTargets(pair.First.Steps, pair.Second.Steps));
        if (SameTargets(session.Steps, result.Steps)) throw new DomainException("Workout already scheduled.");
        return result;
    }
}

public enum ProposalSource { Rules, Provider }

public enum LongRunFormat { Easy, Progression, MarathonPaceBlocks, FastFinish, DressRehearsal }

/// <summary>One future session, as it is and as the proposal would make it. The id never changes.</summary>
public sealed record SessionEdit(Guid SessionId, PrivateSession Before, PrivateSession After, string Reason)
{
    /// <summary>The day it's really on, when the runner moved this gym session away from its written date.</summary>
    public DateOnly? MovedTo { get; init; }
}

/// <summary>
/// The race goal and what the evidence says about it, kept apart: the saved goal, an estimated range, how sure that is,
/// and a pace worth testing. A test pace is a workout; it never rewrites the goal.
/// </summary>
public sealed record GoalRead(int GoalSeconds, int? EstimateFastSeconds, int? EstimateSlowSeconds, string Confidence,
    IReadOnlyList<DateOnly> EvidenceDates, int? TestPaceSecondsPerKm, IReadOnlyList<string> Gaps);

/// <summary>
/// A complete weekly recommendation for one private plan: every edit for one week, decided together and applied together
/// or not at all. It is only ever a suggestion until the runner accepts it in Taperday.
/// </summary>
public sealed record WeeklyProposal(
    int Version,
    DateOnly ForWeek,
    string PlanStamp,
    string EvidenceStamp,
    ProposalSource Source,
    DateOnly ExpiresAfter,
    IReadOnlyList<string> Rationale,
    IReadOnlyList<string> Uncertainty,
    GoalRead Goal,
    IReadOnlyList<SessionEdit> Edits,
    double WeekKmBefore,
    double WeekKmAfter)
{
    public const int CurrentVersion = 1;

    public LongRunFormat? LongRun { get; init; }

    /// <summary>Why a provider's candidate wasn't used, as a reason code only (never its text).</summary>
    public string? ProviderOutcome { get; init; }

    /// <summary>The limits the proposal was checked against, so showing and accepting it check the same thing.</summary>
    public ProposalLimits? Limits { get; init; }
}

/// <summary>The limits a proposal must respect, worked out from the runner's evidence.</summary>
/// <param name="RecentWeeklyKm">Recorded weekly running; null means unknown, and then nothing may increase.</param>
/// <param name="LongestRecentKm">Longest recorded run in 30 days; a long run may grow at most 2 km past it.</param>
/// <param name="NoIncrease">Taper, pain, strain or missing data: only easing or holding is allowed.</param>
public sealed record ProposalLimits(double? RecentWeeklyKm, double? LongestRecentKm, bool NoIncrease, DateOnly RaceDate);

/// <summary>
/// Builds the sessions a weekly proposal may contain. The rules planner and the AI provider both go through these, so
/// whichever designs the week, the sessions are written the same way and checked the same way.
/// </summary>
public static class WeeklyOperations
{
    public const double LongRunStepKm = 2;
    public const double LongRunStepShare = 0.10;
    public const double MaxLongRunKm = 35;

    public static PrivateSession WithDistance(PrivateSession session, double km)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Type == SessionType.Strength || !double.IsFinite(km) || km <= 0) throw new DomainException("Only a run's distance can change.");
        var delta = Math.Round(km - session.DistanceKm, 2);
        var index = session.Steps.ToList().FindIndex(s => s.Kind is StepKind.Run or StepKind.WarmUp && s.DistanceKm is not null && s.Zone is PaceZone.Easy or PaceZone.LongRun or PaceZone.Recovery);
        if (index < 0 || session.Steps[index].DistanceKm!.Value + delta < 0.5)
            throw new DomainException("This run has no easy distance to change.");
        var step = session.Steps[index];
        return session with { Steps = [.. session.Steps.Select((s, i) => i == index ? step with { DistanceKm = Math.Round(step.DistanceKm!.Value + delta, 2) } : s)] };
    }

    private const string SteadyWords = "steady, no quicker than ";

    /// <summary>How the last stretch of a progression long run reads.</summary>
    internal static string SteadyFinish(double fastestSecondsPerKm) => $"{SteadyWords}{PersonalCoach.Clock(fastestSecondsPerKm)}/km";

    internal static bool IsSteadyFinish(PrivateStep step) => step.Zone == PaceZone.Tempo && step.Effort?.StartsWith(SteadyWords, StringComparison.Ordinal) == true;

    /// <summary>A long run written in one of the five formats, at the same total distance, with explicit pace bands on every step.</summary>
    public static PrivateSession AsLongRun(PrivateSession session, LongRunFormat format, IReadOnlyList<PrivatePace> paces)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(paces);
        if (!WeeklyAssessments.IsLong(session.Type)) throw new DomainException("Only a long run can change format.");
        var total = session.DistanceKm;
        var easy = paces.Single(p => p.Zone == PaceZone.LongRun);
        var race = paces.Single(p => p.Zone == PaceZone.Race);
        PrivateStep Easy(double km, string effort = "easy, conversational") => new(StepKind.Run, Math.Round(km, 2), null, PaceZone.LongRun, easy.FastestSecondsPerKm, easy.SlowestSecondsPerKm, effort, 1, []);
        PrivateStep AtRace(double km, string effort) => new(StepKind.Run, km, null, PaceZone.Race, race.FastestSecondsPerKm, race.SlowestSecondsPerKm, effort, 1, []);
        (SessionType Type, string Title, int Rpe, IReadOnlyList<PrivateStep> Steps, string? Notes) shape = format switch
        {
            LongRunFormat.Easy => (SessionType.LongRun, "Long run", 4, [Easy(total)], null),
            LongRunFormat.Progression when total >= 16 => (SessionType.LongRunFastFinish, "Progression long run", 6,
                [Easy(total - 5), new PrivateStep(StepKind.Run, 5, null, PaceZone.Tempo, race.SlowestSecondsPerKm + 10, race.SlowestSecondsPerKm + 20,
                    SteadyFinish(race.SlowestSecondsPerKm + 10), 1, [])],
                "Only speed up if the first part felt easy."),
            LongRunFormat.MarathonPaceBlocks when total >= 20 => (SessionType.LongRunRacePace, "Long run with marathon-pace blocks", 6,
                [Easy(2, "easy warm-up"), new PrivateStep(StepKind.Repeat, null, null, null, null, null, null, total >= 26 ? 3 : 2,
                    [AtRace(3, "marathon pace"), Easy(1, "easy between blocks")]), Easy(total - 2 - (total >= 26 ? 12 : 8), "easy")],
                null),
            LongRunFormat.FastFinish when total >= 18 => (SessionType.LongRunFastFinish, "Long run with a fast finish", 6,
                [Easy(total - 4), AtRace(4, "marathon pace to finish")],
                "If your form or pace slips in the finish, finish easy instead."),
            LongRunFormat.DressRehearsal when total >= 24 => (SessionType.LongRunRacePace, "Race dress rehearsal", 7,
                [Easy(4, "easy start"), AtRace(Math.Min(16, Math.Round(total - 8)), "marathon pace"), Easy(total - 4 - Math.Min(16, Math.Round(total - 8)), "easy")],
                "Race kit, race breakfast and your race-day routine, all as you plan to on the day."),
            _ => throw new DomainException("This long run is too short for that format."),
        };
        return session with { Type = shape.Type, Title = shape.Title, TargetRpe = shape.Rpe, Zone = PaceZone.LongRun, Steps = shape.Steps, Notes = shape.Notes ?? session.Notes };
    }

    /// <summary>
    /// A quality session rewritten as a 10 km time trial at the same total distance: warm-up, 10 km at 10 km effort,
    /// cool-down. Explicitly marked as a trial, so the coach reads the result as a benchmark, not a workout.
    /// </summary>
    public static PrivateSession AsTimeTrial(PrivateSession session, IReadOnlyList<PrivatePace> paces)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(paces);
        if (!CanHostTimeTrial(session)) throw new DomainException("Only a future quality run of at least 12 km can become a time trial.");
        var interval = paces.Single(p => p.Zone == PaceZone.Interval);
        var tempo = paces.Single(p => p.Zone == PaceZone.Tempo);
        var easy = paces.Single(p => p.Zone == PaceZone.Easy);
        var (fast, slow) = (Math.Min(interval.SlowestSecondsPerKm, tempo.FastestSecondsPerKm), Math.Max(interval.SlowestSecondsPerKm, tempo.FastestSecondsPerKm));
        var around = Math.Round((session.DistanceKm - TimeTrialKm) / 2, 2);
        return session with
        {
            Type = SessionType.Tempo,
            Title = "10 km time trial",
            TargetRpe = 9,
            Zone = PaceZone.Race,
            TimeTrial = true,
            Notes = "Run it evenly and hard. The result decides whether a faster race goal is justified.",
            Steps =
            [
                new PrivateStep(StepKind.WarmUp, around, null, PaceZone.Easy, easy.FastestSecondsPerKm, easy.SlowestSecondsPerKm, "easy, with a few strides", 1, []),
                new PrivateStep(StepKind.Run, TimeTrialKm, null, PaceZone.Race, fast, slow, "10 km effort, even pacing", 1, []),
                new PrivateStep(StepKind.CoolDown, Math.Round(session.DistanceKm - TimeTrialKm - around, 2), null, PaceZone.Easy, easy.FastestSecondsPerKm, easy.SlowestSecondsPerKm, "easy", 1, []),
            ],
        };
    }

    public const double TimeTrialKm = 10;

    public static bool CanHostTimeTrial(PrivateSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Type is SessionType.Tempo or SessionType.Intervals or SessionType.CruiseIntervals or SessionType.Fartlek
            or SessionType.RacePace or SessionType.ProgressionRun && !session.IsTimeTrial && session.DistanceKm >= TimeTrialKm + 2;
    }

    /// <summary>Minutes of tempo, interval and race-pace running, repeats included.</summary>
    public static double WorkMinutes(PrivateSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        static double Of(IReadOnlyList<PrivateStep> steps) => steps.Sum(s => s.Kind == StepKind.Repeat ? s.Times * Of(s.Steps)
            : s.Zone is PaceZone.Tempo or PaceZone.Interval or PaceZone.Race && s.FastestSecondsPerKm is { } f && s.SlowestSecondsPerKm is { } w
                ? (s.DurationSeconds ?? s.DistanceKm!.Value * (f + w) / 2) / 60 : 0);
        return Of(session.Steps);
    }
}

/// <summary>
/// Checks a weekly proposal against the plan as it is now and returns the plan with every edit applied, or throws and
/// changes nothing. The same check runs when the proposal is made, when it is shown and when it is accepted.
/// </summary>
public static class WeeklyProposalRules
{
    public const double WeeklyGrowth = 1.10;
    public const int TaperDays = 21;

    public static PrivatePrescription Apply(PrivatePrescription plan, WeeklyProposal proposal, DateOnly today,
        IReadOnlySet<DateOnly> protectedDates, ProposalLimits limits, GymFacts? gym = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(protectedDates);
        ArgumentNullException.ThrowIfNull(limits);
        if (proposal.Version != WeeklyProposal.CurrentVersion) throw new DomainException("This recommendation was made by an older coach. Wait for the next one.");
        if (today > proposal.ExpiresAfter) throw new DomainException("This recommendation has expired.");
        if (proposal.Edits.Count == 0 || proposal.Edits.Select(e => e.SessionId).Distinct().Count() != proposal.Edits.Count)
            throw new DomainException("A recommendation changes each session at most once.");
        var current = plan.Sessions.ToDictionary(s => s.Id);
        var weekEnd = proposal.ForWeek.AddDays(7);
        var noIncrease = limits.NoIncrease || limits.RecentWeeklyKm is null || limits.RaceDate.DayNumber - proposal.ForWeek.DayNumber < TaperDays;
        var runEdits = proposal.Edits.Count(e => e.Before.Type != SessionType.Strength);
        foreach (var edit in proposal.Edits)
        {
            if (!current.TryGetValue(edit.SessionId, out var now) || edit.Before.Id != edit.SessionId || edit.After.Id != edit.SessionId)
                throw new DomainException("A session in this recommendation is no longer in your plan.");
            if (!PrescriptionRevision.Same(now, edit.Before))
                throw new DomainException("Your plan changed after this recommendation was made.");
            if (now.Type == SessionType.Strength)
            {
                // Checked once every edit is in place. Without knowing what the runner moved or did, gym stays as it is.
                if (gym is null) throw new DomainException("The weekly coach doesn't change gym sessions.");
                continue;
            }

            if (now.Date <= today || protectedDates.Contains(now.Date) || now.Type == SessionType.Race || edit.After.Date != now.Date
                || now.Date < proposal.ForWeek || now.Date >= weekEnd)
                throw new DomainException("A recommendation only changes future, unchanged sessions in its own week.");
            if (edit.After.Type is SessionType.Strength or SessionType.Race || !edit.After.Steps.All(Finite))
                throw new DomainException("A run must stay a run, with finite distances and paces.");
            // Less rest is more intense even if the distance falls and work minutes stay identical.
            if (WeeklySpeed.Eligible(now) && now.Steps is [_, { Kind: StepKind.Repeat } beforeSet, _]
                && edit.After.Steps is [_, { Kind: StepKind.Repeat } afterSet, _]
                && (afterSet.Times > beforeSet.Times || (afterSet.Steps is [.., { Kind: StepKind.Recover } newRest]
                    && beforeSet.Steps is [.., { Kind: StepKind.Recover } oldRest] && newRest.DurationSeconds < oldRest.DurationSeconds))
                && (noIncrease || runEdits != 1))
                throw new DomainException("More reps or shorter rests need a recovered week without other changes.");
            if (WeeklySpeed.Eligible(now) && now.DistanceKm == edit.After.DistanceKm
                && !edit.After.IsTimeTrial && (noIncrease || runEdits != 1) && !WeeklySpeed.IsEasier(now, edit.After))
                throw new DomainException("Speed changes need a recovered week without other edits.");
            var grew = edit.After.DistanceKm - now.DistanceKm;
            var harder = WeeklyOperations.WorkMinutes(edit.After) - WeeklyOperations.WorkMinutes(now);
            if (grew > 0.01 && harder > 0.5) throw new DomainException("A run can't get longer and harder in the same week.");
            // The same work run slower takes a little longer, which isn't more of it.
            if (noIncrease && (grew > 0.01 || harder > 0.5 && !WeeklySpeed.IsEasier(now, edit.After))) throw new DomainException("Nothing can increase this week.");
            if (WeeklyAssessments.IsLong(now.Type) && grew > Math.Max(WeeklyOperations.LongRunStepKm, WeeklyOperations.LongRunStepShare * now.DistanceKm) + 0.01)
                throw new DomainException("A long run grows by 2 km or 10% at most.");
            if (grew > 0.01 && (limits.LongestRecentKm is not { } longest || edit.After.DistanceKm > Math.Max(now.DistanceKm, longest + WeeklyOperations.LongRunStepKm) + 0.01
                || edit.After.DistanceKm > WeeklyOperations.MaxLongRunKm))
                throw new DomainException("A run can only grow from what you have run recently, not from an older peak.");
        }

        var edits = proposal.Edits.ToDictionary(e => e.SessionId, e => e.After);
        var revised = plan with { Sessions = [.. plan.Sessions.Select(s => edits.GetValueOrDefault(s.Id) ?? s)] };
        double Week(PrivatePrescription p) => Math.Round(p.Sessions.Where(s => s.Date >= proposal.ForWeek && s.Date < weekEnd).Sum(s => s.DistanceKm), 2);
        var before = Week(plan);
        var after = Week(revised);
        if (Math.Abs(before - proposal.WeekKmBefore) > 0.05 || Math.Abs(after - proposal.WeekKmAfter) > 0.05)
            throw new DomainException("The weekly total in this recommendation doesn't match its sessions.");
        if (after > before + 0.01 && (noIncrease || after > Math.Max(before, limits.RecentWeeklyKm!.Value * WeeklyGrowth) + 0.01))
            throw new DomainException("This week would grow more than 10% on your recent running.");
        var workBefore = plan.Sessions.Where(s => s.Date >= proposal.ForWeek && s.Date < weekEnd).Sum(WeeklyOperations.WorkMinutes);
        var workAfter = revised.Sessions.Where(s => s.Date >= proposal.ForWeek && s.Date < weekEnd).Sum(WeeklyOperations.WorkMinutes);
        if (after > before + 0.01 && workAfter > workBefore + 0.5)
            throw new DomainException("Volume and intensity can't both rise in the same week.");
        var runs = revised.Sessions.Where(s => s.Type != SessionType.Strength).OrderBy(s => s.Date).ToList();
        if (runs.Zip(runs.Skip(1)).Any(p => p.Second.Date.DayNumber - p.First.Date.DayNumber == 1 && PrivatePrescription.IsHard(p.First) && PrivatePrescription.IsHard(p.Second)
            && (edits.ContainsKey(p.First.Id) || edits.ContainsKey(p.Second.Id))))
            throw new DomainException("This would put two hard days back to back.");
        foreach (var edit in proposal.Edits.Where(e => e.Before.Type == SessionType.Strength))
            GymAdaptation.EnsureAllowed(plan, revised, edit, proposal.ForWeek, today, protectedDates, gym!);
        PrescriptionRevision.EnsureWeeklyPlanChange(plan, revised, GymIds(proposal), today);
        return revised;
    }

    internal static HashSet<Guid> GymIds(WeeklyProposal proposal) => [.. proposal.Edits.Where(e => e.Before.Type == SessionType.Strength).Select(e => e.SessionId)];

    private static bool Finite(PrivateStep step) => step.Kind == StepKind.Repeat
        ? step.Times is >= 2 and <= 30 && step.Steps.All(Finite)
        : (step.DistanceKm is null || double.IsFinite(step.DistanceKm.Value) && step.DistanceKm > 0)
            && (step.DurationSeconds is null || double.IsFinite(step.DurationSeconds.Value) && step.DurationSeconds > 0)
            && (step.FastestSecondsPerKm is null || double.IsFinite(step.FastestSecondsPerKm.Value))
            && (step.SlowestSecondsPerKm is null || double.IsFinite(step.SlowestSecondsPerKm.Value))
            && !(step.FastestSecondsPerKm > step.SlowestSecondsPerKm);
}
