using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.Coaching;

/// <summary>The time trials a private plan asked for lately, and those of the plan it replaced: a new upload starts after them.</summary>
internal static class PlannedTimeTrials
{
    public static async Task<IReadOnlyList<PlannedTimeTrial>> ForAsync(IApplicationDbContext db, SavedPlan saved, DateOnly today, CancellationToken cancellationToken)
    {
        if (saved.Prescription is not { Sessions: { Count: > 0 } sessions }) return [];
        var from = today.AddDays(-PrivateTrainingOutlook.EvidenceWindowDays);
        var until = today.AddDays(PlannedTimeTrial.NearbyDays);
        var own = PlannedTimeTrial.Of(saved, from, until);
        var starts = sessions.Min(s => s.Date);
        if (starts <= from) return own;
        var timeZone = await db.Runners.AsNoTracking().Where(r => r.Id == saved.RunnerId).Select(r => r.TimeZone).SingleAsync(cancellationToken);
        var plans = await PlanHistory.LoadAsync(db, saved, from, TimeProviderExtensions.ZoneOf(timeZone), [], cancellationToken);
        var hard = saved.PrescriptionAsRun!.Sessions.Where(s => PrivatePrescription.IsHard(s) && !s.IsTimeTrial).Select(s => s.Date).ToHashSet();
        // The same trial can be in both plans. Only one the current plan doesn't have comes from an earlier one, and only when
        // the runner was on that plan the day it was for.
        var earlier = plans.Earlier.SelectMany(p => PlannedTimeTrial.Of(p, from, until).Select(t => (Plan: p, Trial: t)))
            .Where(t => plans.On(t.Trial.Date).Id == t.Plan.Id)
            .Where(t => !own.Any(o => Math.Abs(o.PlannedOn.DayNumber - t.Trial.PlannedOn.DayNumber) <= PlannedTimeTrial.NearbyDays))
            .DistinctBy(t => t.Trial.PlannedOn).ToList();
        if (earlier.Count == 0) return own;
        var ids = earlier.Select(t => t.Plan.Id).ToHashSet();
        var checkIns = await db.SessionCheckIns.AsNoTracking().Where(c => ids.Contains(c.SavedPlanId) && c.Date >= from && c.Date <= today).ToListAsync(cancellationToken);
        return [.. earlier.Select(t => t.Trial with
        {
            HardDays = t.Trial.HardDays.Concat(hard).ToHashSet(),
            CheckIns = [.. checkIns.Where(c => c.SavedPlanId == t.Plan.Id && Math.Abs(c.Date.DayNumber - t.Trial.Date.DayNumber) <= PlannedTimeTrial.NearbyDays)],
            Feedback = t.Plan.PilotRecordingFeedback,
        }).Concat(own).OrderBy(t => t.Date)];
    }
}
