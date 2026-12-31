using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Activities;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.Plans;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.CheckIns;

/// <summary>
/// "This was Tuesday's run": the runner says a recording from a day without a planned run was the one planned on
/// <paramref name="Date"/>. The plan shows it on the day it was run (<see cref="RunOnAnotherDay"/>), ticked with that recording.
/// </summary>
public sealed record MatchRunCommand(Guid PlanId, Guid ActivityId, DateOnly Date, SessionType SessionType) : IRequest<CheckInDto>;

internal sealed class MatchRunHandler(IApplicationDbContext db, CurrentRunner current, RunMatcher matcher, TimeProvider time) : IRequestHandler<MatchRunCommand, CheckInDto>
{
    public async Task<CheckInDto> Handle(MatchRunCommand request, CancellationToken cancellationToken)
    {
        var saved = await OwnPlan.FindAsync(db, current, request.PlanId, cancellationToken);
        if (saved.Status != SavedPlanStatus.Active) throw new ConflictException("plan_archived", "Only your current plan can change.");
        var activity = await db.Activities.AsNoTracking().Visible(time.GetUtcNow())
            .SingleOrDefaultAsync(a => a.Id == request.ActivityId && a.RunnerId == saved.RunnerId && a.Kind != ActivityKind.Other, cancellationToken)
            ?? throw new NotFoundException("Activity", request.ActivityId.ToString());
        var ran = activity.LocalDate;
        var logged = await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == saved.Id && (c.ActivityId == activity.Id || (!c.IsAdditional && (c.Date == request.Date || c.Date == ran))))
            .ToListAsync(cancellationToken);
        if (logged.Any(c => c.ActivityId == activity.Id))
            throw new ConflictException("run_already_logged", "That recording is already logged. Change or remove its existing entry first.");
        // Moving a run that's been answered would leave its answer behind on a day without it.
        if (logged.Count > 0)
            throw new ConflictException("run_day_logged", "One of those days is already logged. Remove that entry first, then match this run.");

        var session = await matcher.MatchAsync(saved, activity, request.Date, request.SessionType, cancellationToken);
        var checkIn = SessionCheckIn.Create(saved.Id, ran, request.SessionType, new CheckInAnswers(CheckInStatus.Done, null, PainLevel.None, null, null, null, null, ActivityId: activity.Id));
        checkIn.RememberPrescription(session.DistanceKm);
        db.SessionCheckIns.Add(checkIn);
        await matcher.SaveAsync(saved, request.Date > ran ? request.Date : ran, cancellationToken);
        return CheckInDto.From(checkIn);
    }
}

/// <summary>Puts a planned run on the day it was really run, and back. Every recording it touches is compared with what the plan has on its day now.</summary>
internal sealed class RunMatcher(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, TimeProvider time)
{
    /// <summary>Shows the session on the day of <paramref name="activity"/> and returns it. Doesn't save.</summary>
    public async Task<PlannedSession> MatchAsync(SavedPlan saved, Activity activity, DateOnly planned, SessionType type, CancellationToken cancellationToken)
    {
        var (today, calls) = await ReadAsync(saved, cancellationToken);
        db.SavedPlans.Attach(saved);
        // At the paces of the week it was planned in, not today's.
        var run = RunOnAnotherDay.Of(builder.BuildPlan(saved, calls, paceDate: planned), today, planned, type, activity.LocalDate, saved.Adjustments);
        saved.PutOnDayRun(run);
        await CompareAsync(saved, builder.BuildPlan(saved, calls, paceDate: planned), a => a.Id == activity.Id || a.LocalDate == planned, cancellationToken);
        return run.Session;
    }

    /// <summary>
    /// Saves after <paramref name="removed"/> was taken back. A run that was put on that day returns to where it was planned,
    /// unless another run has taken that day since: then only the tick goes.
    /// </summary>
    public async Task TakeBackAsync(SavedPlan saved, SessionCheckIn removed, CancellationToken cancellationToken)
    {
        if (saved.Status == SavedPlanStatus.Active && saved.RanElsewhere.LastOrDefault(r => r.Ran == removed.Date && r.Session.Type == removed.SessionType) is { } run)
        {
            var (_, calls) = await ReadAsync(saved, cancellationToken);
            db.SavedPlans.Attach(saved);
            saved.TakeOffDayRun(run);
            var plan = builder.BuildPlan(saved, calls, paceDate: run.Planned);
            // Where it goes back to: the day it had been moved to, unless that move is gone.
            var home = saved.Adjustments.Any(r => r.MovedFrom == run.Written && r.Date == run.Planned) ? run.Planned : run.Written;
            if (saved.RanElsewhere.Any(r => r.Ran == home)
                || plan.Weeks.SelectMany(w => w.Sessions).Count(s => s.Date == home && SessionCheckIn.IsCheckable(s.Type)) > 1)
            {
                saved.PutOnDayRun(run);
            }
            else
            {
                await CompareAsync(saved, plan, a => a.Id == removed.ActivityId || a.LocalDate == run.Planned || a.LocalDate == run.Ran, cancellationToken);
                await SaveAsync(saved, run.Planned > run.Ran ? run.Planned : run.Ran, cancellationToken);
                return;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Saves, and keeps a private coach's open suggestion for a later week: only days up to <paramref name="lastDay"/> changed.</summary>
    public async Task SaveAsync(SavedPlan saved, DateOnly lastDay, CancellationToken cancellationToken)
    {
        var before = Convert.ToBase64String(saved.Version);
        await db.SaveChangesAsync(cancellationToken);
        if (saved.Prescription is null) return;
        var latest = await db.PersonalCoachWeeks.Where(w => w.RunnerId == saved.RunnerId && w.SavedPlanId == saved.Id && w.Status == PersonalCoachWeekStatus.Done)
            .OrderByDescending(w => w.WeekStart).FirstOrDefaultAsync(cancellationToken);
        if (latest?.StillStands(before, Convert.ToBase64String(saved.Version), lastDay) == true) await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<(DateOnly Today, IReadOnlyList<CoachDecision> Calls)> ReadAsync(SavedPlan saved, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken) ?? throw new NotFoundException("Runner", "me");
        return (CoachCalls.LocalToday(runner, time), await CoachCalls.ForAsync(db, saved.Id, cancellationToken));
    }

    private async Task CompareAsync(SavedPlan saved, TrainingPlan plan, Expression<Func<Activity, bool>> touched, CancellationToken cancellationToken)
    {
        foreach (var run in await db.Activities.Where(a => a.RunnerId == saved.RunnerId && a.Kind != ActivityKind.Other).Where(touched).ToListAsync(cancellationToken))
            run.MatchTo(PlannedSessionMatch.Pick(ActivityImporter.PlannedOn(saved.Name, plan, run.LocalDate), run.DistanceKm));
    }
}
