using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

/// <summary>
/// The sessions already behind the runner, exactly as the plan asked for them. A plan is rebuilt from its answers every time
/// it's read, so without this a new goal, new running days or a replan would quietly redraw weeks that have been run.
/// </summary>
/// <param name="Until">Everything before this day is kept as it was.</param>
public sealed record PastTraining(DateOnly Until, IReadOnlyList<PlanWeek> Weeks)
{
    /// <param name="plan">The plan as it stands, before the change, with any earlier <see cref="PastTraining"/> already laid over it.</param>
    /// <param name="pacesIn">The paces the runner was given in the week that starts on a day.</param>
    public static PastTraining Remember(TrainingPlan plan, PastTraining? earlier, DateOnly until, Func<DateOnly, IReadOnlyDictionary<PaceZone, PaceRange>> pacesIn)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(pacesIn);
        if (earlier is not null && earlier.Until >= until) return earlier;
        var weeks = plan.Weeks.Where(w => w.StartDate < until).Select(week =>
        {
            var paces = week.Sessions.Any(s => s.Date < until && s.Zone is not null && s.Target is null) ? pacesIn(week.StartDate) : null;
            return week with
            {
                Sessions = [.. week.Sessions.Where(s => s.Date < until).Select(s =>
                    s.Target is null && s.Zone is { } zone && paces is not null && paces.TryGetValue(zone, out var target) ? s with { Target = target } : s)],
            };
        }).ToList();
        // A plan that now starts later no longer has its first weeks. They were still run.
        var kept = (earlier?.Weeks ?? []).Where(w => !weeks.Any(n => n.StartDate == w.StartDate));
        return new(until, [.. kept.Concat(weeks).OrderBy(w => w.StartDate)]);
    }

    /// <summary>Lays the past over a plan rebuilt from newer answers. Days still to come are the new plan's.</summary>
    /// <param name="keepEarlier">
    /// Keep finished weeks from before the plan's new first week too. A race moved for a break can push a full-length plan's
    /// start later, but the runner has already run those weeks.
    /// </param>
    public TrainingPlan Apply(TrainingPlan plan, bool keepEarlier = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (keepEarlier && Weeks.Where(w => w.StartDate < plan.Weeks[0].StartDate && w.StartDate.AddDays(7) <= Until).ToList() is { Count: > 0 } earlier)
        {
            plan = plan with
            {
                StartDate = earlier[0].StartDate < plan.StartDate ? earlier[0].Sessions.Select(s => s.Date).Append(plan.StartDate).Min() : plan.StartDate,
                Weeks = [.. earlier.Concat(plan.Weeks).Select((week, i) => week with { Number = i + 1 })],
            };
        }

        return plan with
        {
            Weeks = [.. plan.Weeks.Select(week => Weeks.FirstOrDefault(w => w.StartDate == week.StartDate) is not { } past ? week
                : week.StartDate.AddDays(7) <= Until ? past with { Number = week.Number }
                : week with { Sessions = [.. past.Sessions, .. week.Sessions.Where(s => s.Date >= Until)] })],
        };
    }
}
