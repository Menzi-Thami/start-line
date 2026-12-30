using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.Races;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Journey;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Application.Features.Journey;

/// <summary>
/// What to train for after the race just finished, with everything the next plan can take from the last one.
/// <c>Goals</c> is null when there's nothing honest to say: no finish time of the runner's own, or a race too long to predict.
/// </summary>
public sealed record NextGoalsDto(string? RaceName = null, double? DistanceKm = null, TimeSpan? FinishTime = null, DateOnly? RaceDate = null,
    NextChapterGoals? Goals = null, NextPlanDefaultsDto? Defaults = null);

/// <param name="CurrentWeeklyKm">What they recorded in an average week shortly before the race, never what the plan asked for. Null when too few runs have a distance: the runner is asked instead.</param>
/// <param name="Level">How hard the last plan was, when it had a level. Where it changed part-way through isn't carried over.</param>
public sealed record NextPlanDefaultsDto(IReadOnlyList<DayOfWeek> RunDays, DayOfWeek LongRunDay, IReadOnlyList<DayOfWeek> StrengthDays, Experience Experience, double? CurrentWeeklyKm,
    TrainingLevel? Level = null, TrainingLevel? Workouts = null);

public sealed record GetNextGoalsQuery : IRequest<NextGoalsDto>;

internal sealed class GetNextGoalsHandler(IApplicationDbContext db, CurrentRunner current, JourneyReader reader, IRaceCatalogue catalogue, TimeProvider time)
    : IRequestHandler<GetNextGoalsQuery, NextGoalsDto>
{
    /// <summary>A race longer ago than this says more about the runner then than now.</summary>
    public const int WindowDays = 90;

    public async Task<NextGoalsDto> Handle(GetNextGoalsQuery request, CancellationToken cancellationToken)
    {
        if (await current.FindAsync(cancellationToken) is not { } runner) return new();
        var today = CoachCalls.LocalToday(runner, time);
        var since = today.AddDays(-WindowDays);
        var results = await db.RaceResults.AsNoTracking()
            .Where(r => r.RunnerId == runner.Id && r.Outcome == RaceOutcome.Finished && r.FinishTime != null && r.RaceDate >= since)
            .OrderByDescending(r => r.RaceDate).ThenByDescending(r => r.UpdatedAt)
            .ToListAsync(cancellationToken);
        foreach (var result in results)
        {
            // A time read off a synced Strava run may not outlive it or steer training. An official or typed-in time is the runner's own.
            if (result.TimeKind == RaceTimeKind.RecordedElapsed
                && !await db.Activities.AsNoTracking().AnyAsync(a => a.Id == result.ActivityId && a.RunnerId == runner.Id && a.Source == ActivitySource.Upload, cancellationToken)) continue;

            var plan = result.SavedPlanId is { } planId
                ? await db.SavedPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == planId && p.RunnerId == runner.Id, cancellationToken)
                : null;
            var chapter = plan is null ? null : (await reader.ChaptersAsync(runner, plan.Id, withWeeks: false, cancellationToken)).SingleOrDefault();
            if ((result.EventDistanceKm ?? chapter?.DistanceKm ?? plan?.Inputs.DistanceKm ?? result.DistanceKm) is not { } km) continue;

            var durability = plan is null ? null : await db.CoachWeeks.AsNoTracking()
                .Where(w => w.SavedPlanId == plan.Id && w.Durability != null).OrderByDescending(w => w.WeekStart).Select(w => w.Durability).FirstOrDefaultAsync(cancellationToken);
            var goals = NextGoals.For(new(km, result.FinishTime!.Value, result.RaceDate, plan?.Inputs.Experience ?? Experience.Regular, durability ?? EnduranceStatus.Unknown), today);
            var name = !string.IsNullOrEmpty(result.EventName) ? result.EventName
                : chapter?.RaceName ?? (plan?.Inputs.RaceSlug is { } slug ? catalogue.FindBySlug(slug)?.Name : null) ?? plan?.Name;
            return new(name, km, result.FinishTime, result.RaceDate, goals, plan is null ? null : new(plan.Inputs.RunDays, plan.Inputs.LongRunDay, plan.Inputs.StrengthDays, plan.Inputs.Experience,
                chapter?.Training.RecentWeeklyKm, plan.Inputs.Level, plan.Inputs.Workouts));
        }

        return new();
    }
}
