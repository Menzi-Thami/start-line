using FluentValidation;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Activities;
using StartLine.Application.Features.CheckIns;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Application.Features.Plans;
using StartLine.Application.Features.Races;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.Coaching;

/// <summary>
/// Where the runner stands now, from the runs Taperday holds: the race time their hard efforts point to, and how much
/// they've been running. <see cref="RaceAim"/> is the finish they dream of; the outlook's goal is what the plan trains for.
/// </summary>
/// <param name="ExpiresAt">When the first synced run behind it lapses, and the outlook has to be worked out again.</param>
/// <param name="SuggestedFinishSeconds">
/// A time to offer as the next goal. Once taken it's kept with the plan, so it comes from uploads only, never from a synced run.
/// </param>
public sealed record PerformanceOutlookDto(
    TimeSpan? RaceAim, PrivateTrainingOutlook Outlook, int Runs, int StravaRuns, double LongestRunKm, double? TypicalWeeklyKm, DateTimeOffset? ExpiresAt,
    GoalVerdict RaceAimVerdict = GoalVerdict.NotAssessed, int? SuggestedFinishSeconds = null);

/// <summary>
/// The outlook for any runner's own current plan. Worked out on each read and never stored: a synced run is a 7-day cache, and
/// so is anything read from it (docs/strava-sync.md). It never changes a pace, a session or the plan's goal.
/// </summary>
public sealed record GetPerformanceOutlookQuery(Guid PlanId) : IRequest<PerformanceOutlookDto>;

internal sealed class GetPerformanceOutlookHandler(IApplicationDbContext db, CurrentRunner current, IRaceCatalogue catalogue, TimeProvider time)
    : IRequestHandler<GetPerformanceOutlookQuery, PerformanceOutlookDto>
{
    public async Task<PerformanceOutlookDto> Handle(GetPerformanceOutlookQuery request, CancellationToken cancellationToken)
    {
        var saved = await OwnPlan.FindAsync(db, current, request.PlanId, cancellationToken);
        var runner = await current.FindAsync(cancellationToken) ?? throw new NotFoundException("Runner", "me");
        var now = time.GetUtcNow();
        var today = CoachCalls.LocalToday(runner, time);
        var from = today.AddDays(-PrivateObservedTraining.WindowDays);
        var race = saved.Status == SavedPlanStatus.Active && saved.Inputs.RaceSlug is { } slug ? catalogue.FindBySlug(slug) : null;
        var raceKm = race?.Distance.Kilometres ?? saved.Inputs.DistanceKm ?? 0;
        var checkIns = await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == saved.Id && c.Date >= from && c.Date <= today).ToListAsync(cancellationToken);
        var runs = await db.Activities.AsNoTracking().Visible(now).Include(a => a.Splits)
            .Where(a => a.RunnerId == runner.Id && a.LocalDate >= from && a.LocalDate <= today).ToListAsync(cancellationToken);
        var history = await RunnerHistory.PreviousAsync(db, runner.Id, saved.Id, from, today, cancellationToken);
        (PrivateTrainingOutlook Outlook, PrivateTrainingSnapshot Training) From(IReadOnlyList<Activity> recordings)
        {
            var observed = PrivateObservedTraining.Assess(raceKm, today, now, recordings, checkIns, saved.PilotRecordingFeedback, [], history);
            return (PrivateObservedTraining.WithContext(
                PrivateTrainingOutlook.AssessObservations(raceKm, (int)saved.Inputs.GoalTime.TotalSeconds, today, observed.Results), observed.Training, raceKm), observed.Training);
        }

        var (outlook, training) = From(runs);
        var uploads = runs.Where(a => a.Source == ActivitySource.Upload).ToList();
        var own = uploads.Count == runs.Count ? outlook : From(uploads).Outlook;
        return new(saved.RaceAim, outlook, training.Runs, training.StravaRuns, training.LongestRunKm,
            training.CompleteWeeks == 0 ? null : training.TypicalWeeklyKm, training.ExpiresAt, outlook.VerdictOn(saved.RaceAim),
            own.ProjectionOnly ? null : own.CentralSeconds);
    }
}

/// <summary>Sets the finish the runner dreams of, or clears it with null. Training stays as it is.</summary>
public sealed record SetRaceAimCommand(Guid PlanId, TimeSpan? Aim, TimeSpan? TrainFrom = null) : IRequest<RaceAimDto>;

internal static class WorkoutEvidence
{
    public static async Task<PrivateOutlookObservation[]> RecentAsync(IApplicationDbContext db, SavedPlan saved, DateOnly today,
        DateTimeOffset now, bool hasUploads, CancellationToken cancellationToken, double minimumKm = PrivateTrainingOutlook.MinimumResultKm)
    {
        var from = today.AddDays(-PrivateTrainingOutlook.EvidenceWindowDays);
        var results = saved.PilotBenchmarks.Where(b => b.Effort >= PrivateTrainingOutlook.MinimumHardEffort)
            .Select(b => new PrivateOutlookObservation(b.Id, b.Date, b.DistanceKm, b.ElapsedSeconds, b.Effort, b.Kind)).ToList();
        List<Activity> uploads = !hasUploads ? [] : await db.Activities.AsNoTracking().Visible(now).Include(a => a.Splits)
            .Where(a => a.RunnerId == saved.RunnerId && a.Source == ActivitySource.Upload && a.LocalDate >= from && a.LocalDate <= today)
            .OrderByDescending(a => a.LocalDate).ThenBy(a => a.Id).Take(Activity.MaxPerRunner).ToListAsync(cancellationToken);
        var entries = await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id && c.Date >= from && c.Date <= today)
            .ToListAsync(cancellationToken);
        if (uploads.Count > 0)
        {
            var observed = PrivateObservedTraining.Assess(saved.Inputs.DistanceKm!.Value, today, now,
                uploads, entries, saved.PilotRecordingFeedback, saved.Prescription!.Sessions);
            results.AddRange(observed.Results);
        }

        return results.Where(r => r.Date >= from && r.Date <= today
            && !entries.Any(c => c.Date == r.Date && (c.Pain != PainLevel.None || c.Ill || c.Cramps))
            && r.DistanceKm >= minimumKm && r.DistanceKm <= PrivateTrainingOutlook.MaximumRaceKm
            && r.ElapsedSeconds / r.DistanceKm is >= PrivateTrainingOutlook.MinimumSecondsPerKm and <= PrivateTrainingOutlook.MaximumSecondsPerKm)
            .OrderByDescending(r => r.Date).ThenByDescending(r => r.Effort).ThenByDescending(r => r.DistanceKm).ThenBy(r => r.Id)
            .DistinctBy(r => r.Date).Take(3).ToArray();
    }
}

public sealed record RaceAimDto(TimeSpan? Aim, TimeSpan? TrainFrom = null);

internal sealed class SetRaceAimValidator : AbstractValidator<SetRaceAimCommand>
{
    public SetRaceAimValidator() => RuleFor(c => c.Aim)
        .Must(aim => aim is null || aim >= SavedPlan.FastestRaceAim && aim <= SavedPlan.SlowestRaceAim)
        .WithMessage("Choose a finish time between 10 minutes and 30 hours.");
}

internal sealed class SetRaceAimHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, TimeProvider time) : IRequestHandler<SetRaceAimCommand, RaceAimDto>
{
    public async Task<RaceAimDto> Handle(SetRaceAimCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireConsentedAsync(cancellationToken);
        var saved = await db.SavedPlans.SingleOrDefaultAsync(p => p.Id == request.PlanId && p.RunnerId == runner.Id, cancellationToken)
            ?? throw new NotFoundException("Saved plan", request.PlanId.ToString());
        saved.SetRaceAim(request.Aim is { } aim ? TimeSpan.FromSeconds(Math.Round(aim.TotalSeconds)) : null);
        if (request.TrainFrom is { } expected)
        {
            var today = CoachCalls.LocalToday(runner, time);
            var blocked = PersonalCoachRunner.ProtectedDates(saved);
            blocked.UnionWith(await db.SessionCheckIns.AsNoTracking()
                .Where(c => c.SavedPlanId == saved.Id && c.Date > today).Select(c => c.Date).ToListAsync(cancellationToken));
            PrivateOutlookObservation[] evidence = [];
            if (saved.Prescription is not null && saved.Inputs.RaceDate < today.AddDays(42) && saved.RaceAim <= expected)
                evidence = await WorkoutEvidence.RecentAsync(db, saved, today, time.GetUtcNow(), true, cancellationToken, 10);
            saved.TrainForRaceAim(expected, today, blocked, evidence);
            var baseline = builder.BuildPlan(SavedPlanMapping.ToQuery(saved));
            saved.Prescription!.Validate(baseline, baseline.StartDate);
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("plan_changed", "Your plan changed. Refresh it before saving the goal again.");
        }
        return new(saved.RaceAim);
    }
}

internal static class RunnerHistory
{
    internal static async Task<IReadOnlyList<(double Km, double Pace)>> SamplesAsync(IApplicationDbContext db, Guid runnerId,
        DateOnly today, IReadOnlyList<Activity> activities, CancellationToken cancellationToken)
    {
        var from = today.AddDays(-PrivateObservedTraining.WindowDays);
        if (!activities.Any(a => a.LocalDate >= from && a.LocalDate <= today)) return [];
        var active = await db.SavedPlans.Where(p => p.RunnerId == runnerId && p.Status == SavedPlanStatus.Active)
            .Select(p => p.Id).FirstOrDefaultAsync(cancellationToken);
        var current = await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == active && c.Date >= from && c.Date <= today).ToListAsync(cancellationToken);
        var previous = await PreviousAsync(db, runnerId, active, from, today, cancellationToken);
        return PrivateObservedTraining.PaceSamples(PrivateObservedTraining.History(current, previous, from, today),
            activities.Select(a => a.LocalDate).ToHashSet());
    }

    // Never carry an old plan's workout match, rating or provider link into today's prescription.
    internal static async Task<List<SessionCheckIn>> PreviousAsync(IApplicationDbContext db, Guid runnerId,
        Guid currentPlan, DateOnly from, DateOnly today, CancellationToken cancellationToken)
    {
        var owned = db.SavedPlans.Where(p => p.RunnerId == runnerId && p.Id != currentPlan).Select(p => p.Id);
        return await db.SessionCheckIns.AsNoTracking()
            .Where(c => owned.Contains(c.SavedPlanId) && c.Date >= from && c.Date <= today
                && c.ActivityId == null && c.DistanceKm > 0 && !c.DistanceUnreported && c.Status != CheckInStatus.Skipped)
            .ToListAsync(cancellationToken);
    }
}
