using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Domain.Activities;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.PersonalCoach;

/// <summary>
/// Which private plan the runner was on, day by day. A run belongs to the plan that was current when it was run, so
/// changing plans never turns a finished run into an unplanned one, or a new plan's dates into missed runs.
/// </summary>
internal sealed class PlanHistory
{
    private readonly SavedPlan active;
    private readonly IReadOnlyList<SavedPlan> earlier;
    private readonly TimeZoneInfo zone;
    private readonly Dictionary<DateOnly, DateTimeOffset> firstRuns;

    private PlanHistory(SavedPlan active, IReadOnlyList<SavedPlan> earlier, TimeZoneInfo zone, Dictionary<DateOnly, DateTimeOffset> firstRuns)
    {
        this.active = active;
        this.earlier = earlier;
        this.zone = zone;
        this.firstRuns = firstRuns;
    }

    /// <param name="recordings">The runs whose start time is known: on the day a plan was replaced, they tell which plan it was run on.</param>
    public static async Task<PlanHistory> LoadAsync(IApplicationDbContext db, SavedPlan active, DateOnly from, TimeZoneInfo zone,
        IEnumerable<ActivityRecording> recordings, CancellationToken cancellationToken)
    {
        var start = TimeProviderExtensions.FromLocal(from.ToDateTime(TimeOnly.MinValue), zone);
        var replaced = await db.SavedPlans.AsNoTracking()
            .Where(p => p.RunnerId == active.RunnerId && p.Id != active.Id && p.Status != SavedPlanStatus.Active && p.UpdatedAt >= start)
            .ToListAsync(cancellationToken);
        var firstRuns = recordings.GroupBy(r => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.StartedAt, zone).Date))
            .ToDictionary(g => g.Key, g => g.Min(r => r.StartedAt));
        return new(active, [.. replaced.Where(p => p.Prescription is not null).OrderByDescending(p => p.CreatedAt)], zone, firstRuns);
    }

    /// <summary>The plans whose check-ins may count: only on the days each was current.</summary>
    public IReadOnlyList<Guid> PlanIds => [active.Id, .. earlier.Select(p => p.Id)];

    /// <summary>Replaced private plans, newest first.</summary>
    public IReadOnlyList<SavedPlan> Earlier => earlier;

    /// <summary>
    /// The plan that was current when the day's first run started, or at the start of a day without one. An earlier plan was
    /// current from when it was saved until it was archived; days no earlier plan covers belong to today's plan, as before.
    /// </summary>
    public SavedPlan On(DateOnly date)
    {
        if (earlier.Count == 0) return active;
        var at = firstRuns.TryGetValue(date, out var run) ? run : TimeProviderExtensions.FromLocal(date.ToDateTime(TimeOnly.MinValue), zone);
        var then = earlier.FirstOrDefault(p => p.CreatedAt <= at && at < p.UpdatedAt);
        return then is null || (active.CreatedAt > then.CreatedAt && active.CreatedAt <= at) ? active : then;
    }

    public bool ChangedBetween(DateOnly first, DateOnly last) => Days(first, last).Any(d => On(d).Id != active.Id);

    /// <summary>
    /// What was planned on each day, by the plan of that day, with a moved run on the day it moved to or was done. Null when the
    /// runner has only had this plan and moved nothing.
    /// </summary>
    public IReadOnlyList<PrivateSession>? Sessions(DateOnly first, DateOnly last) => ChangedBetween(first, last)
        || active.Adjustments.Any(r => r.MovedFrom is { } from && ((r.Date >= first && r.Date <= last) || (from >= first && from <= last)))
        || active.RanElsewhere.Any(r => (r.Ran >= first && r.Ran <= last) || (r.Written >= first && r.Written <= last))
        ? [.. Days(first, last).SelectMany(d => On(d).PrescriptionAsRun!.Sessions.Where(s => s.Date == d))] : null;

    /// <summary>The day was run on an earlier plan that had already started.</summary>
    public bool OnEarlierPlan(DateOnly date) => On(date) is var plan && plan.Id != active.Id && !(date < plan.Inputs.PlanFrom);

    private static IEnumerable<DateOnly> Days(DateOnly first, DateOnly last)
    {
        for (var day = first; day <= last; day = day.AddDays(1)) yield return day;
    }
}
