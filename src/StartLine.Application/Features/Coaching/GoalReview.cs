using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.CheckIns;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Plans;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.Coaching;

/// <summary>
/// A goal the rules suggest, with the plan it would give. Everything but the current goal is null when there's nothing to
/// offer. The token accepts exactly this preview.
/// </summary>
public sealed record GoalReviewDto(TimeSpan CurrentGoal, string? Token = null, TimeSpan? SuggestedGoal = null, TrainingPlanDto? Current = null, TrainingPlanDto? Proposed = null);

/// <summary>Previews the suggested goal, or with <paramref name="AcceptToken"/> takes it. The runner never sends a time of their own here.</summary>
public sealed record ReviewGoalCommand(Guid Id, string? AcceptToken = null) : IRequest<GoalReviewDto>;

/// <summary>When a new goal is worth interrupting a runner for. The outlook may say more in Plan; Home only asks on this.</summary>
internal static class GoalOffer
{
    public static TimeSpan? For(TrainingPlanDto plan, IReadOnlyList<CoachDecision> calls, DateOnly today)
    {
        // A rebuild asks about its own goal where it's announced, and measures it from the goal, so asking again here
        // would slow the target a little further every time the runner agreed.
        if (plan.Replan is not null || plan.Race.Date <= today) return null;
        var week = plan.Weeks.FirstOrDefault(w => w.StartDate <= today && today < w.StartDate.AddDays(7));
        if (week is null || week.Phase is TrainingPhase.Taper or TrainingPhase.RaceWeek) return null;
        if (plan.Outlook is not { SuggestedGoal: { } suggested } outlook || suggested == plan.GoalTime) return null;

        var latest = calls.Where(c => c.WeekStart <= today).MaxBy(c => c.WeekStart)?.Verdict;
        return suggested < plan.GoalTime
            ? outlook.Verdict == GoalVerdict.AheadOfGoal && latest == CoachVerdict.Thriving && !week.IsCutback ? suggested : null
            // Easy recordings alone can make a goal look out of reach. Ask only when the training has been too much as well.
            : outlook.Verdict == GoalVerdict.AtRisk && latest == CoachVerdict.Struggling ? suggested : null;
    }
}

internal sealed class ReviewGoalHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, TimeProvider time)
    : IRequestHandler<ReviewGoalCommand, GoalReviewDto>
{
    public async Task<GoalReviewDto> Handle(ReviewGoalCommand request, CancellationToken cancellationToken)
    {
        var saved = await OwnPlan.FindAsync(db, current, request.Id, cancellationToken);
        var runner = await current.FindAsync(cancellationToken) ?? throw new NotFoundException("Runner", "me");
        var today = CoachCalls.LocalToday(runner, time);
        var calls = await CoachCalls.ForAsync(db, saved.Id, cancellationToken);
        var plan = builder.Build(saved, calls, saved.Adjustments, today);
        var suggested = saved.Prescription is null && saved.Status == SavedPlanStatus.Active ? GoalOffer.For(plan, calls, today) : null;
        if (suggested is not { } goal)
        {
            return request.AcceptToken is null ? new(plan.GoalTime) : throw Changed();
        }

        var proposed = builder.Build(SavedPlanMapping.ToQuery(saved) with { GoalTime = goal }, calls, saved.Adjustments, today);
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { saved.Id, saved.Version, today, calls, goal, proposed }))));
        if (request.AcceptToken is { } accepted)
        {
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(accepted), Encoding.UTF8.GetBytes(token))) throw Changed();
            await PlanHistory.RememberPrescriptionsAsync(db, builder, saved, calls, cancellationToken);
            db.SavedPlans.Attach(saved);
            saved.Update(saved.Inputs with { GoalTime = goal });
            await db.SaveChangesAsync(cancellationToken);
        }

        return new(plan.GoalTime, token, goal, plan, proposed);
    }

    private static ConflictException Changed() => new("goal_changed", "Your running or plan has changed. Review your goal again before updating it.");
}
