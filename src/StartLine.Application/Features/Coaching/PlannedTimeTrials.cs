using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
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
        var earlier = await db.SavedPlans.AsNoTracking()
            .Where(p => p.RunnerId == saved.RunnerId && p.Id != saved.Id && p.Status != SavedPlanStatus.Active && p.Prescription != null && p.CreatedAt < saved.CreatedAt)
            .OrderByDescending(p => p.CreatedAt).Take(3).ToListAsync(cancellationToken);
        // The same trial can be in both plans. Only one the current plan doesn't have comes from an earlier one.
        return [.. earlier.SelectMany(p => PlannedTimeTrial.Of(p, from, until)).Where(t => t.PlannedOn < starts || t.Date <= starts)
            .Where(t => !own.Any(o => Math.Abs(o.PlannedOn.DayNumber - t.PlannedOn.DayNumber) <= PlannedTimeTrial.NearbyDays))
            .DistinctBy(t => t.PlannedOn).Concat(own).OrderBy(t => t.Date)];
    }
}
