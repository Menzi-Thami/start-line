using FluentValidation;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.Plans;
using StartLine.Application.Features.Races;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.MyPlans;

/// <param name="ReplannedFrom">When the runner last rebuilt the plan after a setback, if they have.</param>
public sealed record SavedPlanSummaryDto(
    Guid Id, string Name, string RaceName, DateOnly? RaceDate, DateTimeOffset CreatedAt, SavedPlanStatus Status, DateOnly? ReplannedFrom = null, string? Answers = null);

/// <param name="Coaching">The coach's call for each week it has decided, oldest first.</param>
public sealed record SavedPlanDto(
    Guid Id, string Name, DateTimeOffset CreatedAt, GeneratePlanQuery Inputs, TrainingPlanDto Plan, SavedPlanStatus Status,
    IReadOnlyList<CoachNoteDto>? Coaching = null, string? Answers = null);

public sealed record SavedPlanExportDto(Guid Id, string Name, SavedPlanStatus Status, DateTimeOffset CreatedAt, GeneratePlanQuery Inputs, IReadOnlyList<SessionRevision>? Adjustments = null, PrivatePrescription? Prescription = null, IReadOnlyList<PrivateGymCompletion>? GymCompletions = null, IReadOnlyList<PrivateGymMove>? GymMoves = null, IReadOnlyList<PrescriptionChange>? PrescriptionChanges = null,
    PrivateCoachPilotConsent? PilotConsent = null, IReadOnlyList<PrivateBenchmarkResult>? PilotBenchmarks = null, IReadOnlyList<PrivateCoachPilotRevision>? PilotRevisions = null, PrivatePrescription? PilotWrittenPrescription = null, IReadOnlyList<PrivateRecordingFeedback>? PilotRecordingFeedback = null, TimeSpan? DeclinedGoal = null, PastTraining? Past = null, IReadOnlyList<TrainingBreak>? Breaks = null, TimeSpan? RaceAim = null, IReadOnlyList<RunOnAnotherDay>? RanElsewhere = null, GoalTraining? GoalTraining = null)
{
    public static SavedPlanExportDto From(SavedPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new(plan.Id, plan.Name, plan.Status, plan.CreatedAt, SavedPlanMapping.ToQuery(plan.Inputs), plan.Adjustments, plan.Prescription, plan.GymCompletions, plan.GymMoves, plan.PrescriptionChanges,
            plan.PilotConsent, plan.PilotBenchmarks, plan.PilotRevisions, plan.PilotWrittenPrescription, plan.PilotRecordingFeedback, plan.DeclinedGoal, plan.Past, plan.Breaks, plan.RaceAim, plan.RanElsewhere, plan.GoalTraining);
    }
}

internal static class SavedPlanMapping
{
    public static SavedPlanInputs ToInputs(GeneratePlanQuery q, DateOnly planFrom, RaceSummaryDto? race = null)
    {
        var inputs = Answers(q, planFrom, race);
        // One way to say it: a version 5 plan always has its level, and an older one never does.
        return inputs.GeneratorVersion < TrainingPlanGenerator.LevelsVersion ? inputs : inputs.WithLevel(q.Level ?? TrainingLevel.Medium, q.Workouts,
            (q.LevelFrom, q.LevelFromKm, q.LevelFromLongKm) is ({ } from, { } km, { } longKm) ? new PlanSwitch(from, km, longKm) : null);
    }

    private static SavedPlanInputs Answers(GeneratePlanQuery q, DateOnly planFrom, RaceSummaryDto? race) => new(
        string.IsNullOrWhiteSpace(q.RaceSlug) ? null : q.RaceSlug.Trim(),
        race?.Name ?? q.RaceName?.Trim(),
        race?.DistanceKm ?? q.DistanceKm,
        race?.Date ?? q.RaceDate,
        q.GoalTime,
        [.. q.RunDays.Distinct()],
        q.LongRunDay,
        q.CurrentWeeklyKm,
        q.Experience,
        [.. (q.StrengthDays ?? []).Distinct()],
        q.PlanFrom ?? planFrom,
        q.Setback is null ? null : q.ReplanFrom,
        q.ReplanFrom is null ? null : q.Setback,
        q.ReplanFrom is null || q.Setback is null ? null : q.RecentWeeklyKm,
        q.Version ?? TrainingPlanGenerator.OriginalVersion,
        q.StartOn,
        // Auto is the default, so it is stored as null: one way to say it, as in a plan link.
        q.RunWalk is RunWalkMode.Auto ? null : q.RunWalk,
        q.RecentResultKm, q.RecentResultTime, q.RecentResultDate,
        q.ReplanFrom is null || q.Setback is null ? null : q.ReplanGoal);

    public static GeneratePlanQuery ToQuery(SavedPlanInputs i) => new(
        i.RaceSlug, i.RaceName, i.DistanceKm, i.RaceDate, i.GoalTime, i.RunDays, i.LongRunDay, i.CurrentWeeklyKm,
        i.Experience, i.StrengthDays, i.PlanFrom, i.ReplanFrom, i.Setback, i.RecentWeeklyKm, i.GeneratorVersion,
        i.RecentResultKm, i.RecentResultTime, i.RecentResultDate, i.StartOn, i.RunWalk, i.ReplanGoal,
        Level: i.Level, Workouts: i.Workouts, LevelFrom: i.LevelFrom, LevelFromKm: i.LevelFromKm, LevelFromLongKm: i.LevelFromLongKm);

    public static GeneratePlanQuery ToQuery(SavedPlan plan)
    {
        var query = ToQuery(plan.Inputs);
        // An archived chapter must not move when an organiser changes the live calendar later.
        return (plan.Prescription is not null || plan.Status != SavedPlanStatus.Active) && plan.Inputs.HasRaceSnapshot ? query with { RaceSlug = null } : query;
    }

    public static void FreezeRace(SavedPlan plan, IRaceCatalogue catalogue)
    {
        if (plan.Prescription is null && plan.Status == SavedPlanStatus.Active && plan.Inputs.RaceSlug is { } slug && catalogue.FindBySlug(slug) is { } race)
            plan.Update(plan.Inputs with { RaceName = race.Name, RaceDate = race.Date, DistanceKm = race.Distance.Kilometres });
    }
}

/// <summary>
/// Saves the plan the runner just built as their current plan. Pinning PlanFrom keeps it stable over time. A runner has
/// one plan at a time: with one already, <see cref="ReplaceCurrent"/> must be set. The same race then updates the current
/// plan in place; a different race moves the current plan to the past plans.
/// </summary>
public sealed record SavePlanCommand(string? Name, GeneratePlanQuery Plan, bool ReplaceCurrent = false, Guid? ExpectedPlanId = null, string? ExpectedAnswers = null) : IRequest<SavedPlanSummaryDto>;

internal sealed class SavePlanValidator : AbstractValidator<SavePlanCommand>
{
    public SavePlanValidator(IRaceCatalogue catalogue, TimeProvider timeProvider)
    {
        RuleFor(c => c.Name).MaximumLength(SavedPlan.MaxNameLength);
        RuleFor(c => c.Plan).NotNull().SetValidator(new GeneratePlanValidator(catalogue, timeProvider));
    }
}

internal sealed class SavePlanHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, IRaceCatalogue catalogue, TimeProvider time, TrainingLifecycle lifecycle)
    : IRequestHandler<SavePlanCommand, SavedPlanSummaryDto>
{
    public async Task<SavedPlanSummaryDto> Handle(SavePlanCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireConsentedAsync(cancellationToken);
        await lifecycle.ConcludeAsync(runner, cancellationToken);

        // Build first: a plan that can't be generated must never be saved.
        var plan = builder.Build(request.Plan);
        if (plan.Race.Date < CoachCalls.LocalToday(runner, time))
            throw new ConflictException("training_concluded", "This race's training has concluded. Your saved chapter stays in Journey; choose a new race to train again.");
        var inputs = SavedPlanMapping.ToInputs(request.Plan, DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime), plan.Race);
        var name = string.IsNullOrWhiteSpace(request.Name) ? plan.Race.Name[..Math.Min(plan.Race.Name.Length, SavedPlan.MaxNameLength)] : request.Name;

        var active = await db.SavedPlans.SingleOrDefaultAsync(p => p.RunnerId == runner.Id && p.Status == SavedPlanStatus.Active, cancellationToken);
        if (request.ExpectedPlanId is { } expected && (active?.Id != expected || !active.IsForSameRace(inputs)))
            throw new ConflictException("plan_changed", "Your current plan changed. Reopen it before updating your answers.");
        if (request.ExpectedAnswers is { } seen && active is not null && seen != PlanAnswers.StampOf(active))
            throw new ConflictException("plan_changed", "Your plan was changed somewhere else, such as another device. Reload it, then make your change.");

        if (active is not null && !request.ReplaceCurrent)
        {
            throw new ConflictException("plan_active", $"Your current plan is {active.Name}. Replace it to make this your plan.");
        }

        if (active is not null && active.Prescription is not null && active.IsForSameRace(inputs))
            throw new ConflictException("private_prescription", "Import and review a replacement to change a private prescription.");

        if (active is not null && active.IsForSameRace(inputs))
        {
            var kept = LevelEdits.Keep(builder, active, request.Plan, inputs);
            // Built again with the level it keeps, for the same reason.
            if (kept != inputs) builder.Build(SavedPlanMapping.ToQuery(kept));
            var today = CoachCalls.LocalToday(runner, time);
            var calls = await CoachCalls.ForAsync(db, active.Id, cancellationToken);
            // Without a week for a change of level to start from, or once the weeks have moved from under it, the days it kept
            // ahead follow the new answers too. Otherwise they stay as promised, and the edit starts with the change.
            var release = kept.LevelFrom is null && !PlanAnswers.AreSame(kept, active.Inputs);
            await PlanHistory.RememberAsync(db, builder, active, calls, today, cancellationToken, release);
            active.Update(kept);
            active.Rename(name);
            PlanHolidays(active);
            await db.SaveChangesAsync(cancellationToken);
            return SavedPlanSummaries.Of(active, catalogue);
        }

        var saved = SavedPlan.Create(runner.Id, name, inputs);
        PlanHolidays(saved);
        if (active is not null)
        {
            SavedPlanMapping.FreezeRace(active, catalogue);
            active.Archive();

            // The archive goes first, or the one-current-plan index would see two at once.
            await db.SaveChangesAsync(cancellationToken);
        }

        db.SavedPlans.Add(saved);
        await db.SaveChangesAsync(cancellationToken);
        return SavedPlanSummaries.Of(saved, catalogue);

        // The dates were checked with the plan. One that meets a break already planned is that break.
        void PlanHolidays(SavedPlan target)
        {
            var today = CoachCalls.LocalToday(runner, time);
            foreach (var holiday in PlanBuilder.HolidaysOf(request.Plan).Where(h => h.Back > today && !target.Breaks.Any(b => b.From < h.Back && h.From < b.Back)))
                target.PlanBreak(holiday with { Id = Guid.NewGuid(), From = holiday.From < today ? today : holiday.From }, today);
        }
    }
}

/// <summary>
/// An ordinary edit never changes how hard a plan is: that has its own preview (<see cref="ChangeLevelCommand"/>). An app
/// installed before levels sends none, and the plan keeps the one it has.
/// </summary>
internal static class LevelEdits
{
    public static SavedPlanInputs Keep(PlanBuilder builder, SavedPlan current, GeneratePlanQuery sent, SavedPlanInputs edited)
    {
        var now = current.Inputs;
        if (now.Level is not { } level)
        {
            return edited.GeneratorVersion < TrainingPlanGenerator.LevelsVersion ? edited : throw Refused();
        }

        if ((sent.Level is not null || sent.Workouts is not null) && (edited.Level != level || edited.Workouts != now.Workouts)) throw Refused();
        var kept = edited.WithLevel(level, now.Workouts, now.LevelChange());
        return now.LevelFrom is null || StillChanges() ? kept : kept.WithLevel(level, now.Workouts);

        // A race date moved by the calendar only moves the end. Both are built on today's date for it, so the first week differs
        // only when the runner moved the start; and the change needs a week of training to begin with, after the first one.
        bool StillChanges()
        {
            var weeks = Weeks(kept);
            return weeks[0].StartDate == Weeks(now)[0].StartDate
                && weeks.Skip(1).Any(w => w.StartDate == current.LevelMadeFor() && w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak);
        }

        IReadOnlyList<PlanWeek> Weeks(SavedPlanInputs inputs) => builder.BuildPlan(SavedPlanMapping.ToQuery(inputs)).Weeks;
    }

    private static ConflictException Refused() => new("level_unchanged",
        "Saving over your plan for this race can’t make it easier or harder. Open your saved plan and use Change my plan to see what you can change.");
}

/// <summary>A fingerprint of a plan's answers, so an edit made from an old copy can't quietly undo a newer one.</summary>
internal static class PlanAnswers
{
    public static string StampOf(SavedPlan plan) => StampOf(plan.Inputs);

    /// <summary>Whether two sets of answers ask for the same plan. Days are read back in week order, whatever order they were sent in.</summary>
    public static bool AreSame(SavedPlanInputs one, SavedPlanInputs other) => StampOf(InOrder(one)) == StampOf(InOrder(other));

    private static SavedPlanInputs InOrder(SavedPlanInputs answers) => answers with { RunDays = [.. answers.RunDays.Order()], StrengthDays = [.. answers.StrengthDays.Order()] };

    private static string StampOf(SavedPlanInputs answers) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(answers))))[..16];
}

internal static class PlanHistory
{
    /// <summary>Freezes what each logged run was prescribed before the schedule changes. Actual answers and links stay intact.</summary>
    /// <param name="release">Lets the days still ahead that an earlier change of level kept follow the plan again.</param>
    /// <param name="keepUntil">Keep the days ahead as well, up to this one: a change of level leaves its own week alone.</param>
    public static async Task RememberAsync(IApplicationDbContext db, PlanBuilder builder, SavedPlan plan, IReadOnlyList<CoachDecision> calls, DateOnly today, CancellationToken cancellationToken,
        bool release = false, DateOnly? keepUntil = null)
    {
        await RememberDistancesAsync(db, builder, plan, calls, cancellationToken);
        if (await PastAsync(db, builder, plan, calls, today, cancellationToken, release, keepUntil) is { } past) plan.RememberPast(past);
    }

    /// <summary>What the plan would keep if it changed now: every day gone by, and today once something is logged for it.</summary>
    public static async Task<PastTraining?> PastAsync(IApplicationDbContext db, PlanBuilder builder, SavedPlan plan, IReadOnlyList<CoachDecision> calls, DateOnly today, CancellationToken cancellationToken,
        bool release = false, DateOnly? keepUntil = null)
    {
        // A private prescription already stores its own sessions.
        if (plan.Prescription is not null) return null;
        var past = Past(builder, plan, calls, await UntilAsync(db, plan, today, cancellationToken), keepUntil);
        return release ? past.Released() : past;
    }

    /// <summary>What the plan would keep if it changed now: every day before <paramref name="today"/>, and the days from then to <paramref name="keepUntil"/>.</summary>
    public static PastTraining Past(PlanBuilder builder, SavedPlan plan, IReadOnlyList<CoachDecision> calls, DateOnly today, DateOnly? keepUntil = null) =>
        PastTraining.Remember(builder.BuildPlan(plan, calls, original: true), plan.Past, keepUntil ?? today,
            week => builder.BuildPlan(plan, calls, paceDate: week.AddDays(6), original: true).Paces, keptFrom: keepUntil is null ? null : today);

    private static async Task<DateOnly> UntilAsync(IApplicationDbContext db, SavedPlan plan, DateOnly today, CancellationToken cancellationToken)
    {
        // Today's run, done on an earlier day, was asked for as it stands.
        var begun = plan.RanElsewhere.Any(r => r.Planned == today) || await db.SessionCheckIns.AsNoTracking().AnyAsync(c => c.SavedPlanId == plan.Id && !c.IsAdditional && c.Date == today, cancellationToken)
            || await db.Activities.AsNoTracking().AnyAsync(a => a.RunnerId == plan.RunnerId && a.LocalDate == today, cancellationToken);
        return begun ? today.AddDays(1) : today;
    }

    private static async Task RememberDistancesAsync(IApplicationDbContext db, PlanBuilder builder, SavedPlan plan, IReadOnlyList<CoachDecision> calls, CancellationToken cancellationToken)
    {
        var previous = builder.BuildPlan(plan, calls, plan.Adjustments)
            .Weeks.SelectMany(w => w.Sessions).ToDictionary(s => (s.Date, s.Type));
        var history = await db.SessionCheckIns.Where(c => c.SavedPlanId == plan.Id && !c.IsAdditional && c.PrescribedKm == null)
            .ToListAsync(cancellationToken);
        foreach (var entry in history)
            if (previous.TryGetValue((entry.Date, entry.SessionType), out var prescribed))
                entry.RememberPrescription(prescribed.DistanceKm);
    }
}

internal static class SavedPlanSummaries
{
    public static SavedPlanSummaryDto Of(SavedPlan p, IRaceCatalogue catalogue)
    {
        var race = (p.Status == SavedPlanStatus.Active || !p.Inputs.HasRaceSnapshot) && p.Inputs.RaceSlug is { } slug ? catalogue.FindBySlug(slug) : null;
        return new SavedPlanSummaryDto(p.Id, p.Name, race?.Name ?? p.Inputs.RaceName ?? "Your race", race?.Date ?? p.Inputs.RaceDate, p.CreatedAt, p.Status,
            p.Inputs.Replan?.From, PlanAnswers.StampOf(p));
    }
}

public sealed record ListMyPlansQuery : IRequest<IReadOnlyList<SavedPlanSummaryDto>>;

internal sealed class ListMyPlansHandler(IApplicationDbContext db, CurrentRunner current, IRaceCatalogue catalogue, TrainingLifecycle lifecycle)
    : IRequestHandler<ListMyPlansQuery, IReadOnlyList<SavedPlanSummaryDto>>
{
    public async Task<IReadOnlyList<SavedPlanSummaryDto>> Handle(ListMyPlansQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        if (runner is null)
        {
            return [];
        }

        await lifecycle.ConcludeAsync(runner, cancellationToken);
        // The current plan first, then past plans, newest first.
        var plans = await db.SavedPlans.AsNoTracking()
            .Where(p => p.RunnerId == runner.Id)
            .OrderBy(p => p.Status == SavedPlanStatus.Active ? 0 : 1).ThenByDescending(p => p.UpdatedAt).ThenByDescending(p => p.Id)
            .ToListAsync(cancellationToken);

        return [.. plans.Select(p => SavedPlanSummaries.Of(p, catalogue))];
    }
}

public sealed record GetMyPlanQuery(Guid Id) : IRequest<SavedPlanDto>;

internal sealed class GetMyPlanHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, TimeProvider time, TrainingLifecycle lifecycle)
    : IRequestHandler<GetMyPlanQuery, SavedPlanDto>
{
    public async Task<SavedPlanDto> Handle(GetMyPlanQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        if (runner is not null) await lifecycle.ConcludeAsync(runner, cancellationToken);
        // Someone else's plan is "not found", never "forbidden": the API must not confirm it exists.
        var saved = runner is null
            ? null
            : await db.SavedPlans.AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == request.Id && p.RunnerId == runner.Id, cancellationToken);
        if (saved is null)
        {
            throw new NotFoundException("Saved plan", request.Id.ToString());
        }

        var query = SavedPlanMapping.ToQuery(saved);
        var calls = await CoachCalls.ForAsync(db, saved.Id, cancellationToken);
        return new SavedPlanDto(saved.Id, saved.Name, saved.CreatedAt, query, builder.Build(saved, calls, saved.Adjustments, CoachCalls.LocalToday(runner!, time)), saved.Status, [.. calls.Select(CoachNoteDto.From)], PlanAnswers.StampOf(saved));
    }
}

/// <summary>Makes a past plan the current one again; the plan that was current becomes a past plan.</summary>
public sealed record RestoreMyPlanCommand(Guid Id) : IRequest<SavedPlanSummaryDto>;

internal sealed class RestoreMyPlanHandler(IApplicationDbContext db, CurrentRunner current, IRaceCatalogue catalogue, TrainingLifecycle lifecycle, TimeProvider time)
    : IRequestHandler<RestoreMyPlanCommand, SavedPlanSummaryDto>
{
    public async Task<SavedPlanSummaryDto> Handle(RestoreMyPlanCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        if (runner is not null) await lifecycle.ConcludeAsync(runner, cancellationToken);
        var plans = runner is null
            ? []
            : await db.SavedPlans.Where(p => p.RunnerId == runner.Id && (p.Id == request.Id || p.Status == SavedPlanStatus.Active)).ToListAsync(cancellationToken);
        var chosen = plans.SingleOrDefault(p => p.Id == request.Id) ?? throw new NotFoundException("Saved plan", request.Id.ToString());
        if (SavedPlanSummaries.Of(chosen, catalogue).RaceDate is { } raceDate && raceDate < CoachCalls.LocalToday(runner!, time))
            throw new ConflictException("training_concluded", "This training plan has concluded. It stays in your journey; choose a new race to train again.");
        if (chosen.Status == SavedPlanStatus.Active)
        {
            return SavedPlanSummaries.Of(chosen, catalogue);
        }

        foreach (var other in plans.Where(p => p.Id != chosen.Id))
        {
            SavedPlanMapping.FreezeRace(other, catalogue);
            other.Archive();
        }

        // Archive first, then restore, so the one-current-plan index never sees two.
        await db.SaveChangesAsync(cancellationToken);
        chosen.Restore();
        await db.SaveChangesAsync(cancellationToken);
        return SavedPlanSummaries.Of(chosen, catalogue);
    }
}

/// <summary>
/// "Replan from here" for the current saved plan: the plan up to <see cref="ReplanFrom"/> stays and the rest is rebuilt
/// after <see cref="Setback"/>. Without a setback it undoes the replan. A plan keeps one replan; the latest wins.
/// </summary>
public sealed record ReplanMyPlanCommand(Guid Id, DateOnly? ReplanFrom, Setback? Setback, double? RecentWeeklyKm) : IRequest<SavedPlanDto>;

internal sealed class ReplanMyPlanValidator : AbstractValidator<ReplanMyPlanCommand>
{
    public ReplanMyPlanValidator(TimeProvider timeProvider)
    {
        RuleFor(c => c.Setback).IsInEnum();
        RuleFor(c => c.ReplanFrom).NotNull().When(c => c.Setback is not null).WithMessage("Say which day to replan from.");
        RuleFor(c => c.ReplanFrom)
            .Must(d => d <= timeProvider.Today().AddDays(1)).When(c => c.ReplanFrom is not null)
            .WithMessage("A plan is replanned from today, not from a day still to come.");
        RuleFor(c => c.RecentWeeklyKm).InclusiveBetween(0, 300).When(c => c.RecentWeeklyKm is not null);
        RuleFor(c => c.RecentWeeklyKm)
            .Must(km => km is > 0)
            .When(c => c.Setback == Setback.Behind)
            .WithMessage("Say how far you ran last week, so the plan can pick up from there.");
    }
}

internal sealed class ReplanMyPlanHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, TimeProvider time)
    : IRequestHandler<ReplanMyPlanCommand, SavedPlanDto>
{
    public async Task<SavedPlanDto> Handle(ReplanMyPlanCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        var saved = runner is null
            ? null
            : await db.SavedPlans.SingleOrDefaultAsync(p => p.Id == request.Id && p.RunnerId == runner.Id, cancellationToken);
        if (saved is null)
        {
            throw new NotFoundException("Saved plan", request.Id.ToString());
        }

        var calls = await CoachCalls.ForAsync(db, saved.Id, cancellationToken);
        if (saved.Status == SavedPlanStatus.Active)
        {
            var today = CoachCalls.LocalToday(runner!, time);
            var changes = request.Setback is not null || saved.Inputs.Replan is not null;
            await PlanHistory.RememberAsync(db, builder, saved, calls, today, cancellationToken, release: changes && saved.Inputs.LevelFrom is null);
        }

        saved.Replan(request is { ReplanFrom: { } from, Setback: { } setback } ? new PlanReplan(from, setback, request.RecentWeeklyKm) : null);

        // Build first: a replan that can't be generated (the race too close, say) must never be saved.
        var query = SavedPlanMapping.ToQuery(saved);
        var plan = builder.Build(saved, calls, saved.Adjustments);
        await db.SaveChangesAsync(cancellationToken);
        return new SavedPlanDto(saved.Id, saved.Name, saved.CreatedAt, query, plan, saved.Status, [.. calls.Select(CoachNoteDto.From)], PlanAnswers.StampOf(saved));
    }
}

public sealed record DeleteMyPlanCommand(Guid Id) : IRequest<bool>;

internal sealed class DeleteMyPlanHandler(IApplicationDbContext db, CurrentRunner current, IRaceCatalogue catalogue) : IRequestHandler<DeleteMyPlanCommand, bool>
{
    public async Task<bool> Handle(DeleteMyPlanCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        var saved = runner is null
            ? null
            : await db.SavedPlans.SingleOrDefaultAsync(p => p.Id == request.Id && p.RunnerId == runner.Id, cancellationToken);
        if (saved is null)
        {
            throw new NotFoundException("Saved plan", request.Id.ToString());
        }

        // Removing a training schedule must not erase runs the runner has already recorded, nor their race result,
        // badges or recovery. Archived plans already retain history and are absent from the app's current-plan view.
        if (saved.Status == SavedPlanStatus.Concluded
            || await db.SessionCheckIns.AnyAsync(c => c.SavedPlanId == saved.Id, cancellationToken)
            || await db.RaceResults.AnyAsync(r => r.SavedPlanId == saved.Id, cancellationToken)
            || await db.Achievements.AnyAsync(a => a.SavedPlanId == saved.Id, cancellationToken)
            || await db.RecoveryPlans.AnyAsync(r => r.SavedPlanId == saved.Id, cancellationToken))
        {
            SavedPlanMapping.FreezeRace(saved, catalogue);
            saved.Archive();
        }
        else
            db.SavedPlans.Remove(saved);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
