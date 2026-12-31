using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Plans;
using StartLine.Application.Features.Races;
using StartLine.Domain.Activities;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;
using StartLine.Domain.Running;

namespace StartLine.Application.Features.Activities;

/// <summary>
/// Reads one activity file, matches it to the plan and saves it; and records runs synced from Strava the same way, so
/// both are judged alike. Shared by the single upload, the bulk import and the Strava sync, because a handler must never
/// dispatch another handler. Scoped: each saved plan is built at most once per request (or sync pass), so a batch of
/// runs from the same weeks doesn't regenerate the same plan for every file.
/// </summary>
internal sealed class ActivityImporter(IApplicationDbContext db, IActivityFileReader reader, PlanBuilder builder, IRaceCatalogue catalogue, TimeProvider time, Shoes.ShoeKeeper shoes)
{
    private readonly Dictionary<Guid, TrainingPlan> builtPlans = [];

    // Per runner: a sync pass records runs for several runners in one scope.
    private readonly Dictionary<Guid, List<SavedPlan>> activePlans = [];

    /// <summary>
    /// Throws <see cref="ValidationException"/> for a file that can't be read, <see cref="Domain.Common.DomainException"/>
    /// for one that isn't a run, and <see cref="ConflictException"/> for a duplicate or when the runner is at the limit.
    /// </summary>
    public async Task<Activity> ImportAsync(Runner runner, Stream file, CancellationToken cancellationToken, string? fileName = null)
    {
        if (await db.Activities.Visible(time.GetUtcNow()).CountAsync(a => a.RunnerId == runner.Id, cancellationToken) >= Activity.MaxPerRunner)
        {
            throw new ConflictException(LimitCode, string.Create(
                CultureInfo.InvariantCulture, $"You can keep up to {Activity.MaxPerRunner:N0} runs. Delete an old one to add another."));
        }

        var recording = reader.Read(file);
        return await KeepAsync(runner, recording, ActivityOrigin.Uploaded(fileName), cancellationToken);
    }

    internal async Task<Activity> KeepAsync(Runner runner, ActivityRecording recording, ActivityOrigin origin, CancellationToken cancellationToken)
    {
        var startedAt = recording.StartedAt.ToUniversalTime();
        var activity = await RecordAsync(runner, recording, origin, cancellationToken);

        // The same run already here (see RunMatch): exactly the same start, or a start within a couple of minutes that
        // agrees on the distance or overlaps almost entirely (a watch and a phone, a FIT file and its GPX export).
        var nearby = await db.Activities
            .Where(a => a.RunnerId == runner.Id && a.StartedAt >= startedAt - RunMatch.SameStartWithin && a.StartedAt <= startedAt + RunMatch.SameStartWithin)
            .ToListAsync(cancellationToken);
        var existing = nearby.FirstOrDefault(a => a.StartedAt == startedAt)
            ?? nearby.Where(a => RunMatch.IsSameRun(a, activity)).OrderBy(a => (a.StartedAt - startedAt).Duration()).FirstOrDefault();

        // One recording per run, chosen without asking: an upload replaces a synced copy (uploads are the runner's own and
        // are kept; a synced copy lapses), and between two uploads the one that measured more is kept. The two are never
        // merged into one record (Strava API Policy 5.4); check-ins that pointed at the replaced one follow the kept one.
        if (existing is not null && !RunMatch.IsBetterRecording(activity, existing))
        {
            throw Duplicate();
        }

        if (existing is null && origin.RecordedOnGarmin
            && await db.Activities.Visible(time.GetUtcNow()).CountAsync(a => a.RunnerId == runner.Id, cancellationToken) >= Activity.MaxPerRunner)
            throw new ConflictException(LimitCode, "Run storage is full.");

        var followed = false;
        if (existing is not null)
        {
            followed = await RelinkAsync(existing.Id, activity.Id, cancellationToken);
            db.Activities.Remove(existing);
        }

        if (!followed)
        {
            await shoes.WearDefaultAsync(runner.Id, activity, cancellationToken);
        }

        db.Activities.Add(activity);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The same file uploaded twice at once (a double tap): the unique index let only one in.
            // Anything else is a real failure: rethrow.
            db.Activities.Entry(activity).State = EntityState.Detached;
            if (existing is not null)
            {
                db.Activities.Entry(existing).State = EntityState.Unchanged;
            }

            if (await db.Activities.AsNoTracking().AnyAsync(a => a.RunnerId == runner.Id && a.StartedAt == startedAt, cancellationToken))
            {
                throw Duplicate();
            }

            throw;
        }

        return activity;
    }

    /// <summary>
    /// Works out the day a run was run in the runner's own time zone and the plan session it was meant to be, and
    /// records it. Doesn't save: the Strava sync decides whether it's new, a refresh, or already uploaded.
    /// </summary>
    public async Task<Activity> RecordAsync(Runner runner, ActivityRecording recording, ActivityOrigin origin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(recording);
        // The time zone is validated when the profile is saved, so it almost always resolves. If a time-zone database
        // ever drops an id, fall back to UTC for this one run rather than throwing: on the sync path an uncaught throw
        // would stall every runner's sync, not just this one.
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(runner.TimeZone, out var found) ? found : TimeZoneInfo.Utc;
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(recording.StartedAt.ToUniversalTime(), zone).DateTime);
        // Heart rate is kept only with the runner's separate consent (POPIA special personal information); without it
        // every reading is dropped here, before anything is worked out or stored, for uploads and synced runs alike.
        if (!runner.HeartRateConsent)
        {
            recording = recording.WithoutHeartRate();
        }

        return Activity.Record(runner.Id, recording, localDate, await PlannedOnAsync(runner.Id, localDate, cancellationToken), origin);
    }

    /// <summary>
    /// Points everything linked to a replaced recording of a run (check-ins, the pair of shoes it was worn in) at the
    /// recording that's kept. Doesn't save. True when the run was on a pair, which the kept recording now is too.
    /// </summary>
    public async Task<bool> RelinkAsync(Guid replaced, Guid kept, CancellationToken cancellationToken)
    {
        foreach (var checkIn in await db.SessionCheckIns.Where(c => c.ActivityId == replaced).ToListAsync(cancellationToken))
        {
            checkIn.RelinkActivity(replaced, kept);
        }

        return await shoes.FollowAsync(replaced, kept, cancellationToken);
    }

    public const string DuplicateCode = "activity_exists";
    public const string LimitCode = "activity_limit";

    private static ConflictException Duplicate() => new(DuplicateCode, "You've already uploaded this run.");

    /// <summary>Every run session the runner's active plans have on that day, with the pace each one asked for.</summary>
    private async Task<IReadOnlyList<PlannedSessionMatch>> PlannedOnAsync(Guid runnerId, DateOnly date, CancellationToken cancellationToken)
    {
        if (!activePlans.TryGetValue(runnerId, out var plans))
        {
            plans = await db.SavedPlans.AsNoTracking()
                .Where(p => p.RunnerId == runnerId && p.Status == SavedPlanStatus.Active)
                .ToListAsync(cancellationToken);
            activePlans[runnerId] = plans;
        }

        List<PlannedSessionMatch> planned = [];
        foreach (var plan in plans.Where(p => p.Inputs.PlanFrom <= date))
        {
            // Only plans that were running that day: a finished plan, or one whose race has left the calendar, has nothing to say.
            var raceDate = plan.Status != SavedPlanStatus.Archived && plan.Inputs.RaceSlug is { } slug
                ? catalogue.FindBySlug(slug)?.Date ?? plan.Inputs.RaceDate : plan.Inputs.RaceDate;
            if (raceDate is null || raceDate < date)
            {
                continue;
            }

            if (!builtPlans.TryGetValue(plan.Id, out var built))
            {
                built = builder.BuildPlan(plan, await CoachCalls.ForAsync(db, plan.Id, cancellationToken), plan.Adjustments, date);
                builtPlans[plan.Id] = built;
            }

            planned.AddRange(PlannedOn(plan.Name, built, date));
        }

        return planned;
    }

    /// <summary>What a plan had on that day, as a run done then is compared with it.</summary>
    internal static IEnumerable<PlannedSessionMatch> PlannedOn(string planName, TrainingPlan plan, DateOnly date)
    {
        var sessions = plan.Weeks.SelectMany(w => w.Sessions).ToList();
        var next = sessions.FirstOrDefault(s => s.Date > date && s.Type != SessionType.Strength);
        return sessions.Where(s => s.Date == date).Select(s => Snapshot(planName, s, plan, next));
    }

    private static PlannedSessionMatch Snapshot(string planName, PlannedSession session, TrainingPlan plan, PlannedSession? next)
    {
        double? Fastest(PaceZone? zone) => RangeOf(zone) is { } range ? Math.Round(range.Fastest.SecondsPerKilometre) : null;
        // A session from before the plan last changed is judged by the pace it asked for then.
        PaceRange? RangeOf(PaceZone? zone) => zone == session.Zone && session.Target is { } target ? target : zone is { } z ? plan.Paces.GetValueOrDefault(z) : null;
        double? Slowest(PaceZone? zone) => RangeOf(zone) is { } range ? Math.Round(range.Slowest.SecondsPerKilometre) : null;

        var shape = session.Shape;
        return new PlannedSessionMatch(
            planName,
            session.Type,
            session.Title,
            session.DistanceKm,
            Fastest(session.Zone),
            Slowest(session.Zone),
            session.Zone,
            shape.Shape,
            Math.Round(shape.WorkKm, 2),
            shape.WorkZone,
            Fastest(shape.WorkZone),
            Slowest(shape.WorkZone),
            shape.RepMetres,
            Fastest(PaceZone.Easy),
            Slowest(PaceZone.Easy),
            Math.Round(Pace.Of(plan.RaceDistance, plan.GoalTime).SecondsPerKilometre, 1),
            next?.Title,
            next?.Date)
        { Steps = (IReadOnlyList<SessionStep>?)session.Steps ?? [] };
    }
}
