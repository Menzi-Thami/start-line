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
public sealed record PerformanceOutlookDto(
    TimeSpan? RaceAim, PrivateTrainingOutlook Outlook, int Runs, int StravaRuns, double LongestRunKm, double? TypicalWeeklyKm, DateTimeOffset? ExpiresAt,
    GoalVerdict RaceAimVerdict = GoalVerdict.NotAssessed);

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
        var race = saved.Status == SavedPlanStatus.Active && saved.Inputs.RaceSlug is { } slug ? catalogue.FindBySlug(slug) : null;
        var raceKm = race?.Distance.Kilometres ?? saved.Inputs.DistanceKm ?? 0;
        var observed = await ObservedAsync(db, saved, raceKm, today, now, cancellationToken);
        var outlook = PrivateObservedTraining.WithContext(
            PrivateTrainingOutlook.AssessObservations(raceKm, (int)saved.Inputs.GoalTime.TotalSeconds, today, observed.Results), observed.Training, raceKm);
        var training = observed.Training;
        return new(saved.RaceAim, outlook, training.Runs, training.StravaRuns, training.LongestRunKm,
            training.CompleteWeeks == 0 ? null : training.TypicalWeeklyKm, training.ExpiresAt, outlook.VerdictOn(saved.RaceAim));
    }

    /// <summary>Everything the runner can see about their own recent running, synced runs included. For showing only: never for changing a plan.</summary>
    internal static async Task<PrivateObservedEvidence> ObservedAsync(IApplicationDbContext db, SavedPlan saved, double raceKm, DateOnly today, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var from = today.AddDays(-PrivateObservedTraining.WindowDays);
        var checkIns = await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == saved.Id && c.Date >= from && c.Date <= today).ToListAsync(cancellationToken);
        var runs = await db.Activities.AsNoTracking().Visible(now).Include(a => a.Splits)
            .Where(a => a.RunnerId == saved.RunnerId && a.LocalDate >= from && a.LocalDate <= today).ToListAsync(cancellationToken);
        var history = await RunnerHistory.PreviousAsync(db, saved.RunnerId, saved.Id, from, today, cancellationToken);
        return PrivateObservedTraining.Assess(raceKm, today, now, runs, checkIns, saved.PilotRecordingFeedback, [], history,
            await PlannedTimeTrials.ForAsync(db, saved, today, cancellationToken));
    }
}

/// <summary>Sets the finish the runner dreams of, or clears it with null. Training stays as it is.</summary>
public sealed record SetRaceAimCommand(Guid PlanId, TimeSpan? Aim, TimeSpan? TrainFrom = null, string? Stamp = null) : IRequest<RaceAimDto>;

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
        var trials = await PlannedTimeTrials.ForAsync(db, saved, today, cancellationToken);
        if (uploads.Count > 0 || trials.Count > 0)
        {
            var observed = PrivateObservedTraining.Assess(saved.Inputs.DistanceKm!.Value, today, now,
                uploads, entries, saved.PilotRecordingFeedback, saved.Prescription!.Sessions, trials: trials);
            results.AddRange(observed.Results);
        }

        var usable = results.Where(r => r.Date >= from && r.Date <= today
            // A time trial stands on its time, even on a bad day. It just never supports faster training then.
            && (r.Trial || !entries.Any(c => c.Date == r.Date && (c.Pain != PainLevel.None || c.Ill || c.Cramps)))
            && r.DistanceKm >= minimumKm && r.DistanceKm <= PrivateTrainingOutlook.MaximumRaceKm
            && r.ElapsedSeconds / r.DistanceKm is >= PrivateTrainingOutlook.MinimumSecondsPerKm and <= PrivateTrainingOutlook.MaximumSecondsPerKm).ToList();
        // A time trial was run to be measured. Efforts found in ordinary runs only say what the runner can do at least, so they
        // don't dilute it; a later race or result they entered still counts.
        if (usable.Where(r => r.Trial && !r.Hurt).Select(r => (DateOnly?)r.Date).Max() is { } tested)
            usable.RemoveAll(r => !r.Trial && (r.Detected || r.Date < tested));
        return usable.OrderByDescending(r => r.Date).ThenByDescending(r => r.Trial).ThenByDescending(r => r.Effort).ThenByDescending(r => r.DistanceKm).ThenBy(r => r.Id)
            .DistinctBy(r => r.Date).Take(3).ToArray();
    }
}

/// <param name="Stamp">From the preview: the plan the runner looked at. Training changes only while it's still that plan.</param>
public sealed record RaceAimDto(TimeSpan? Aim, TimeSpan? TrainFrom = null, string? Stamp = null);

/// <summary>What training for a target would change in a private marathon plan. Saves nothing.</summary>
public sealed record PreviewRaceAimQuery(Guid PlanId, TimeSpan? Aim, TimeSpan? TrainFrom) : IRequest<RaceAimPreviewDto>;

/// <param name="Notes">What the runner should know before choosing it, in plain words. Often empty.</param>
public sealed record RaceAimPreviewDto(TrainingPlanDto Plan, IReadOnlyList<string> Notes, string Stamp);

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
        if (request.Stamp is { } stamp && stamp != Convert.ToBase64String(saved.Version)) throw Changed();
        saved.SetRaceAim(RaceTarget.Rounded(request.Aim));
        if (request.TrainFrom is { } expected)
            await RaceTarget.TrainAsync(db, builder, saved, expected, CoachCalls.LocalToday(runner, time), time.GetUtcNow(), cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Changed();
        }
        return new(saved.RaceAim);
    }

    private static ConflictException Changed() => new("plan_changed", "Your plan changed. Refresh it before saving the goal again.");
}

internal sealed class PreviewRaceAimHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, TimeProvider time) : IRequestHandler<PreviewRaceAimQuery, RaceAimPreviewDto>
{
    public async Task<RaceAimPreviewDto> Handle(PreviewRaceAimQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireAsync(cancellationToken);
        // Untracked, so the same code that saves a target can show it without saving anything.
        var saved = await db.SavedPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == request.PlanId && p.RunnerId == runner.Id, cancellationToken)
            ?? throw new NotFoundException("Saved plan", request.PlanId.ToString());
        if (request.Aim is null || request.TrainFrom is not { } expected) throw new Domain.Common.DomainException("Choose the finish time you want to train for.");
        var today = CoachCalls.LocalToday(runner, time);
        var stamp = Convert.ToBase64String(saved.Version);
        saved.SetRaceAim(RaceTarget.Rounded(request.Aim));
        var change = await RaceTarget.TrainAsync(db, builder, saved, expected, today, time.GetUtcNow(), cancellationToken);
        // The estimate the runner sees next to their target: from a time trial when there is one, or else from all their results.
        var (raceKm, goal) = (saved.Inputs.DistanceKm!.Value, (int)saved.Inputs.GoalTime.TotalSeconds);
        var observed = await GetPerformanceOutlookHandler.ObservedAsync(db, saved, raceKm, today, time.GetUtcNow(), cancellationToken);
        var entered = saved.PilotBenchmarks.Select(b => new PrivateOutlookObservation(b.Id, b.Date, b.DistanceKm, b.ElapsedSeconds, b.Effort, b.Kind));
        var estimate = observed.LatestTrial is { } trial ? TimeTrialRead.Of(trial, raceKm, goal, today).EstimatedRaceSeconds
            : PrivateTrainingOutlook.AssessObservations(raceKm, goal, today, [.. entered, .. observed.Results]).CentralSeconds;
        return new(builder.Build(saved, adjustments: saved.Adjustments, paceDate: today), RaceTarget.Notes(change, goal, estimate), stamp);
    }
}

/// <summary>The one way a runner's target changes their training, whether it's previewed or saved.</summary>
internal static class RaceTarget
{
    public static TimeSpan? Rounded(TimeSpan? aim) => aim is { } time ? TimeSpan.FromSeconds(Math.Round(time.TotalSeconds)) : null;

    public static async Task<GoalChange> TrainAsync(IApplicationDbContext db, PlanBuilder builder, SavedPlan saved, TimeSpan expected, DateOnly today,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var blocked = PersonalCoachRunner.ProtectedDates(saved);
        blocked.UnionWith(await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == saved.Id && c.Date > today).Select(c => c.Date).ToListAsync(cancellationToken));
        PrivateOutlookObservation[] evidence = [];
        if (saved.Prescription is not null && saved.Inputs.RaceDate < today.AddDays(42) && saved.RaceAim <= expected)
            evidence = await WorkoutEvidence.RecentAsync(db, saved, today, now, true, cancellationToken, 10);
        var change = saved.TrainForRaceAim(expected, today, blocked, evidence);
        var baseline = builder.BuildPlan(SavedPlanMapping.ToQuery(saved));
        saved.Prescription!.Validate(baseline, baseline.StartDate);
        return change;
    }

    public static IReadOnlyList<string> Notes(GoalChange change, int goalSeconds, int? estimate)
    {
        var notes = new List<string>();
        if (TimeTrialRead.ReachOf(goalSeconds, estimate) is var reach and (TimeTrialReach.Stretch or TimeTrialReach.Beyond))
        {
            var time = TimeSpan.FromSeconds(estimate!.Value).ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
            notes.Add(reach == TimeTrialReach.Stretch
                ? $"Your recent results point to about {time}, so this target is a stretch."
                : $"Your recent results point to about {time}, so this target is beyond them for now. You can still train for it.");
        }

        if (change.Limited)
            notes.Add(change.WantedSpeed > 0
                ? FormattableString.Invariant($"This target needs tempo runs about {change.WantedSpeed} seconds per km faster. They move {change.Training.Speed} for now. A time trial or race can take them further.")
                : FormattableString.Invariant($"Tempo runs and intervals ease by {-change.Training.Speed} seconds per km, the most a new target changes them."));
        var race = change.Plan.Paces.FirstOrDefault(p => p.Zone == Domain.Running.PaceZone.Race);
        var tempo = change.Plan.Paces.FirstOrDefault(p => p.Zone == Domain.Running.PaceZone.Tempo);
        if (race is not null && race.FastestSecondsPerKm <= tempo?.FastestSecondsPerKm)
            notes.Add("Marathon pace would be as fast as your tempo runs. That's too fast to hold for a whole marathon, so choose a slower target.");
        return notes;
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
