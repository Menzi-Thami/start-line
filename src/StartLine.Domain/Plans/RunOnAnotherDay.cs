using StartLine.Domain.Coaching;
using StartLine.Domain.Common;

namespace StartLine.Domain.Plans;

/// <summary>
/// A planned run the runner did on another day. It says what happened, so it isn't a change of plan: it's kept apart from them
/// and laid over the plan last (<see cref="Lay"/>). No break, rebuild or restore can lose the run, and taking it back leaves
/// the plan exactly as it was.
/// </summary>
/// <param name="Written">The day the plan wrote it on.</param>
/// <param name="Planned">The day it was on when it was run: the same, unless the runner had moved it.</param>
/// <param name="Ran">The day it was run, which had no run of its own.</param>
/// <param name="Session">The run as it was asked for then.</param>
public sealed record RunOnAnotherDay(DateOnly Written, DateOnly Planned, DateOnly Ran, PlannedSession Session)
{
    /// <summary>How far a run can be from the day it was planned: less than a week, so it's never next week's run of the same kind.</summary>
    public const int MaxDaysApart = 6;

    /// <param name="plan">The plan as the runner sees it.</param>
    /// <param name="adjustments">The runner's changes, which the plan already has.</param>
    public static RunOnAnotherDay Of(TrainingPlan plan, DateOnly today, DateOnly planned, SessionType type, DateOnly ran, IReadOnlyList<SessionRevision> adjustments)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(adjustments);
        var runs = Runs(plan);
        var session = runs.FirstOrDefault(s => s.Date == planned && s.Type == type)
            ?? throw new DomainException("That run isn't in your plan on that day. Your plan may have changed: reload it and try again.");
        if (session.IsEvent) throw new DomainException(PlannedSession.EventStays);
        if (planned == ran || Math.Abs(planned.DayNumber - ran.DayNumber) > MaxDaysApart || planned > today || ran > today)
            throw new DomainException($"Choose a run from up to {MaxDaysApart} days before or after.");
        if (type == SessionType.Race || planned >= plan.RaceDate || ran >= plan.RaceDate || !plan.Weeks.Any(w => Holds(w, ran)))
            throw new DomainException("Choose a run from before race day, within this plan.");
        if (plan.RanElsewhere?.Any(r => r.Ran == planned) == true)
            throw new DomainException("That run is already on the day you did it.");
        if (runs.Any(s => s.Date == ran))
            throw new DomainException("That day has its own planned run. Log your run there and say what kind it was.");
        // A missed run set for a later day leaves its first one behind as history. The run itself waits on the other day.
        if (session.MovedFrom is null && adjustments.Any(r => r.MovedFrom == planned && r.OriginalType == type && r.Date != planned))
            throw new DomainException("That run is set for another day. Restore it first, then match this run.");
        // Its pace stays what it was that week, as for every day gone by (PastTraining).
        return new(session.MovedFrom ?? planned, planned, ran, session with
        {
            MovedFrom = null,
            Target = session.Target ?? (session.Zone is { } zone && plan.Paces.TryGetValue(zone, out var target) ? target : null),
        });
    }

    /// <summary>Puts each of these runs on the day it was run, once, whatever has happened to the plan since.</summary>
    public static TrainingPlan Lay(TrainingPlan plan, IReadOnlyList<RunOnAnotherDay> done)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(done);
        done = [.. done.Where(d => plan.Weeks.Any(w => Holds(w, d.Ran)))];
        if (done.Count == 0) return plan;
        var runs = Runs(plan);
        var gone = new HashSet<PlannedSession>(done.Select(d => Slot(d, runs)).OfType<PlannedSession>(), ReferenceEqualityComparer.Instance);
        // The day was free when the run was put there. Should the plan give it one again, the run that was done has the day.
        gone.UnionWith(runs.Where(s => done.Any(d => d.Ran == s.Date)));
        return plan with
        {
            RanElsewhere = done,
            Weeks = [.. plan.Weeks.Select(week => week with
            {
                Sessions = [.. week.Sessions.Where(s => !gone.Contains(s)).Concat(done.Where(d => Holds(week, d.Ran)).Select(d => d.Session with { Date = d.Ran })).OrderBy(s => s.Date)],
            })],
        };
    }

    /// <summary>
    /// The run in the plan that's done already: where the runner had moved it, or on the day the plan writes it. Known by
    /// where it comes from, not by its kind, which a break, a rebuild or an easier week can change.
    /// </summary>
    private static PlannedSession? Slot(RunOnAnotherDay run, List<PlannedSession> runs) =>
        (run.Written == run.Planned ? null : runs.FirstOrDefault(s => s.Date == run.Planned && s.MovedFrom == run.Written))
        ?? runs.FirstOrDefault(s => s.Date == run.Written && s.MovedFrom is null);

    internal static List<PlannedSession> Runs(TrainingPlan plan) => [.. plan.Weeks.SelectMany(w => w.Sessions).Where(s => SessionCheckIn.IsCheckable(s.Type))];

    private static bool Holds(PlanWeek week, DateOnly day) => week.StartDate <= day && day < week.StartDate.AddDays(7);
}
