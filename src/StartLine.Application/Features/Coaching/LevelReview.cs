using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Activities;
using StartLine.Application.Features.CheckIns;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Plans;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;

namespace StartLine.Application.Features.Coaching;

/// <param name="Level">The plan's level. Null for a plan made before levels.</param>
/// <param name="Workouts">How hard its hard sessions are, only when that isn't the same.</param>
/// <param name="WhyNot">Why it can't change now, in plain words.</param>
/// <param name="Suggested">The level that fits what the runner does now. It's worked out on each read and never stored.</param>
public sealed record PlanLevelDto(TrainingLevel? Level, TrainingLevel? Workouts, bool CanChange, string? WhyNot, TrainingLevel? Suggested = null, string? Reason = null);

/// <summary>What a change of level would do. The token accepts exactly this preview.</summary>
/// <param name="From">The first day it changes: next Monday, or the plan's first day when it hasn't started.</param>
/// <param name="Before">The biggest of what's ahead from that day as the plan is now; <paramref name="After"/> is the same with the change.</param>
/// <param name="Weeks">The plan's weeks from that day on, with the change.</param>
public sealed record LevelPreviewDto(string Token, DateOnly From, TrainingLevel Level, TrainingLevel? Workouts, PlanEffort Before, PlanEffort After,
    IReadOnlyList<PlanWeekDto> Weeks, IReadOnlyList<PlanWarningDto> Warnings);

public sealed record GetPlanLevelQuery(Guid PlanId) : IRequest<PlanLevelDto>;

/// <summary>Shows the plan at another level. Nothing is saved.</summary>
public sealed record PreviewLevelCommand(Guid PlanId, TrainingLevel? Level, TrainingLevel? Workouts = null) : IRequest<LevelPreviewDto>;

/// <summary>Takes exactly the previewed level. The race, goal, days and everything already run stay as they are.</summary>
public sealed record ChangeLevelCommand(Guid PlanId, TrainingLevel? Level, TrainingLevel? Workouts, string Token) : IRequest<SavedPlanDto>;

internal sealed class PreviewLevelValidator : AbstractValidator<PreviewLevelCommand>
{
    public PreviewLevelValidator()
    {
        RuleFor(c => c.Level).Cascade(CascadeMode.Stop).NotNull().WithMessage(LevelRules.Choose).IsInEnum().WithMessage(LevelRules.Choose);
        RuleFor(c => c.Workouts).IsInEnum().WithMessage(LevelRules.Choose);
    }
}

internal sealed class ChangeLevelValidator : AbstractValidator<ChangeLevelCommand>
{
    public ChangeLevelValidator()
    {
        RuleFor(c => c.Level).Cascade(CascadeMode.Stop).NotNull().WithMessage(LevelRules.Choose).IsInEnum().WithMessage(LevelRules.Choose);
        RuleFor(c => c.Workouts).IsInEnum().WithMessage(LevelRules.Choose);
    }
}

/// <summary>
/// When a plan can become easier or harder, and where the change starts from. A pure reading of the plan and the runner's own
/// check-ins: no recorded or synced run decides any of it, because the change is kept (docs/strava-sync.md).
/// </summary>
internal static class LevelRules
{
    public const string Choose = "Choose Easy, Medium or Hard.";
    public const string Private = "Your coach sets this plan, so its difficulty can’t be changed here.";
    public const string Finished = "This plan has finished.";
    public const string TooClose = "You’re too close to race day to change this now.";
    public const string NoTimeToBuild = "There isn’t enough time to build up safely. You can still make it easier.";
    public const string NotYetBack = "Get back to normal training first, then change this.";
    public const string GoalPaceFirst = "The harder plan starts with more running at goal pace than you’ve logged so far. Do the long runs in your plan first. You can still make it easier.";
    public const string NextPlan = "This plan can’t change difficulty. Your next plan can.";
    public const string NothingNew = "Your plan is already set to this.";

    public const int LeastBuildingWeeks = 2;
    public const int LeastBuildingWeeksToBuildUp = 4;

    /// <summary>How long pain or illness the runner logged holds a change back.</summary>
    public const int RecentDays = 7;

    // A plan from before levels has none to compare, so its distances are. Less than this is the same training.
    private const double SameKm = 0.5;

    /// <summary>The first Monday the change can reach. Never this week: the runner has already seen it.</summary>
    public static DateOnly NextMonday(DateOnly today) => today.AddDays(7 - ((int)today.DayOfWeek + 6) % 7);

    /// <summary>The plan as the runner has it now, and where a change to it would start.</summary>
    /// <param name="From">Next Monday, or the plan's first day when it hasn't started.</param>
    /// <param name="Change">What the change builds up from. Null rebuilds the whole plan: it hasn't started, or has had no full week yet.</param>
    public sealed record Start(TrainingPlan Plan, DateOnly From, bool HasBegun, PlanSwitch? Change)
    {
        public static Start Of(TrainingPlan plan, DateOnly today)
        {
            ArgumentNullException.ThrowIfNull(plan);
            if (today < plan.StartDate) return new(plan, plan.StartDate, HasBegun: false, null);
            var from = NextMonday(today);
            var last = plan.Weeks.Where(w => w.StartDate < from && w.StartDate >= plan.StartDate && IsBuilding(w) && !w.IsCutback).LastOrDefault(w => LongRunKm(w) > 0);
            return new(plan, from, HasBegun: true, last is null ? null : new(from, last.PlannedKm, LongRunKm(last)));
        }

        public int BuildingWeeks => Plan.Weeks.Count(w => IsBuilding(w) && w.StartDate.AddDays(7) > From);

        private static double LongRunKm(PlanWeek week) => week.Sessions.Where(s => WeeklyAssessments.IsLong(s.Type)).Select(s => s.DistanceKm).DefaultIfEmpty().Max();
    }

    /// <summary>Why the plan can't change either way, or null when it can.</summary>
    public static string? WhyNot(SavedPlan saved, Start start, IReadOnlyList<SessionCheckIn> recent, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(start);
        return Finish(saved, start.Plan.RaceDate, today)
            ?? (start.BuildingWeeks < LeastBuildingWeeks ? TooClose : null)
            ?? (IsComingBack(saved, today) || recent.Any(c => c.Ill || c.Pain == PainLevel.ChangedRunning) ? NotYetBack : null);
    }

    /// <summary>A past plan, or one whose race has been run, stays as it was.</summary>
    public static string? Finish(SavedPlan saved, DateOnly raceDate, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return saved.Status != SavedPlanStatus.Active || raceDate < today ? Finished : null;
    }

    /// <summary>Why the plan can't get harder, though it could get easier. Null when it can.</summary>
    public static string? WhyNotHarder(Start start, IReadOnlyList<SessionCheckIn> recent)
    {
        ArgumentNullException.ThrowIfNull(start);
        return start.BuildingWeeks < LeastBuildingWeeksToBuildUp ? NoTimeToBuild : recent.Any(c => c.Pain != PainLevel.None) ? NotYetBack : null;
    }

    /// <summary>
    /// Whether the change asks for more in distance or in hard sessions. A plan from before levels is compared by what it asks
    /// for ahead: even Easy can ask for longer long runs than some of them did, and then it's held to the same rules.
    /// </summary>
    public static bool IsHarder(SavedPlanInputs now, TrainingLevel level, TrainingLevel? workouts, PlanEffort before, PlanEffort after)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return now.Level is { } current
            ? level > current || (workouts ?? level) > (now.Workouts ?? current)
            : after.BiggestWeekKm > before.BiggestWeekKm + SameKm || after.LongestRunKm > before.LongestRunKm + SameKm || after.HardDays > before.HardDays;
    }

    /// <summary>
    /// Whether an older plan under way keeps its weeks as a version 5 one: the same dates, each in the same phase. Some plans
    /// from the first versions don't, and theirs can't change without moving what the runner has already planned around.
    /// </summary>
    public static bool KeepsItsWeeks(PlanBuilder builder, SavedPlan saved, IReadOnlyList<CoachDecision> calls)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(saved);
        if (saved.Inputs.Level is not null) return true;
        try
        {
            return Weeks(saved.Inputs).SequenceEqual(Weeks(saved.Inputs.WithLevel(TrainingLevel.Medium, null)));
        }
        catch (DomainException)
        {
            return false;
        }

        IEnumerable<(DateOnly, TrainingPhase)> Weeks(SavedPlanInputs inputs) =>
            builder.BuildPlan(SavedPlanMapping.ToQuery(inputs), calls, breaks: saved.Breaks).Weeks.Select(w => (w.StartDate, w.Phase));
    }

    /// <summary>Away, or in the easy running after a break or a rebuild. Until then there's no normal week to change from.</summary>
    private static bool IsComingBack(SavedPlan saved, DateOnly today)
    {
        var from = NextMonday(today);
        if (saved.Breaks.Any(b => b.From < from && today < b.Back.AddDays(TrainingBreaks.For(b, saved.Breaks).EasyDays))) return true;
        if (saved.Inputs.Replan is not { } replan) return false;
        // The plan restarts the Monday after a setback, with a week of easy running after illness and two after injury.
        var restart = replan.From.AddDays((8 - (int)replan.From.DayOfWeek) % 7);
        return today < restart.AddDays(7 * replan.Setback switch { Setback.Illness => 1, Setback.Injury => 2, _ => 0 });
    }

    private static bool IsBuilding(PlanWeek week) => week.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak;
}

internal sealed class GetPlanLevelHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, TimeProvider time)
    : IRequestHandler<GetPlanLevelQuery, PlanLevelDto>
{
    // Fewer known weeks than this say too little about a normal one, so what the runner typed stands.
    private const int LeastKnownWeeks = PrivateObservedTraining.RequiredCompleteWeeks;

    public async Task<PlanLevelDto> Handle(GetPlanLevelQuery request, CancellationToken cancellationToken)
    {
        var saved = await OwnPlan.FindAsync(db, current, request.PlanId, cancellationToken);
        if (saved.Prescription is not null) return new(null, null, CanChange: false, LevelRules.Private);
        var runner = await current.FindAsync(cancellationToken) ?? throw new NotFoundException("Runner", "me");
        var today = CoachCalls.LocalToday(runner, time);
        var calls = await CoachCalls.ForAsync(db, saved.Id, cancellationToken);
        var start = LevelRules.Start.Of(builder.BuildPlan(saved, calls, paceDate: today, original: true), today);
        var recent = await LevelCheckIns.RecentAsync(db, saved, today, cancellationToken);
        var whyNot = LevelRules.WhyNot(saved, start, recent, today) ?? (start.HasBegun && !LevelRules.KeepsItsWeeks(builder, saved, calls) ? LevelRules.NextPlan : null);
        if (whyNot is not null) return new(saved.Inputs.Level, saved.Inputs.Workouts, CanChange: false, whyNot);

        var suggestion = await SuggestAsync(saved, runner, today, cancellationToken);
        return new(saved.Inputs.Level, saved.Inputs.Workouts, CanChange: true, null, suggestion?.Level, suggestion?.Reason);
    }

    /// <summary>
    /// From the runs Taperday holds now, synced ones included, so it's worked out on each read and never stored or logged.
    /// Weeks with nothing on record are left out; with too few known, it goes by the distance the runner typed.
    /// </summary>
    private async Task<LevelSuggestion?> SuggestAsync(SavedPlan saved, Runner runner, DateOnly today, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var from = today.AddDays(-PrivateObservedTraining.WindowDays);
        var checkIns = await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == saved.Id && c.Date >= from && c.Date <= today).ToListAsync(cancellationToken);
        var runs = await db.Activities.AsNoTracking().Visible(now)
            .Where(a => a.RunnerId == runner.Id && a.LocalDate >= from && a.LocalDate <= today).ToListAsync(cancellationToken);
        var parameters = builder.ParametersOf(SavedPlanMapping.ToQuery(saved));
        var training = PrivateObservedTraining.Assess(parameters.RaceDistance.Kilometres, today, now, runs, checkIns, [], []).Training;
        return Suggest(parameters, training);
    }

    internal static LevelSuggestion? Suggest(PlanParameters parameters, PrivateTrainingSnapshot training)
    {
        // A few days of runs don't show how long a runner's long runs are, any more than how much they run.
        if (training.CompleteWeeks < LeastKnownWeeks) return TrainingPlanGenerator.SuggestLevel(parameters);
        return TrainingPlanGenerator.SuggestLevel(parameters with { CurrentWeeklyKm = Math.Min(300, training.TypicalWeeklyKm) }, training.LongestRunKm > 0 ? training.LongestRunKm : null);
    }
}

/// <summary>What the runner said about their last days of running: their own answers, never a recording.</summary>
internal static class LevelCheckIns
{
    public static async Task<IReadOnlyList<SessionCheckIn>> RecentAsync(IApplicationDbContext db, SavedPlan saved, DateOnly today, CancellationToken cancellationToken)
    {
        var from = today.AddDays(-LevelRules.RecentDays);
        return await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id && c.Date > from && c.Date <= today).ToListAsync(cancellationToken);
    }
}

/// <summary>Previews a change of level and, with the token of the preview the runner saw, saves exactly that.</summary>
internal sealed class ChangeLevelHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, PlanCoach coach, TimeProvider time)
    : IRequestHandler<PreviewLevelCommand, LevelPreviewDto>, IRequestHandler<ChangeLevelCommand, SavedPlanDto>
{
    public async Task<LevelPreviewDto> Handle(PreviewLevelCommand request, CancellationToken cancellationToken) =>
        (await ReviewAsync(request.PlanId, request.Level!.Value, request.Workouts, null, cancellationToken)).Preview;

    public async Task<SavedPlanDto> Handle(ChangeLevelCommand request, CancellationToken cancellationToken) =>
        (await ReviewAsync(request.PlanId, request.Level!.Value, request.Workouts, request.Token, cancellationToken)).Plan;

    private async Task<(LevelPreviewDto Preview, SavedPlanDto Plan)> ReviewAsync(Guid id, TrainingLevel level, TrainingLevel? workouts, string? acceptToken, CancellationToken cancellationToken)
    {
        workouts = workouts == level ? null : workouts;
        var saved = await OwnPlan.FindAsync(db, current, id, cancellationToken);
        if (saved.Prescription is not null) Refuse(LevelRules.Private);
        var runner = await current.FindAsync(cancellationToken) ?? throw new NotFoundException("Runner", "me");
        var today = CoachCalls.LocalToday(runner, time);
        var calls = await CoachCalls.ForAsync(db, saved.Id, cancellationToken);
        var start = LevelRules.Start.Of(builder.BuildPlan(saved, calls, paceDate: today, original: true), today);
        Refuse(LevelRules.Finish(saved, start.Plan.RaceDate, today));

        // Before any other refusal, so an answer to an old preview always says the plan has changed.
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { saved.Id, saved.Version, today, calls, saved.Inputs.GoalTime, saved.Inputs.GeneratorVersion, start.Plan.RaceDate, level, workouts, start.From, start.Change }))));
        if (acceptToken is not null && !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(acceptToken), Encoding.UTF8.GetBytes(token)))
            throw new ConflictException("level_changed", "Your plan has changed since you looked. Check the new weeks again.");

        var recent = await LevelCheckIns.RecentAsync(db, saved, today, cancellationToken);
        Refuse(LevelRules.WhyNot(saved, start, recent, today));
        if (saved.Inputs.Level == level && saved.Inputs.Workouts == workouts) Refuse(LevelRules.NothingNew);
        if (start.HasBegun && !LevelRules.KeepsItsWeeks(builder, saved, calls)) Refuse(LevelRules.NextPlan);

        var now = saved.Inputs;
        var before = PlanEffort.Of(start.Plan, FirstWeek(start));
        var goalPaceKm = PlanCoach.NextRacePaceKm(builder.Build(saved, calls, saved.Adjustments, today), start.From);
        if (acceptToken is not null) db.SavedPlans.Attach(saved);
        if (start.HasBegun)
        {
            // This week stays as the runner has it, days to come included, so everything before the change is kept as it is now.
            if (acceptToken is not null) await PlanHistory.RememberAsync(db, builder, saved, calls, start.From, cancellationToken);
            else saved.RememberPast(PlanHistory.Past(builder, saved, calls, start.From));
        }

        saved.ChangeLevel(level, workouts, start.Change, start.From);
        // Built from the plan as it would be saved, and before it is: what's previewed is what's kept.
        var changed = builder.BuildPlan(saved, calls, paceDate: today, original: true);
        var after = PlanEffort.Of(changed, FirstWeek(start));
        var plan = builder.Build(saved, calls, saved.Adjustments, today);
        if (LevelRules.IsHarder(now, level, workouts, before, after))
        {
            // Nothing is easier than Easy, so that's not what a runner who chose it is told to do instead.
            var easiest = level == TrainingLevel.Easy && workouts is null;
            var whyNot = LevelRules.WhyNotHarder(start, recent);
            Refuse(easiest && whyNot == LevelRules.NoTimeToBuild ? LevelRules.TooClose : whyNot);
            // Before the first run there's nothing logged to go by, as when a plan is first built.
            if (start.HasBegun && PlanCoach.NextRacePaceKm(plan, start.From) > goalPaceKm && !await coach.CanEnterAsync(saved, runner, calls, plan, start.From, cancellationToken))
                Refuse(easiest ? LevelRules.NextPlan : LevelRules.GoalPaceFirst);
        }

        if (acceptToken is not null) await db.SaveChangesAsync(cancellationToken);
        return (new(token, start.From, level, workouts, before, after, [.. plan.Weeks.Where(w => w.StartDate >= FirstWeek(start))],
                [.. changed.Warnings.Select(w => new PlanWarningDto(w.Code, w.Message))]),
            new(saved.Id, saved.Name, saved.CreatedAt, SavedPlanMapping.ToQuery(saved), plan, saved.Status, [.. calls.Select(CoachNoteDto.From)], PlanAnswers.StampOf(saved)));
    }

    /// <summary>A plan that starts mid-week changes from that day, in the week it falls in.</summary>
    private static DateOnly FirstWeek(LevelRules.Start start) => start.From.AddDays(-(((int)start.From.DayOfWeek + 6) % 7));

    private static void Refuse(string? reason)
    {
        if (reason is not null) throw new DomainException(reason);
    }
}
