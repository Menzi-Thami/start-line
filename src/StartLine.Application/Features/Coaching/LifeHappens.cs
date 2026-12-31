using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.CheckIns;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Plans;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.Coaching;

/// <summary>A Life Happens preview: the changes, the safe days for a move, and the plan as it would be.</summary>
public sealed record LifeProposalDto(string Token, IReadOnlyList<SessionRevision> Changes, IReadOnlyList<DateOnly> MoveTargets, TrainingPlanDto Proposed);

/// <summary>
/// Previews what a situation would change on the runner's current plan, or with <paramref name="AcceptToken"/> applies
/// exactly the preview they saw. Nothing changes without that token, and a changed plan or new check-in asks for a new preview.
/// </summary>
public sealed record LifeHappensCommand(Guid Id, LifeChange Change, string? AcceptToken = null) : IRequest<LifeProposalDto>;

internal sealed class LifeHappensHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, TimeProvider time)
    : IRequestHandler<LifeHappensCommand, LifeProposalDto>
{
    public async Task<LifeProposalDto> Handle(LifeHappensCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request.Change);
        var saved = await OwnPlan.FindAsync(db, current, request.Id, cancellationToken);
        if (saved.Prescription is not null && request.Change.Situation == LifeSituation.MissedRun)
            throw new ConflictException("private_catchup_unsupported", "Private prescriptions do not make up missed runs. Let it go, or preview an easier remaining week.");
        var runner = await current.FindAsync(cancellationToken) ?? throw new NotFoundException("Runner", "me");
        if (saved.Status != SavedPlanStatus.Active) throw new ConflictException("plan_archived", "Only your current plan can change.");
        var today = CoachCalls.LocalToday(runner, time);
        // A second move of the same workout replaces the destination. Its original rest must
        // be the only other upcoming change, so swaps and unrelated edits cannot be combined.
        var existingMove = request.Change.Situation == LifeSituation.MoveRun
            ? saved.Adjustments.FirstOrDefault(r => r.Date == request.Change.Date && r.MovedFrom is not null)
            : null;
        var retarget = existingMove?.MovedFrom is { } origin && origin >= today
            && saved.Adjustments.All(r => r.Date < today || r == existingMove
                || (r.Date == origin && r.MovedFrom is null && r.EasyKm is null));
        if (saved.Prescription is not null && !retarget && saved.Adjustments.Any(r => r.Date >= today)
            && (saved.Adjustments.Any(r => r.MovedFrom is not null && r.Date >= today)
                || request.Change.Situation is LifeSituation.MoveRun or LifeSituation.MoveLongRun or LifeSituation.SwapRuns))
            throw new ConflictException("private_move_restore_required", "Restore upcoming run changes before moving or changing moved runs. Combining these adjustments is not supported for private prescriptions.");
        var calls = await CoachCalls.ForAsync(db, saved.Id, cancellationToken);
        var plan = saved.AsRun(Domain.Plans.RemainingWeek.Apply(builder.BuildPlan(saved, calls, paceDate: today, original: true), saved.Adjustments));
        var from = today.AddDays(-7);
        var entries = await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == saved.Id && c.Date >= from && c.Date < today.AddDays(Domain.Plans.LifeHappens.HorizonDays))
            .OrderBy(c => c.Id).ToListAsync(cancellationToken);
        var proposal = Domain.Plans.LifeHappens.Propose(plan, today, request.Change, entries, saved.Adjustments);
        // Only an explicit move or swap can override spacing after preview. Other adjustments stay conservative.
        if (saved.Prescription is not null && request.Change.Situation is not (LifeSituation.MoveRun or LifeSituation.SwapRuns))
        {
            var candidate = Domain.Plans.RemainingWeek.Apply(plan, proposal.Changes);
            var hard = candidate.Weeks.SelectMany(w => w.Sessions).Where(s => Domain.Plans.LifeHappens.IsHard(s.Type)).OrderBy(s => s.Date).ToList();
            if (hard.Zip(hard.Skip(1)).Any(pair => pair.Second.Date.DayNumber - pair.First.Date.DayNumber <= 1))
                throw new ConflictException("private_hard_days", "This move would stack hard days. Choose a day with easy running or rest on either side.");
        }
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            today,
            saved.Version,
            saved.Adjustments,
            calls,
            proposal.Changes,
            entries = entries.Select(c => new { c.Id, c.Date, c.SessionType, c.IsAdditional, c.Answers }),
        }))));

        if (request.AcceptToken is not null)
        {
            if (request.AcceptToken != token || proposal.Changes.Count == 0)
                throw new ConflictException("life_change_changed", "Your plan or running has changed. Preview it again before applying.");
            db.SavedPlans.Attach(saved);
            saved.ApplyLifeChange(proposal.Changes, today);
            await db.SaveChangesAsync(cancellationToken);
        }

        // The preview shows the plan as it would be; nothing is saved until it's applied.
        var proposed = request.AcceptToken is null ? SavedPlan.MergeAdjustments(saved.Adjustments, proposal.Changes) : saved.Adjustments;
        return new(token, proposal.Changes, proposal.MoveTargets, builder.Build(saved, calls, proposed, today));
    }
}

/// <summary>Puts upcoming days back as the plan first wrote them: the undo for Life Happens and eased weeks.</summary>
public sealed record RestoreSessionsCommand(Guid Id, IReadOnlyList<DateOnly> Dates) : IRequest<SavedPlanDto>;

internal sealed class RestoreSessionsHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, PlanCoach coach, TimeProvider time)
    : IRequestHandler<RestoreSessionsCommand, SavedPlanDto>
{
    public const int MaxDates = 14;

    public async Task<SavedPlanDto> Handle(RestoreSessionsCommand request, CancellationToken cancellationToken)
    {
        if (request.Dates is not { Count: > 0 and <= MaxDates })
            throw new ValidationException(new Dictionary<string, string[]> { ["dates"] = [$"Choose 1 to {MaxDates} days to restore."] });
        var saved = await OwnPlan.FindAsync(db, current, request.Id, cancellationToken);
        var runner = await current.FindAsync(cancellationToken) ?? throw new NotFoundException("Runner", "me");
        var today = CoachCalls.LocalToday(runner, time);
        var restoredDates = request.Dates.Concat(saved.Adjustments.Where(r => r.MovedFrom is { } source && (request.Dates.Contains(source) || request.Dates.Contains(r.Date)))
            .SelectMany(r => new[] { r.Date, r.MovedFrom!.Value })).Distinct().ToList();
        if (saved.Prescription is not null && await db.SessionCheckIns.AnyAsync(c => c.SavedPlanId == saved.Id && restoredDates.Contains(c.Date), cancellationToken))
            throw new ConflictException("private_logged_session", "Logged sessions keep their prescription. Restore only upcoming sessions that have not been logged.");
        // A run already logged on the day it moved to stays there: putting it back would leave its tick on a day without it.
        var movedTo = saved.Adjustments.Where(r => r.MovedFrom is not null && restoredDates.Contains(r.Date)).Select(r => (r.Date, r.OriginalType)).ToList();
        if (movedTo.Count > 0 && (await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id && !c.IsAdditional && restoredDates.Contains(c.Date))
            .Select(c => new { c.Date, c.SessionType }).ToListAsync(cancellationToken)).Any(c => movedTo.Contains((c.Date, c.SessionType))))
            throw new ConflictException("moved_run_logged", "You've already logged that run on its new day. Remove its entry first.");
        // Nor one done on yet another day: putting back the day it came from while its move stays would plan it twice.
        if (saved.RanElsewhere.Any(done => done.Written >= today && restoredDates.Contains(done.Written) && (done.Planned < today || !restoredDates.Contains(done.Planned))
            && saved.Adjustments.Any(r => r.MovedFrom == done.Written && r.Date == done.Planned)))
            throw new ConflictException("moved_run_logged", "You've already logged that run on another day. Remove its entry first.");
        // Another day's run was done on the day this one left, so it can't go back there.
        if (saved.RanElsewhere.Any(done => saved.Adjustments.Any(r => r.MovedFrom == done.Ran && restoredDates.Contains(r.Date))))
            throw new ConflictException("day_has_run", "You did another run on the day this one came from. Remove that run's entry first.");
        db.SavedPlans.Attach(saved);
        saved.RestoreOriginal(request.Dates, today);
        await db.SaveChangesAsync(cancellationToken);
        var query = SavedPlanMapping.ToQuery(saved);
        var calls = await coach.CallsAsync(saved, runner, cancellationToken);
        return new SavedPlanDto(saved.Id, saved.Name, saved.CreatedAt, query, builder.Build(saved, calls, saved.Adjustments, today), saved.Status,
            [.. calls.Select(CoachNoteDto.From)], PlanAnswers.StampOf(saved));
    }
}
