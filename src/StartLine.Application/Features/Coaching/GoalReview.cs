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

/// <summary>Previews the suggested goal, or with <paramref name="AcceptToken"/> takes it, or says no to it for good. A chosen finish limit can also be previewed and accepted.</summary>
public sealed record ReviewGoalCommand(Guid Id, string? AcceptToken = null, bool Decline = false, TimeSpan? ChosenAim = null) : IRequest<GoalReviewDto>;

/// <summary>When a new goal is worth interrupting a runner for. The outlook may say more in Plan; Home only asks on this.</summary>
internal static class GoalOffer
{
    public static TimeSpan? For(TrainingPlanDto plan, IReadOnlyList<CoachDecision> calls, DateOnly today)
    {
        // A rebuild asks about its own slower goal where it's announced, so Home doesn't ask the same thing twice.
        if (plan.Race.Date <= today || (plan.Replan is not null && plan.SuggestedGoal > plan.GoalTime)) return null;
        var week = plan.Weeks.FirstOrDefault(w => w.StartDate <= today && today < w.StartDate.AddDays(7));
        if (week is null || week.Phase is TrainingPhase.Taper or TrainingPhase.RaceWeek) return null;
        if (plan.Outlook is not { SuggestedGoal: { } suggested } outlook || suggested == plan.GoalTime) return null;

        var made = calls.Where(c => c.WeekStart <= today).OrderBy(c => c.WeekStart).ToList();
        return suggested < plan.GoalTime
            ? outlook.Verdict == GoalVerdict.AheadOfGoal && StrongWeeks.Enough(made) && !week.IsCutback ? suggested : null
            // Easy recordings alone can make a goal look out of reach. Ask only when the training has been too much as well.
            : outlook.Verdict == GoalVerdict.AtRisk && made.LastOrDefault()?.Verdict == CoachVerdict.Struggling ? suggested : null;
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
        var eligible = saved.Prescription is null && saved.Status == SavedPlanStatus.Active && plan.Race.Date > today;
        var aim = request.ChosenAim;
        if (aim is { } chosen && (!eligible || request.Decline || chosen < SavedPlan.FastestRaceAim || chosen > SavedPlan.SlowestRaceAim || chosen.Ticks % TimeSpan.TicksPerSecond != 0))
            throw Changed();

        var suggested = aim is { } limit ? limit - TimeSpan.FromSeconds(1) : eligible ? GoalOffer.For(plan, calls, today) : null;
        if (suggested is not { } goal || (aim is null && saved.HasDeclined(goal)))
        {
            return request.AcceptToken is null ? new(plan.GoalTime) : throw Changed();
        }

        if (aim is not null && Math.Abs(plan.Race.DistanceKm - 42.195) <= 0.1 && goal < plan.GoalTime
            && plan.Race.Date < today.AddDays(42)
            && (plan.Race.Date < today.AddDays(28) || GoalOffer.For(plan, calls, today) is not { } supported || goal < supported))
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["chosenAim"] = ["With four to six weeks left, choose a time supported by your weekly coach. Faster goals close inside four weeks."]
            });

        // The rule every other goal follows, so the plan can still be edited afterwards.
        if (aim is not null && !GoalTimeRules.IsPlausible(plan.Race.DistanceKm, goal))
            throw new ValidationException(new Dictionary<string, string[]> { ["chosenAim"] = [GoalTimeRules.Message] });

        // The days a change of level kept ahead stay, unless there was no full week for the change to start from.
        var release = saved.Inputs.LevelFrom is null;
        var past = await PlanHistory.PastAsync(db, builder, saved, calls, today, cancellationToken, release);
        var proposed = builder.Build(SavedPlanMapping.ToQuery(saved) with { GoalTime = goal }, calls, saved.Adjustments, today, past, saved.Breaks, saved.RanElsewhere);
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { saved.Id, saved.Version, today, calls, aim, goal, proposed }))));
        if (request.AcceptToken is { } accepted)
        {
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(accepted), Encoding.UTF8.GetBytes(token))) throw Changed();
            if (request.Decline)
            {
                db.SavedPlans.Attach(saved);
                saved.DeclineGoal(goal);
                await db.SaveChangesAsync(cancellationToken);
                return new(plan.GoalTime);
            }

            db.SavedPlans.Attach(saved);
            await PlanHistory.RememberAsync(db, builder, saved, calls, today, cancellationToken, release);
            saved.Update(saved.Inputs.WithGoal(goal));
            if (aim.HasValue) saved.SetRaceAim(aim);
            await db.SaveChangesAsync(cancellationToken);
        }

        return new(plan.GoalTime, token, goal, plan, proposed);
    }

    private static ConflictException Changed() => new("goal_changed", "Your running or plan has changed. Review your goal again before updating it.");
}
