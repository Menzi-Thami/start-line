using System.Globalization;
using FluentValidation;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Races;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Races;
using StartLine.Domain.Running;

namespace StartLine.Application.Features.Plans;

/// <summary>
/// Turns plan inputs into a plan: resolves the race (catalogue or custom), runs the generator and adds
/// caveats about unconfirmed race details. Shared by the anonymous builder and saved plans, because a
/// handler must never dispatch another handler.
/// </summary>
internal sealed class PlanBuilder(IRaceCatalogue catalogue, TimeProvider timeProvider)
{
    /// <param name="coaching">The coach's calls, for a saved plan. A plan from a link has none.</param>
    public TrainingPlanDto Build(GeneratePlanQuery request, IReadOnlyList<CoachDecision>? coaching = null, IReadOnlyList<SessionRevision>? adjustments = null, DateOnly? paceDate = null, PastTraining? past = null,
        IReadOnlyList<TrainingBreak>? breaks = null, IReadOnlyList<RunOnAnotherDay>? ranElsewhere = null)
    {
        breaks ??= HolidaysOf(request);
        var (written, parameters, race) = Generate(request, coaching, paceDate, breaks);
        var plan = WithBreaks(past?.LayKept(written) ?? written, parameters, breaks, written);
        var outlook = TrainingPlanGenerator.AssessGoal(parameters, plan, timeProvider.Today(), RecentResultOf(request), written);
        var dto = TrainingPlanDto.From(RunOnAnotherDay.Lay(TrainingBreaks.Forget(RemainingWeek.Apply(past?.Apply(plan, keepEarlier: breaks.Count > 0, breaks) ?? plan, adjustments), breaks), ranElsewhere ?? []), race.Summary, outlook) with { Adjustments = adjustments };
        return race.Caveats.Count == 0 ? dto : dto with { Warnings = [.. race.Caveats, .. dto.Warnings] };
    }

    /// <summary>The plan itself, for features that need more than the public shape of it (such as each session's structure).</summary>
    public TrainingPlan BuildPlan(GeneratePlanQuery request, IReadOnlyList<CoachDecision>? coaching = null, IReadOnlyList<SessionRevision>? adjustments = null, DateOnly? paceDate = null,
        IReadOnlyList<TrainingBreak>? breaks = null)
    {
        var (plan, parameters, _) = Generate(request, coaching, paceDate, breaks);
        return RemainingWeek.Apply(WithBreaks(plan, parameters, breaks), adjustments);
    }

    /// <summary>What the generator is asked for, for rules that judge the answers rather than the plan.</summary>
    public PlanParameters ParametersOf(GeneratePlanQuery request) => ParametersOf(request, ResolveRace(request), null, null);

    /// <summary>The canonical resolver for every persisted plan. Callers must first scope ownership.</summary>
    /// <param name="original">The plan without the runner's changes, and with every run on the day it was planned.</param>
    public TrainingPlan BuildPlan(SavedPlan saved, IReadOnlyList<CoachDecision>? coaching = null,
        IReadOnlyList<SessionRevision>? adjustments = null, DateOnly? paceDate = null, bool original = false)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var changes = original ? null : adjustments ?? saved.Adjustments;
        var plan = BuildUnlogged(saved, coaching, changes, paceDate);
        return original ? plan : saved.AsRun(plan);
    }

    private TrainingPlan BuildUnlogged(SavedPlan saved, IReadOnlyList<CoachDecision>? coaching, IReadOnlyList<SessionRevision>? changes, DateOnly? paceDate)
    {
        if (saved.Prescription is not { } prescription)
        {
            var (generated, parameters, _) = Generate(SavedPlanMapping.ToQuery(saved), coaching, paceDate, saved.Breaks);
            var written = WithBreaks(saved.Past?.LayKept(generated) ?? generated, parameters, saved.Breaks, generated);
            return TrainingBreaks.Forget(RemainingWeek.Apply(saved.Past?.Apply(written, keepEarlier: saved.Breaks.Count > 0, saved.Breaks) ?? written, changes), saved.Breaks);
        }

        // A prescription is authoritative. Generic coaching and replan must never rewrite its steps or pace bands.
        var baseline = Generate(SavedPlanMapping.ToQuery(saved), null, paceDate).Plan;
        var moved = prescription with { Sessions = [.. prescription.Sessions.Select(s => saved.GymMoves.SingleOrDefault(m => m.SessionId == s.Id) is { } move ? s with { Date = move.Date } : s)] };
        // A break only lays over a prescription: the sessions its coach wrote are kept, and come back if the break changes.
        return RemainingWeek.Apply(TrainingBreaks.Apply(moved.Apply(baseline), saved.Breaks), changes);
    }

    /// <summary>How big an ask the runner's goal is with these breaks, or none.</summary>
    public GoalFeasibility Feasibility(SavedPlan saved, IReadOnlyList<CoachDecision> coaching, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var query = SavedPlanMapping.ToQuery(saved);
        var isPrivate = saved.Prescription is not null;
        var (generated, parameters, _) = Generate(query, isPrivate ? null : coaching, today, saved.Breaks);
        var written = isPrivate ? saved.Prescription!.Apply(generated) : generated;
        var plan = isPrivate ? TrainingBreaks.Apply(written, saved.Breaks) : WithBreaks(written, parameters, saved.Breaks);
        return TrainingPlanGenerator.AssessGoal(parameters, plan, today, RecentResultOf(query), written).Feasibility;
    }

    /// <summary>Whether a break, or the way back from one, changes what a private prescription asks for on these days.</summary>
    public bool BreakChanges(SavedPlan saved, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return saved is { Prescription: { } prescription, Breaks.Count: > 0 }
            && TrainingBreaks.Changes(prescription.Apply(Generate(SavedPlanMapping.ToQuery(saved), null, null).Plan), saved.Breaks, from, to);
    }

    /// <summary>
    /// The plan with the runner's breaks laid over it. After more than four weeks away the rest of the plan is built again
    /// from where they'll be, with the same rules as a replan; if the race is too close for that, the way back is only eased.
    /// </summary>
    private static TrainingPlan WithBreaks(TrainingPlan written, PlanParameters parameters, IReadOnlyList<TrainingBreak>? breaks, TrainingPlan? generated = null)
    {
        if (breaks is not { Count: > 0 }) return written;
        var hasLevels = parameters.GeneratorVersion >= TrainingPlanGenerator.LevelsVersion;
        TrainingPlan Laid(TrainingPlan plan, DateOnly? from, TrainingPlan? generated = null)
        {
            var laid = TrainingBreaks.Apply(plan, breaks, from, growsFromReal: hasLevels, generated);
            return hasLevels ? TrainingPlanGenerator.WarnedAfterBreaks(written, laid) : laid;
        }

        // A rebuild the runner asked for since they came back already starts from where they are.
        var rebuiltFrom = parameters.Replan?.From;
        var longest = breaks.OrderBy(b => b.From).LastOrDefault(b => TrainingBreaks.For(b, breaks).Kind == BreakReturn.Reassess);
        if (longest is null || rebuiltFrom >= longest.Back
            || TrainingBreaks.Before(written, TrainingBreaks.RunUpTo(longest, breaks)[0].From) is not { } before)
            return Laid(written, rebuiltFrom, generated);

        var startKm = before.WeekKm * longest.FitnessShare * TrainingBreaks.For(longest, breaks).StartShare;
        var setback = longest.Reason switch { BreakReason.Illness => Setback.Illness, BreakReason.Injury => Setback.Injury, _ => Setback.MissedTraining };
        try
        {
            // A replan starts a tenth above what the runner last ran, so it's told a tenth less.
            var rebuilt = TrainingPlanGenerator.Generate(parameters with
            {
                Replan = new PlanReplan(longest.Back, setback, Math.Round(startKm / 1.1, 1)),
                ReplanGoal = parameters.ReplanGoal ?? parameters.GoalTime,
            });
            var monday = longest.Back.AddDays(-(((int)longest.Back.DayOfWeek + 6) % 7));
            var plan = written with
            {
                Weeks = [.. written.Weeks.Where(w => w.StartDate < monday), .. rebuilt.Weeks.Where(w => w.StartDate >= monday)],
                Warnings = [.. written.Warnings, .. rebuilt.Warnings.Where(w => !written.Warnings.Any(o => o.Code == w.Code))],
                SuggestedGoal = rebuilt.SuggestedGoal ?? written.SuggestedGoal,
            };
            return Laid(plan, longest.Back);
        }
        catch (Domain.Common.DomainException)
        {
            return Laid(written, rebuiltFrom, generated);
        }
    }

    /// <summary>Holidays entered while building a plan, before there's a saved plan to keep them.</summary>
    public static IReadOnlyList<TrainingBreak> HolidaysOf(GeneratePlanQuery request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return [.. (request.Holidays ?? []).OrderBy(h => h.From).Select((h, i) => new TrainingBreak(new Guid(i + 1, 0, 0, new byte[8]), h.From, h.Back, BreakReason.Holiday, h.Activity, KnownFromTheStart: true))];
    }

    // A holiday this long is a recovery week in itself, in every week it takes most of.
    private const int RecoveryWeekFromDays = 4;

    private static List<DateOnly> RecoveryWeeks(IReadOnlyList<TrainingBreak>? breaks) =>
        [.. (breaks ?? []).Where(b => b.KnownFromTheStart && b.Length >= RecoveryWeekFromDays)
            .SelectMany(b => Enumerable.Range(0, b.Length).Select(b.From.AddDays))
            .GroupBy(d => d.AddDays(-(((int)d.DayOfWeek + 6) % 7))).Where(g => g.Count() >= RecoveryWeekFromDays).Select(g => g.Key)];

    public TrainingPlanDto Build(SavedPlan saved, IReadOnlyList<CoachDecision>? coaching = null,
        IReadOnlyList<SessionRevision>? adjustments = null, DateOnly? paceDate = null)
    {
        ArgumentNullException.ThrowIfNull(saved);
        if (saved.Prescription is null) return Build(SavedPlanMapping.ToQuery(saved), coaching, adjustments ?? saved.Adjustments, paceDate, saved.Past, saved.Breaks, saved.RanElsewhere);
        var plan = BuildPlan(saved, coaching, adjustments, paceDate);
        var race = new RaceSummaryDto(null, saved.Inputs.RaceName ?? saved.Name, plan.RaceDate, plan.RaceDistance.Kilometres);
        var dto = TrainingPlanDto.From(plan, race) with
        {
            IsPrivate = true,
            Adjustments = adjustments ?? saved.Adjustments,
            Paces = [.. saved.Prescription.Paces.OrderBy(p => p.Zone).Select(p => new PaceZoneDto(p.Zone, p.FastestSecondsPerKm, p.SlowestSecondsPerKm))]
        };
        var sessions = plan.Weeks.SelectMany(w => w.Sessions).ToDictionary(s => (s.Date, s.Type));
        return dto with
        {
            Weeks = [.. dto.Weeks.Select(w => w with { Sessions = [.. w.Sessions.Select(s =>
        {
            var origin = saved.RanElsewhere.LastOrDefault(r => r.Ran == s.Date && r.Session.Type == s.Type)?.Written ?? (adjustments ?? saved.Adjustments).LastOrDefault(r => r.Date == s.Date && r.MovedFrom is not null && r.OriginalType == s.Type)?.MovedFrom ?? s.Date;
            var prescribed = saved.Prescription.Sessions.SingleOrDefault(p =>
                (saved.GymMoves.SingleOrDefault(m => m.SessionId == p.Id)?.Date ?? p.Date) == origin && (p.Type == SessionType.Strength) == (s.Type == SessionType.Strength));
            s = s with { Steps = sessions[(s.Date, s.Type)].Steps?.Select(ExactStep).ToList() ?? [] };
            return prescribed is null ? s : s with { PrescriptionId = prescribed.Id, TargetRpe = s.Type == prescribed.Type ? prescribed.TargetRpe : Math.Min(prescribed.TargetRpe, ExpectedEffort.For(s.Type)?.High ?? prescribed.TargetRpe), Gym = prescribed.Gym,
                GymDone = saved.GymCompletions.Any(c => c.SessionId == prescribed.Id) };
        })] })]
        };
    }

    // Public DTO rounding stays unchanged. Private watch steps and bands retain the supplied numbers.
    private static SessionStepDto ExactStep(SessionStep step) => new(step.Kind, step.DistanceKm, step.Duration?.TotalSeconds, step.Zone,
        step.Pace?.Fastest.SecondsPerKilometre, step.Pace?.Slowest.SecondsPerKilometre, step.Effort, step.Times,
        step.Block?.Select(ExactStep).ToList() ?? []);

    private static RecentResult? RecentResultOf(GeneratePlanQuery request) =>
        request is { RecentResultKm: { } km, RecentResultTime: { } time, RecentResultDate: { } date }
            ? new RecentResult(Distance.FromKilometres(km), time, date)
            : null;

    private (TrainingPlan Plan, PlanParameters Parameters, (Distance Distance, DateOnly Date, RaceSummaryDto Summary, IReadOnlyList<PlanWarningDto> Caveats) Race) Generate(
        GeneratePlanQuery request, IReadOnlyList<CoachDecision>? coaching, DateOnly? paceDate, IReadOnlyList<TrainingBreak>? breaks = null)
    {
        var race = ResolveRace(request);
        var parameters = ParametersOf(request, race, coaching, breaks);
        var plan = TrainingPlanGenerator.Generate(parameters);
        var active = (coaching ?? []).Where(c => c.WeekStart <= (paceDate ?? timeProvider.Today())).ToList();
        if (active.Count < (coaching?.Count ?? 0))
        {
            parameters = parameters with { Coaching = active };
            var current = TrainingPlanGenerator.Generate(parameters);
            plan = plan with
            {
                Paces = current.Paces,
                SuggestedGoal = current.SuggestedGoal,
                Warnings = [.. plan.Warnings.Where(w => w.Code != "goal-within-reach"), .. current.Warnings.Where(w => w.Code == "goal-within-reach")]
            };
        }
        return (plan, parameters, race);
    }

    private PlanParameters ParametersOf(
        GeneratePlanQuery request, (Distance Distance, DateOnly Date, RaceSummaryDto, IReadOnlyList<PlanWarningDto>) race, IReadOnlyList<CoachDecision>? coaching, IReadOnlyList<TrainingBreak>? breaks) => new(
            race.Distance,
            request.GoalTime,
            race.Date,
            request.PlanFrom ?? timeProvider.Today(),
            request.RunDays,
            request.LongRunDay,
            request.CurrentWeeklyKm,
            request.Experience,
            request.StrengthDays,
            request is { ReplanFrom: { } from, Setback: { } setback } ? new PlanReplan(from, setback, request.RecentWeeklyKm) : null,
            coaching,
            request.Version ?? TrainingPlanGenerator.OriginalVersion,
            request.StartOn,
            request.RunWalk ?? RunWalkMode.Auto,
            request.ReplanGoal,
            RecoveryWeeks(breaks),
            Level: request.Level ?? TrainingLevel.Medium,
            Workouts: request.Workouts,
            Switch: (request.LevelFrom, request.LevelFromKm, request.LevelFromLongKm) is ({ } monday, { } weekKm, { } longKm) ? new PlanSwitch(monday, weekKm, longKm) : null);

    private (Distance Distance, DateOnly Date, RaceSummaryDto Summary, IReadOnlyList<PlanWarningDto> Caveats) ResolveRace(GeneratePlanQuery request)
    {
        if (!string.IsNullOrWhiteSpace(request.RaceSlug))
        {
            var race = catalogue.FindBySlug(request.RaceSlug);
            if (race is null)
            {
                if (request.DistanceKm is not > 0 || request.RaceDate is null)
                    throw new NotFoundException("Race", request.RaceSlug);
                return SnapshotRace(request);
            }
            List<PlanWarningDto> caveats = [];
            if (race.DateStatus == DateStatus.Provisional)
            {
                caveats.Add(new("date-provisional",
                    $"{race.Name}'s date isn't confirmed by the organiser yet. If it moves, open your plan link again and the plan moves with it."));
            }

            if (!race.DistanceConfirmed)
            {
                caveats.Add(new("distance-provisional",
                    $"{race.Name}'s official distance isn't confirmed yet. The plan uses about {race.Distance.Kilometres.ToString("0.#", CultureInfo.InvariantCulture)} km, which makes little difference to the training."));
            }

            return (race.Distance, race.Date, new RaceSummaryDto(race.Slug, race.Name, race.Date, race.Distance.Kilometres), caveats);
        }

        return SnapshotRace(request);
    }

    private static (Distance Distance, DateOnly Date, RaceSummaryDto Summary, IReadOnlyList<PlanWarningDto> Caveats) SnapshotRace(GeneratePlanQuery request)
    {
        var distance = Distance.FromKilometres(request.DistanceKm!.Value);
        var date = request.RaceDate!.Value;
        var name = string.IsNullOrWhiteSpace(request.RaceName) ? "Your race" : request.RaceName.Trim();
        return (distance, date, new RaceSummaryDto(request.RaceSlug, name, date, distance.Kilometres), []);
    }
}
