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
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;

namespace StartLine.Application.Features.Coaching;

/// <param name="Id">The break to change. None plans a new one.</param>
/// <param name="Back">The day training starts again.</param>
/// <param name="Days">The weekdays they can run, for flexible training.</param>
/// <param name="MoveRace">The race date isn't fixed: move it, and everything after the break, back by the weeks away.</param>
public sealed record BreakRequest(DateOnly From, DateOnly Back, BreakReason Reason, BreakActivity Activity, IReadOnlyList<DayOfWeek>? Days = null, bool MoveRace = false, Guid? Id = null);

/// <summary>How the plan looks with or without the break. Distances are the first seven days back.</summary>
public sealed record BreakFiguresDto(TimeSpan Goal, GoalFeasibility Feasibility, DateOnly RaceDate, double ReturnWeekKm, double? FirstLongRunKm, DateOnly? FirstLongRunOn);

/// <summary>What a break would do, before anything is saved.</summary>
/// <param name="Rebuilt">The rest of the plan is built again from where the runner will be.</param>
/// <param name="CanMoveRace">The race is the runner's own, so its date can move.</param>
/// <param name="ClearsChanges">Changes already made to single days from then on will be dropped.</param>
public sealed record BreakPreviewDto(string Token, DateOnly From, DateOnly Back, int Days, int DaysToRace, BreakReturn Return, bool Rebuilt,
    bool CanMoveRace, bool ClearsChanges, TimeSpan? SuggestedGoal, BreakFiguresDto Before, BreakFiguresDto After);

/// <summary>Previews a break or, with the token of the preview the runner saw, saves exactly that.</summary>
public sealed record PlanBreakCommand(Guid Id, BreakRequest Break, string? AcceptToken = null) : IRequest<BreakPreviewDto>;

internal sealed class PlanBreakHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, TimeProvider time) : IRequestHandler<PlanBreakCommand, BreakPreviewDto>
{
    private const int RecentWeeks = 4;

    public async Task<BreakPreviewDto> Handle(PlanBreakCommand request, CancellationToken cancellationToken)
    {
        var asked = request.Break ?? throw new DomainException("Choose the dates of your break.");
        var saved = await OwnPlan.FindAsync(db, current, request.Id, cancellationToken);
        var runner = await current.FindAsync(cancellationToken) ?? throw new NotFoundException("Runner", "me");
        if (saved.Status != SavedPlanStatus.Active) throw new ConflictException("plan_archived", "Only your current plan can change.");
        var today = CoachCalls.LocalToday(runner, time);
        var earlier = asked.Id is { } id ? saved.Breaks.SingleOrDefault(b => b.Id == id) ?? throw new NotFoundException("Break", id.ToString()) : null;
        if (asked.From == today && earlier?.From != today && await HasRunAsync(saved, today, cancellationToken))
            throw new ConflictException("break_today_logged", "You've already run today. Start your break tomorrow.");

        var calls = await CoachCalls.ForAsync(db, saved.Id, cancellationToken);
        var written = builder.BuildPlan(saved, calls, paceDate: today, original: true);
        // Already back: what counts is the week from today.
        var returned = asked.Back > today ? asked.Back : today;
        var before = Figures(builder.BuildPlan(saved, calls, paceDate: today), builder.Feasibility(saved, calls, today), returned);
        var canMove = saved is { Prescription: null, Inputs.RaceSlug: null } && earlier is null;
        if (asked.MoveRace && !canMove) throw new DomainException("This race's date can't be moved.");

        var fitness = earlier?.FitnessShare ?? await FitnessShareAsync(saved, runner, written, asked.From < today ? asked.From : today, cancellationToken);
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { today, saved.Version, saved.Breaks, saved.Adjustments, calls, asked, fitness }))));
        var accepting = request.AcceptToken is not null;
        if (accepting)
        {
            if (request.AcceptToken != token) throw new ConflictException("break_changed", "Your plan or running has changed. Check the break again before confirming.");
            db.SavedPlans.Attach(saved);
            await PlanHistory.RememberAsync(db, builder, saved, calls, today, cancellationToken);
        }

        await PlanHistory.ReleaseAsync(db, saved, earlier?.From < asked.From ? earlier.From : asked.From, today, cancellationToken);
        var changes = saved.Adjustments.Count;
        var raceMoved = earlier?.RaceMoved;
        if (asked.MoveRace)
        {
            var date = saved.Inputs.RaceDate!.Value;
            raceMoved = new(date, date.AddDays(7 * WeeksAway(asked)));
            saved.Update(saved.Inputs with { RaceDate = raceMoved.To });
        }

        saved.PlanBreak(new TrainingBreak(earlier?.Id ?? Guid.NewGuid(), asked.From, asked.Back, asked.Reason, asked.Activity,
            asked.Activity == BreakActivity.Flexible ? [.. (asked.Days ?? []).Order()] : null, fitness, earlier?.KnownFromTheStart ?? false, RaceMoved: raceMoved,
            EnteredOn: earlier is null ? asked.From < today ? today : null : earlier.EnteredOn,
            Ran: earlier is null ? asked.From < today ? await RanAsync(saved, asked.From, today, cancellationToken) : null : earlier.Ran), today);
        // A week already judged as falling short may have been this break.
        calls = TrainingBreaks.Forgive(calls, saved.Breaks);

        // Built before it's saved: a break the plan can't be built around is never kept.
        var after = builder.BuildPlan(saved, calls, paceDate: today);
        var rest = saved.Breaks.Single(b => b.From == asked.From);
        var preview = new BreakPreviewDto(token, asked.From, asked.Back, rest.Length, after.RaceDate.DayNumber - asked.Back.DayNumber,
            TrainingBreaks.For(rest, saved.Breaks).Kind, after.Weeks.Any(w => w.StartDate >= asked.Back && w.IsReplanned) && !written.Weeks.Any(w => w.IsReplanned),
            canMove, saved.Adjustments.Count < changes, after.SuggestedGoal > after.GoalTime ? after.SuggestedGoal : null,
            before, Figures(after, builder.Feasibility(saved, calls, today), returned));
        if (accepting) await db.SaveChangesAsync(cancellationToken);
        return preview;
    }

    private static int WeeksAway(BreakRequest asked) => (asked.Back.DayNumber - asked.From.DayNumber + 6) / 7;

    private static BreakFiguresDto Figures(TrainingPlan plan, GoalFeasibility feasibility, DateOnly back)
    {
        var ahead = plan.Weeks.SelectMany(w => w.Sessions).Where(s => s.Date >= back && SessionCheckIn.IsCheckable(s.Type)).OrderBy(s => s.Date).ToList();
        var longRun = ahead.FirstOrDefault(s => s.Type is SessionType.LongRun or SessionType.LongRunFastFinish or SessionType.LongRunRacePace);
        return new(plan.GoalTime, feasibility, plan.RaceDate, Math.Round(ahead.Where(s => s.Date < back.AddDays(7)).Sum(s => s.DistanceKm), 1), longRun?.DistanceKm, longRun?.Date);
    }

    private async Task<bool> HasRunAsync(SavedPlan saved, DateOnly today, CancellationToken cancellationToken) =>
        await db.SessionCheckIns.AsNoTracking().AnyAsync(c => c.SavedPlanId == saved.Id && c.Date == today && c.Status != CheckInStatus.Skipped, cancellationToken)
        || await db.Activities.AsNoTracking().AnyAsync(a => a.RunnerId == saved.RunnerId && a.LocalDate == today, cancellationToken);

    /// <summary>The days since <paramref name="from"/> they did train, from what they logged themselves. Never a synced Strava run: this is kept.</summary>
    private async Task<IReadOnlyList<DateOnly>> RanAsync(SavedPlan saved, DateOnly from, DateOnly today, CancellationToken cancellationToken)
    {
        var logged = await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == saved.Id && c.Date >= from && c.Date <= today && c.Status != CheckInStatus.Skipped).Select(c => c.Date).ToListAsync(cancellationToken);
        var uploads = await db.Activities.AsNoTracking()
            .Where(a => a.RunnerId == saved.RunnerId && a.Source == ActivitySource.Upload && a.LocalDate >= from && a.LocalDate <= today).Select(a => a.LocalDate).ToListAsync(cancellationToken);
        return [.. logged.Concat(uploads).Distinct().Order()];
    }

    /// <summary>How much of the plan they've really been running, from what they recorded themselves. Never a synced Strava run: this is kept.</summary>
    private async Task<double> FitnessShareAsync(SavedPlan saved, Runner runner, TrainingPlan plan, DateOnly today, CancellationToken cancellationToken)
    {
        var weeks = plan.Weeks.Where(w => w.StartDate.AddDays(7) <= today).TakeLast(RecentWeeks).ToList();
        if (weeks.Count < 2) return 1;
        var from = weeks[0].StartDate;
        var to = weeks[^1].StartDate.AddDays(7);
        var checkIns = await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id && c.Date >= from && c.Date < to).ToListAsync(cancellationToken);
        var uploads = await db.Activities.AsNoTracking()
            .Where(a => a.RunnerId == runner.Id && a.Source == ActivitySource.Upload && a.LocalDate >= from && a.LocalDate < to).ToListAsync(cancellationToken);
        return TrainingBreaks.FitnessShare(CoachEvidence.ForWeek(weeks.SelectMany(w => w.Sessions), checkIns, uploads),
            checkIns.Where(c => c.IsAdditional && c.Status != CheckInStatus.Skipped).Sum(c => c.DistanceKm ?? 0));
    }
}

/// <summary>Takes back a break that hasn't started. The plan is as it was.</summary>
public sealed record CancelBreakCommand(Guid Id, Guid BreakId) : IRequest<SavedPlanDto>;

/// <summary>The runner is ready to train again after a break.</summary>
public sealed record WelcomeBackCommand(Guid Id, Guid BreakId) : IRequest<SavedPlanDto>;

internal sealed class ChangeBreakHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, TimeProvider time)
    : IRequestHandler<CancelBreakCommand, SavedPlanDto>, IRequestHandler<WelcomeBackCommand, SavedPlanDto>
{
    public Task<SavedPlanDto> Handle(CancelBreakCommand request, CancellationToken cancellationToken) =>
        ChangeAsync(request.Id, (saved, today) => saved.CancelBreak(request.BreakId, today), cancellationToken);

    public Task<SavedPlanDto> Handle(WelcomeBackCommand request, CancellationToken cancellationToken) =>
        ChangeAsync(request.Id, (saved, today) => saved.WelcomeBack(request.BreakId, today), cancellationToken);

    private async Task<SavedPlanDto> ChangeAsync(Guid id, Action<SavedPlan, DateOnly> change, CancellationToken cancellationToken)
    {
        var saved = await OwnPlan.FindAsync(db, current, id, cancellationToken);
        var runner = await current.FindAsync(cancellationToken) ?? throw new NotFoundException("Runner", "me");
        var today = CoachCalls.LocalToday(runner, time);
        var calls = await CoachCalls.ForAsync(db, saved.Id, cancellationToken);
        db.SavedPlans.Attach(saved);
        await PlanHistory.RememberAsync(db, builder, saved, calls, today, cancellationToken);
        change(saved, today);
        await db.SaveChangesAsync(cancellationToken);
        return new(saved.Id, saved.Name, saved.CreatedAt, SavedPlanMapping.ToQuery(saved), builder.Build(saved, calls, saved.Adjustments, today), saved.Status,
            [.. calls.Select(CoachNoteDto.From)], PlanAnswers.StampOf(saved));
    }
}
