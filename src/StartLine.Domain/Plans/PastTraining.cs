using System.Text.Json.Serialization;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

/// <summary>
/// The sessions already behind the runner, exactly as the plan asked for them. A plan is rebuilt from its answers every time
/// it's read, so without this a new goal, new running days or a replan would quietly redraw weeks that have been run.
/// </summary>
/// <param name="Until">Everything before this day is kept as it was.</param>
public sealed record PastTraining(DateOnly Until, IReadOnlyList<PlanWeek> Weeks)
{
    /// <summary>
    /// A change of level keeps the rest of its week as well. From this day on the kept days are still ahead: they're stored as
    /// they were before any break or rebuild since, which is laid over them on every read and so can be taken back. Null: every
    /// day here has gone by.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? KeptFrom { get; init; }

    /// <summary>The first day the change of level kept, which tells a break planned since from one already over by then.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? KeptOn { get; init; }

    /// <summary>The runner has rebuilt the plan since, so from this day on the kept days give way to the rebuild.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? RebuiltFrom { get; init; }

    /// <param name="plan">The plan as it stands, before the change, with any earlier <see cref="PastTraining"/> already laid over it.</param>
    /// <param name="pacesIn">The paces the runner was given in the week that starts on a day.</param>
    /// <param name="keptFrom">The first day still ahead, when days ahead are kept too (<see cref="KeptFrom"/>).</param>
    public static PastTraining Remember(TrainingPlan plan, PastTraining? earlier, DateOnly until, Func<DateOnly, IReadOnlyDictionary<PaceZone, PaceRange>> pacesIn, DateOnly? keptFrom = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(pacesIn);
        if (keptFrom is { } ahead && ahead < until)
        {
            var gone = Remember(plan, earlier, ahead, pacesIn);
            return gone.Until >= until ? gone : Remember(plan, gone, until, pacesIn) with { KeptFrom = ahead, KeptOn = ahead };
        }

        if (earlier is not null && earlier.Until >= until && !(earlier.KeptFrom < until)) return earlier;
        var weeks = plan.Weeks.Where(w => w.StartDate < until).Select(week =>
        {
            var paces = week.Sessions.Any(s => s.Date < until && s.Zone is not null && s.Target is null) ? pacesIn(week.StartDate) : null;
            return week with
            {
                Sessions = [.. week.Sessions.Where(s => s.Date < until).Select(s =>
                    s.Target is null && s.Zone is { } zone && paces is not null && paces.TryGetValue(zone, out var target) ? s with { Target = target } : s)],
            };
        }).ToList();
        if (earlier is { KeptFrom: { } kept } && earlier.Until >= until)
        {
            // The kept days gone by since are history now, as the runner saw them. The others stay as they were kept.
            var isOver = until == earlier.Until;
            return earlier with
            {
                KeptFrom = isOver ? null : until,
                KeptOn = isOver ? null : earlier.KeptOn,
                RebuiltFrom = isOver ? null : earlier.RebuiltFrom,
                Weeks = [.. earlier.Weeks.Select(week => week with
                {
                    Sessions =
                    [
                        .. week.Sessions.Where(s => s.Date < kept),
                        .. weeks.Where(w => w.StartDate == week.StartDate).SelectMany(w => w.Sessions).Where(s => s.Date >= kept),
                        .. week.Sessions.Where(s => s.Date >= until),
                    ],
                })],
            };
        }

        // A plan that now starts later no longer has its first weeks. They were still run.
        var before = (earlier?.Weeks ?? []).Where(w => !weeks.Any(n => n.StartDate == w.StartDate));
        return new(until, [.. before.Concat(weeks).OrderBy(w => w.StartDate)]);
    }

    /// <summary>Without the kept days still ahead, which follow the plan again.</summary>
    public PastTraining Released() => KeptFrom is not { } kept ? this
        : new(kept, [.. Weeks.Where(w => w.StartDate < kept).Select(w => w with { Sessions = [.. w.Sessions.Where(s => s.Date < kept)] })]);

    /// <summary>Puts the kept days still ahead into a freshly generated plan, for the runner's breaks to be laid over.</summary>
    public TrainingPlan LayKept(TrainingPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (KeptFrom is not { } kept) return plan;
        var until = RebuiltFrom < Until ? RebuiltFrom.Value : Until;
        return plan with
        {
            Weeks = [.. plan.Weeks.Select(week => Weeks.FirstOrDefault(w => w.StartDate == week.StartDate && w.StartDate.AddDays(7) > kept) is not { } past ? week : week with
            {
                Sessions = [.. week.Sessions.Where(s => s.Date < kept), .. past.Sessions.Where(s => s.Date >= kept && s.Date < until), .. week.Sessions.Where(s => s.Date >= kept && s.Date >= until)],
            })],
        };
    }

    /// <summary>Everything before this day shows exactly as it's stored. A break or rebuild since has the say from its first day on.</summary>
    private DateOnly StandsUntil(IReadOnlyList<TrainingBreak> breaks)
    {
        if (KeptFrom is not { } kept) return Until;
        // A level never changes in the days a break covers or eases, so one that reaches the kept days was planned since.
        var first = breaks.Where(b => b.From < Until && (b.Back.AddDays(TrainingBreaks.For(b, breaks).EasyDays) > KeptOn || b.EnteredOn >= Until.AddDays(-7)))
            .Select(b => b.From).Append(RebuiltFrom ?? Until).Append(Until).Min();
        return first > kept ? first : kept;
    }

    /// <summary>Lays the past over a plan rebuilt from newer answers. Days still to come are the new plan's.</summary>
    /// <param name="keepEarlier">
    /// Keep finished weeks from before the plan's new first week too. A race moved for a break can push a full-length plan's
    /// start later, but the runner has already run those weeks.
    /// </param>
    /// <param name="breaks">The breaks already laid over the plan, on top of <see cref="LayKept"/>.</param>
    public TrainingPlan Apply(TrainingPlan plan, bool keepEarlier = false, IReadOnlyList<TrainingBreak>? breaks = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var until = StandsUntil(breaks ?? []);
        if (keepEarlier && Weeks.Where(w => w.StartDate < plan.Weeks[0].StartDate && w.StartDate.AddDays(7) <= until).ToList() is { Count: > 0 } earlier)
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
                : week.StartDate.AddDays(7) <= until ? past with { Number = week.Number }
                : week with { Sessions = [.. past.Sessions.Where(s => s.Date < until), .. week.Sessions.Where(s => s.Date >= until)] })],
        };
    }
}
