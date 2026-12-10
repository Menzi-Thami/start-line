using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.PrivateCoachPilot;

internal static class PrivateCoachPolicy
{
    public static PrivateCoachReadiness Assess(SavedPlan saved, IReadOnlyList<SessionCheckIn> feedback,
        DateOnly today, IReadOnlySet<DateOnly> protectedDates, TrainingPlan plan)
    {
        var blocked = new HashSet<DateOnly>();
        for (var i = 0; i < plan.Weeks.Count; i++)
        {
            var week = plan.Weeks[i];
            var previous = i > 0 ? plan.Weeks[i - 1] : null;
            var currentKm = week.Sessions.Where(s => s.Type != SessionType.Race).Sum(s => s.DistanceKm);
            var previousKm = previous?.Sessions.Where(s => s.Type != SessionType.Race).Sum(s => s.DistanceKm) ?? 0;
            if (week.IsCutback || week.Phase is TrainingPhase.Taper or TrainingPhase.RaceWeek
                || previous is not null && previous.StartDate >= plan.StartDate && previousKm > 0 && currentKm > previousKm * 1.10 + .01)
                for (var date = week.StartDate; date < week.StartDate.AddDays(7); date = date.AddDays(1)) blocked.Add(date);
        }
        return PrivateCoachReadiness.Assess(saved.Prescription!, saved.WrittenForPilot(), feedback, today, protectedDates, blocked,
            saved.PilotRevisions.SelectMany(r => r.EvidenceIds).ToHashSet());
    }
}
