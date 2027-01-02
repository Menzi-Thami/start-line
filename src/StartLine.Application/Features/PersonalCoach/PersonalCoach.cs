using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Activities;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Notifications;
using StartLine.Application.Features.Plans;
using StartLine.Application.Features.PrivateCoachPilot;
using StartLine.Domain.Coaching;
using StartLine.Domain.Notifications;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;

namespace StartLine.Application.Features.PersonalCoach;

/// <summary>Permitted background coaching decisions.</summary>
public enum WeeklyChoice { Build, Hold, Recover }

public interface IWeeklyAdvisor
{
    Task<WeeklyChoice?> ChooseAsync(PersonalWeekReview current, PersonalWeekReview previous, CoachChange proposal,
        CancellationToken cancellationToken);
}

public sealed record PersonalTrainingData(IReadOnlyList<PersonalRun> Runs, IReadOnlyList<PersonalRecovery> Recovery)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Domain.Activities.ActivityRecording> Originals { get; init; } = [];

    /// <summary>Strength sessions the watch recorded: a day and how long, nothing more.</summary>
    public IReadOnlyList<PersonalGymSession> Gym { get; init; } = [];
}

/// <summary>Reads one runner's own watch data for a span of days (both inclusive, the runner's local dates).</summary>
public interface IPersonalTrainingData
{
    Task<PersonalTrainingData> ReadAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken);
}

/// <summary>
/// Who the personal coach is for. It is one runner's own coach: off unless switched on and pointed at their account, and
/// only for an account with private plans turned on.
/// </summary>
public interface IPersonalCoachSettings
{
    bool Enabled { get; }

    Guid? RunnerId { get; }

    /// <summary>Used when the runner hasn't set a max heart rate in Taperday.</summary>
    int? MaxHeartRate { get; }

    /// <summary>
    /// The coordinated weekly engine (<see cref="WeeklyPlanner"/>) for the configured runner's private plan. Off by default;
    /// turning it off is the kill switch back to the single-change review, and leaves no pending write behind.
    /// </summary>
    bool WeeklyPlans => false;

    /// <summary>An OpenAI API key and model are both set. Never the values themselves.</summary>
    bool AiConfigured => false;

    /// <summary>The configured model name (not a secret), for the owner's status check.</summary>
    string? AiModel => null;
}

/// <summary>Runs the week's review when it is due. The hosted worker calls it on a timer.</summary>
public interface IPersonalCoach
{
    Task<bool> RunDueAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>
/// Every Sunday evening (the runner's own time), reviews the training week just finished against their current private
/// plan and their optional check-ins, keeps the review for Home with at most one suggested change for the coming week,
/// and sends a push saying it's ready (nothing about the plan travels in the push). It never changes the plan: the runner
/// accepts or declines the suggestion. If the Sunday run hasn't synced by midnight, Monday morning catches up.
/// Claimed per runner and week, so it happens once however many instances run it.
/// </summary>
internal sealed partial class PersonalCoachRunner(
    IApplicationDbContext db,
    IPersonalCoachSettings settings,
    IPersonalTrainingData data,
    NotificationDeliverer deliverer,
    ILogger<PersonalCoachRunner> logger,
    IPrivateCoachPilotSettings pilot,
    IWeeklyAdvisor advisor,
    PlanBuilder builder,
    IWeeklyPlanAdvisor planAdvisor,
    IServiceScopeFactory scopes) : IPersonalCoach
{
    /// <summary>The review opens at 22:00 on the runner's Sunday, once the day's training has synced.</summary>
    public const int SundayFromHour = 22;

    /// <summary>A review the Sunday evening couldn't finish is caught up until noon on Monday.</summary>
    public const int LastHour = 11;
    public const int DefaultMaxHeartRate = 190;

    /// <summary>The Monday of the week to review, or null outside Sunday evening and Monday morning.</summary>
    public static DateOnly? WeekDue(Runner runner, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(runner);
        var local = TimeZoneInfo.ConvertTime(now, TimeProviderExtensions.ZoneOf(runner.TimeZone));
        var date = DateOnly.FromDateTime(local.Date);
        return local.DayOfWeek switch
        {
            DayOfWeek.Sunday when local.Hour >= SundayFromHour => date.AddDays(-6),
            DayOfWeek.Monday when local.Hour <= LastHour => date.AddDays(-7),
            _ => null,
        };
    }

    public async Task<bool> RunDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!settings.Enabled || settings.RunnerId is not { } runnerId) return false;
        var runner = await db.Runners.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runnerId, cancellationToken);
        if (runner is not { PrivatePrescriptionsEnabled: true } || WeekDue(runner, now) is not { } week) return false;
        var saved = await db.SavedPlans.AsNoTracking().SingleOrDefaultAsync(p => p.RunnerId == runnerId && p.Status == SavedPlanStatus.Active, cancellationToken);
        if (saved?.Prescription is null) return false;
        // Neither a week on a break nor the gentler ones after it say how the training is going, and there's nothing to change in them.
        if (builder.BreakChanges(saved, week, week.AddDays(13))) return false;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeProviderExtensions.ZoneOf(runner.TimeZone)).Date);
        var sunday = week.AddDays(6);

        var zone = TimeProviderExtensions.ZoneOf(runner.TimeZone);
        PersonalTrainingData? early = null;
        if (today == sunday)
        {
            // Sunday evening: review only once the week's last planned run is in. Otherwise wait for Monday's catch-up,
            // so a run that hasn't synced yet is never read as missed.
            if (await db.PersonalCoachWeeks.AsNoTracking().AnyAsync(w => w.RunnerId == runnerId && w.WeekStart == week, cancellationToken)) return false;
            early = await data.ReadAsync(week.AddDays(-28), sunday, cancellationToken);
            var weekHistory = await PlanHistory.LoadAsync(db, saved, week, zone, early.Originals, cancellationToken);
            var lastPlanned = (weekHistory.Sessions(week, sunday) ?? saved.Prescription.Sessions).Where(s => s.Type != SessionType.Strength && s.Date >= week && s.Date <= sunday).Select(s => s.Date).DefaultIfEmpty().Max();
            if (lastPlanned != default && !early.Runs.Any(r => r.Date >= lastPlanned && r.Date <= sunday)) return false;
        }

        if (await ClaimAsync(runnerId, week, now, cancellationToken) is not { } claim)
        {
            // A previous pass may have saved the review but stopped before queuing its push.
            var completed = await db.PersonalCoachWeeks.AsNoTracking()
                .Where(w => w.RunnerId == runnerId && w.WeekStart == week && w.Status == PersonalCoachWeekStatus.Done)
                .Select(w => new { w.SavedPlanId, w.CompletedAt }).SingleOrDefaultAsync(cancellationToken);
            if (completed?.SavedPlanId is { } planId && planId == saved.Id && completed.CompletedAt is { } completedAt)
                await TryNotifyAsync(runnerId, planId, week, completedAt, cancellationToken);
            return false;
        }

        PersonalWeekReview review;
        PersonalTrainingData read;
        PlanHistory history;
        try
        {
            read = early ?? await data.ReadAsync(week.AddDays(-28), sunday, cancellationToken);
            history = await PlanHistory.LoadAsync(db, saved, week.AddDays(-28), zone, read.Originals, cancellationToken);
            var previous = await db.PersonalCoachWeeks.AsNoTracking()
                .Where(w => w.RunnerId == runnerId && w.SavedPlanId == saved.Id && w.WeekStart == week.AddDays(-7) && w.Status == PersonalCoachWeekStatus.Done)
                .Select(w => w.Review).SingleOrDefaultAsync(cancellationToken);
            var feedback = await FeedbackAsync(history, week, sunday, cancellationToken);
            var notHard = saved.PilotRecordingFeedback.Where(f => !f.HardEffort).Select(f => f.ActivityId).ToList();
            var trainingOnly = notHard.Count == 0 ? [] : await db.Activities.AsNoTracking()
                .Where(a => a.RunnerId == runnerId && a.LocalDate >= week && a.LocalDate <= sunday && notHard.Contains(a.Id)).Select(a => a.LocalDate).ToListAsync(cancellationToken);
            var race = saved.Prescription.Sessions.Single(s => s.Type == SessionType.Race);
            var limits = PersonalCoachLimits.FromMaxHeartRate(runner.MaxHeartRate ?? settings.MaxHeartRate ?? DefaultMaxHeartRate);
            review = Domain.Coaching.PersonalCoach.Review(new PersonalWeekInput(week, today, race.Date, saved.Prescription,
                read.Runs, read.Recovery, limits, ProtectedDates(saved), previous)
            {
                RaceKm = race.DistanceKm,
                Goal = saved.Inputs.GoalTime,
                Feedback = feedback,
                TrainingOnlyDays = trainingOnly.ToHashSet(),
                PastSessions = history.Sessions(week.AddDays(-28), sunday),
                PlanChanged = history.ChangedBetween(week, sunday),
            });

            if (settings.WeeklyPlans)
                review = await WeeklyPlanAsync(runner, saved, history, review, read, today, cancellationToken);
            else if (previous is not null && pilot.Enabled && pilot.RunnerId == runnerId && saved.PilotConsent.AssistantAccess
                && !Domain.Coaching.PersonalCoach.FeedbackBlocksProgression(saved.Prescription, feedback))
            {
                var blocked = ProtectedDates(saved);
                blocked.UnionWith(await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id && c.Date >= today)
                    .Select(c => c.Date).ToListAsync(cancellationToken));
                var proposal = MarathonProgression.Propose(saved.Prescription, review, previous, today, blocked, saved.Inputs.GoalTime, saved.RaceAim);
                if (proposal is not null)
                {
                    var baseline = builder.BuildPlan(SavedPlanMapping.ToQuery(saved));
                    if (!baseline.Weeks.Any(w => w.StartDate >= review.TargetWeek && w.StartDate < review.TargetWeek.AddDays(7)
                        && (w.IsCutback || w.Phase is TrainingPhase.Taper or TrainingPhase.RaceWeek)))
                    {
                        try
                        {
                            Revised(saved, proposal, today, blocked).Validate(baseline, baseline.StartDate);
                            var choice = pilot.GarminAssistantRunnerId == runnerId
                                ? await advisor.ChooseAsync(review, previous, proposal, cancellationToken) : null;
                            var note = choice switch
                            {
                                WeeklyChoice.Build => "AI review supports this progression based on two weeks of training.",
                                WeeklyChoice.Recover => "AI review suggests holding the plan and checking recovery before building.",
                                WeeklyChoice.Hold => "AI review found insufficient evidence for an increase this week.",
                                _ => "Based on two weeks of training using Taperday rules only.",
                            };
                            var hold = choice is WeeklyChoice.Hold or WeeklyChoice.Recover;
                            review = review with
                            {
                                Verdict = hold ? PersonalVerdict.Hold : review.Verdict,
                                Suggestion = hold ? CoachSuggestionStatus.None : CoachSuggestionStatus.Pending,
                                Change = hold ? CoachChange.None : proposal with { PlanStamp = Convert.ToBase64String(saved.Version) },
                                EvidenceNotes = [.. review.EvidenceNotes, note],
                            };
                        }
                        catch (Domain.Common.DomainException)
                        {
                            // Keep the ordinary weekly review if the candidate fails prescription validation.
                        }
                    }
                }
            }
            // Worked out for this target. A new one moves the same paces, so it can't be accepted on top of that.
            if (review.Change.Kind == CoachChangeKind.Paces) review = review with { Change = review.Change with { GoalSeconds = (int)saved.Inputs.GoalTime.TotalSeconds } };
            claim.Complete(saved.Id, review, now);
            await db.SaveChangesAsync(cancellationToken);
            LogReviewed(logger, week, review.Verdict, review.Change.Kind);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await db.PersonalCoachWeeks
                .Where(w => w.Id == claim.Id && w.Attempts == claim.Attempts && w.Status == PersonalCoachWeekStatus.Reviewing)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, PersonalCoachWeekStatus.Failed), cancellationToken);
            LogFailed(logger, week, claim.Attempts, e);
            return false;
        }

        // Only the winning review imports, never diagnostics, a retry of the push, or the lookback weeks.
        if (settings.WeeklyPlans)
        {
            foreach (var recording in read.Originals)
                await KeepRecordingAsync(runnerId, saved.Id, week, recording, history, cancellationToken);
        }
        await TryNotifyAsync(runnerId, saved.Id, week, now, cancellationToken);
        return true;
    }

    private async Task KeepRecordingAsync(Guid runnerId, Guid planId, DateOnly week, Domain.Activities.ActivityRecording recording,
        PlanHistory history, CancellationToken cancellationToken)
    {
        try
        {
            // Each import saves independently. A rejected file cannot leak tracked changes into another run or the push.
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var owner = await store.Runners.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runnerId, cancellationToken);
            if (owner is not { PrivatePrescriptionsEnabled: true } || !settings.Enabled || settings.RunnerId != runnerId) return;
            var local = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(recording.StartedAt, TimeProviderExtensions.ZoneOf(owner.TimeZone)).Date);
            if (local < week || local >= week.AddDays(7)) return;
            var active = await store.SavedPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == planId && p.RunnerId == runnerId
                && p.Status == SavedPlanStatus.Active, cancellationToken);
            if (active?.Prescription is null || local > active.Inputs.RaceDate
                || (local < active.Inputs.PlanFrom && !history.OnEarlierPlan(local))) return;
            await scope.ServiceProvider.GetRequiredService<ActivityImporter>().KeepAsync(owner, recording,
                Domain.Activities.ActivityOrigin.Upload with { RecordedOnGarmin = true }, cancellationToken);
        }
        catch (ConflictException e) when (e.Code == ActivityImporter.DuplicateCode)
        {
            // A manual file with equal or better coverage already represents this run.
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogImportFailure(logger, e.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not keep a private watch recording ({Reason}). The review is saved.")]
    private static partial void LogImportFailure(ILogger logger, string reason);

    /// <summary>
    /// The coordinated weekly engine: five assessments, a rules proposal, and (only with the owner's assistant consent)
    /// a provider's candidate checked by the same rules. Any invalid candidate is dropped whole and the rules stand.
    /// </summary>
    private async Task<PersonalWeekReview> WeeklyPlanAsync(Runner runner, SavedPlan saved, PlanHistory plans, PersonalWeekReview review,
        PersonalTrainingData read, DateOnly today, CancellationToken cancellationToken)
    {
        var forWeek = review.TargetWeek;
        var history = await db.PersonalCoachWeeks.AsNoTracking()
            .Where(w => w.RunnerId == runner.Id && w.SavedPlanId == saved.Id && w.Status == PersonalCoachWeekStatus.Done && w.WeekStart < review.WeekStart)
            .OrderByDescending(w => w.WeekStart).Take(5).Select(w => w.Review).ToListAsync(cancellationToken);
        var feedback = await FeedbackAsync(plans, forWeek.AddDays(-14), today, cancellationToken);
        var blocked = ProtectedDates(saved);
        blocked.UnionWith(await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id && c.Date >= today).Select(c => c.Date).ToListAsync(cancellationToken));
        var baseline = builder.BuildPlan(SavedPlanMapping.ToQuery(saved));
        var evidence = new WeeklyEvidence(today, forWeek, saved.Prescription!, [review, .. history.OfType<PersonalWeekReview>()], read.Runs, read.Recovery,
            feedback, blocked, (int)saved.Inputs.GoalTime.TotalSeconds)
        {
            PlannedCutback = baseline.Weeks.Any(w => w.StartDate >= forWeek && w.StartDate < forWeek.AddDays(7)
                && (w.IsCutback || w.Phase is TrainingPhase.Taper or TrainingPhase.RaceWeek)),
            MaxHeartRate = runner.MaxHeartRate ?? settings.MaxHeartRate ?? DefaultMaxHeartRate,
            PastSessions = plans.Sessions(forWeek.AddDays(-35), forWeek.AddDays(-1)),
            Gym = GymFacts.Of(saved),
        };
        var assessment = WeeklyAssessments.Assess(evidence);
        var limits = WeeklyPlanner.Limits(evidence, assessment);
        var stamp = Convert.ToBase64String(saved.Version);
        var focus = PrivateWeekFocus.Limiter(evidence, assessment) switch
        {
            TrainingLimiter.Recovery => "Recovery comes first this week.",
            TrainingLimiter.Endurance => "Late fading in long runs is what holds you back most. Hold distance while you build endurance.",
            TrainingLimiter.Speed => "Interval pace is what holds you back most: it fell short in two recent weeks. Hold mileage for now.",
            TrainingLimiter.Threshold => "Tempo pace is what holds you back most: it fell short in two recent weeks. Hold mileage for now.",
            TrainingLimiter.Mixed => "Several sessions fell short. Hold training load and reassess after recovery.",
            _ => null,
        };
        var notes = review.EvidenceNotes.ToList();
        if (focus is not null) notes.Add(focus);
        if (PrivateWeekFocus.Phase(evidence, assessment) == PrivatePhase.Recovery && focus is null && !evidence.HasEvent(forWeek))
            notes.Add("Protect this recovery week before building again.");
        notes.AddRange(GymAdaptation.Overruns(evidence, read.Gym));
        if (TrainingBlock.Outlook(evidence) is { } ahead) notes.Add(ahead);
        // Only what moving or lightening the leg day can't settle still needs the runner's own judgement.
        var settled = evidence with { Plan = GymAdaptation.Applied(evidence.Plan, GymAdaptation.Suggest(evidence, assessment)) };
        foreach (var run in settled.Plan.Sessions.Where(s => s.Date > today && s.Date >= forWeek && s.Date < forWeek.AddDays(7)
            && !blocked.Contains(s.Date) && s.Type != SessionType.Race && PrivateWeekFocus.Conflict(settled, s)))
            notes.Add(FormattableString.Invariant($"Hard lower-body work falls within two days of {evidence.Gym.DayOf(run):ddd d MMM}. Keep that run controlled."));
        review = review with { EvidenceNotes = notes };
        bool Valid(WeeklyProposal proposal)
        {
            try
            {
                var revised = WeeklyProposalRules.Apply(saved.Prescription!, proposal, today, blocked, limits, evidence.Gym);
                revised.Validate(baseline, baseline.StartDate);
                evidence.Gym.Overlay(revised).Validate(baseline, baseline.StartDate);
                return true;
            }
            catch (Domain.Common.DomainException)
            {
                return false;
            }
        }

        var rules = WeeklyPlanner.Propose(evidence, assessment, stamp, review);
        // A gym change that doesn't fit the plan never costs the runner the rest of the week's recommendation, nor the other way round.
        if (rules is not null && !Valid(rules))
            rules = rules with { Edits = [.. rules.Edits.Where(e => e.Before.Type != SessionType.Strength)] } is { Edits.Count: > 0 } runsOnly && Valid(runsOnly) ? runsOnly
                : WeeklyPlanner.OnlyGym(rules, evidence, assessment) is { } gymOnly && Valid(gymOnly) ? gymOnly : null;
        var chosen = rules;
        var outcome = "rules_only";
        // Keep the measured repeat prescription when a provider proposes a different workout.
        if (!limits.NoIncrease
            && rules?.Edits.Any(e => WeeklySpeed.Eligible(e.Before) && e.After.Steps.Any(s => s.Kind == Domain.Plans.StepKind.Repeat)) != true
            && pilot.Enabled && pilot.RunnerId == runner.Id && saved.PilotConsent.AssistantAccess)
        {
            var request = WeeklyPlanEngine.Request(evidence, assessment, limits, out var refs);
            var advice = await planAdvisor.ProposeAsync(request, cancellationToken);
            outcome = advice.Outcome;
            if (advice.Candidate is { Change: true } candidate)
            {
                try
                {
                    var proposed = WeeklyPlanner.WithGymOf(WeeklyPlanEngine.FromCandidate(candidate, refs, evidence, assessment, stamp), rules);
                    outcome = Valid(proposed) ? "provider_used" : "provider_invalid";
                    if (outcome == "provider_used") chosen = proposed;
                }
                catch (Domain.Common.DomainException)
                {
                    outcome = "provider_invalid";
                }
            }
            else if (advice.Candidate is { Change: false })
            {
                outcome = "provider_hold";
                // The provider may hold back an increase; it can never hold back easing.
                if (rules is not null && rules.Edits.Any(e => e.After.DistanceKm > e.Before.DistanceKm
                    || WeeklyOperations.WorkMinutes(e.After) > WeeklyOperations.WorkMinutes(e.Before))) chosen = WeeklyPlanner.OnlyGym(rules, evidence, assessment);
            }

            // Consent can be withdrawn while the provider is working: then its candidate is never used.
            if (chosen?.Source == ProposalSource.Provider && !(await db.SavedPlans.AsNoTracking()
                .Where(p => p.Id == saved.Id).Select(p => p.PilotConsent).SingleAsync(cancellationToken)).AssistantAccess)
            {
                chosen = rules;
                outcome = "consent_revoked";
            }
        }

        LogWeeklyPlan(logger, review.WeekStart, outcome, chosen?.Edits.Count ?? 0);
        review = review with { WeeklyOutcome = outcome };
        var noRuns = chosen is null || chosen.Edits.All(e => e.Before.Type == SessionType.Strength);
        // A good time trial is only reviewed once too: a week kept as written around another race doesn't throw its paces away.
        var holdPaces = review.TimeTrial is null ? limits.NoIncrease : WeeklyPlanner.HoldsBack(evidence, assessment);
        if (noRuns && (holdPaces || outcome == "provider_hold") && review.Change is { Kind: CoachChangeKind.Paces, PaceShiftSeconds: > 0 })
            review = review with { Change = CoachChange.None, Suggestion = CoachSuggestionStatus.None, Verdict = PersonalVerdict.Hold };
        // A slow time trial is only reviewed once, so its easier paces come before any other change. Recovery still comes first.
        if (review.Change is { Kind: CoachChangeKind.Paces, PaceShiftSeconds: < 0 } && assessment.Recovery.Status is not (RecoveryState.Stop or RecoveryState.Strained)
            && chosen is not null)
        {
            chosen = WeeklyPlanner.OnlyGym(chosen, evidence, assessment);
            noRuns = true;
        }

        if (noRuns)
        {
            // No run to change this week: once both qualifying sessions are done, the faster goal is offered as its own
            // suggestion (the existing marathon-goal check), never folded into a week of edits.
            var previous = history.OfType<PersonalWeekReview>().FirstOrDefault(w => w.WeekStart == review.WeekStart.AddDays(-7));
            if (!limits.NoIncrease && assessment.Recovery.Status == RecoveryState.Good && pilot.Enabled && pilot.RunnerId == runner.Id
                && saved.PilotConsent.AssistantAccess && previous is not null
                && MarathonProgression.Propose(saved.Prescription!, review, previous, today, blocked, saved.Inputs.GoalTime, saved.RaceAim) is { Kind: CoachChangeKind.MarathonGoal } goal)
            {
                try
                {
                    Revised(saved, goal, today, blocked).Validate(baseline, baseline.StartDate);
                    review = review with { Change = goal with { PlanStamp = stamp }, Suggestion = CoachSuggestionStatus.Pending };
                }
                catch (Domain.Common.DomainException)
                {
                    // The goal change no longer fits the plan: keep the review as it is.
                }
            }

            if (chosen is null) return review;
            // One suggestion a week: a change to paces or the goal comes before a leg day the runner can move themselves.
            if (review.Change.Kind != CoachChangeKind.None)
                return review with
                {
                    EvidenceNotes = [.. review.EvidenceNotes, .. chosen.Edits.Select(e => FormattableString.Invariant(
                    $"Leg day on {e.MovedTo ?? e.Before.Date:ddd d MMM} is best moved or kept light this week."))]
                };
        }
        chosen = chosen! with { Limits = limits, ProviderOutcome = outcome };
        return review with
        {
            Verdict = chosen.WeekKmAfter < chosen.WeekKmBefore ? PersonalVerdict.Ease : review.Verdict,
            Change = new CoachChange(CoachChangeKind.WeeklyPlan, forWeek, Summary: WeeklyPlanEngine.Summary(chosen), PlanStamp: stamp),
            Suggestion = CoachSuggestionStatus.Pending,
            Proposal = chosen,
        };
    }

    /// <summary>Check-ins for a span of days, each from the plan the runner was on that day.</summary>
    private async Task<List<PersonalFeedback>> FeedbackAsync(PlanHistory plans, DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        var ids = plans.PlanIds;
        var checkIns = await db.SessionCheckIns.AsNoTracking()
            .Where(c => ids.Contains(c.SavedPlanId) && !c.IsAdditional && c.Date >= first && c.Date <= last)
            .ToListAsync(cancellationToken);
        return [.. checkIns.Where(c => plans.On(c.Date).Id == c.SavedPlanId)
            .Select(c => new PersonalFeedback(c.Date, c.Status == CheckInStatus.Done ? c.Effort : null, c.Pain == PainLevel.ChangedRunning, c.SessionType)
            {
                Soreness = c.Soreness,
                Ill = c.Ill,
                Cramps = c.Cramps,
                Niggle = c.Pain == PainLevel.Niggle,
                NotAsPlanned = c.Status != CheckInStatus.Done,
            })];
    }

    /// <summary>The plan with one coach change in it. A faster target moves everything the runner's own new target would.</summary>
    internal static PrivatePrescription Revised(SavedPlan saved, CoachChange change, DateOnly today, IReadOnlySet<DateOnly> blocked) =>
        change is { Kind: CoachChangeKind.MarathonGoal, GoalSeconds: { } goal } ? saved.PreviewGoal(goal, today, blocked).Plan
            : PrescriptionRevision.Apply(saved.Prescription!, change, today, blocked);

    /// <summary>Dates the runner already changed themselves, and another race on the way: the coach leaves those sessions alone.</summary>
    internal static HashSet<DateOnly> ProtectedDates(SavedPlan saved) => saved.Adjustments.Select(a => a.Date)
        .Concat(saved.Adjustments.Where(a => a.MovedFrom is not null).Select(a => a.MovedFrom!.Value)).Concat(saved.Breaks.SelectMany(b => b.Dates))
        .Concat(saved.RanElsewhere.SelectMany(r => new[] { r.Written, r.Planned, r.Ran }))
        .Concat(saved.Prescription?.Sessions.Where(s => s.Event == true).Select(s => s.Date) ?? []).ToHashSet();

    private async Task TryNotifyAsync(Guid runnerId, Guid planId, DateOnly week, DateTimeOffset completedAt, CancellationToken cancellationToken)
    {
        try
        {
            var devices = await db.PushSubscriptions.Where(d => d.RunnerId == runnerId).ToListAsync(cancellationToken);
            foreach (var device in devices)
            {
                // QueueAsync deduplicates by device, kind and week; it can be called again after an interrupted enqueue.
                await deliverer.QueueAsync(device, NotificationKind.CoachReview, planId, week.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    completedAt, completedAt.AddDays(1), cancellationToken);
                await deliverer.FlushAsync(cancellationToken, device.Id);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A failed push must never hide a finished review or trigger another coaching decision.
            LogNotificationFailed(logger, week, e);
        }
    }

    /// <summary>This runner's review for the week, claimed now; null when it's done, being done, or given up.</summary>
    private async Task<PersonalCoachWeek?> ClaimAsync(Guid runnerId, DateOnly week, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await db.PersonalCoachWeeks.AsNoTracking().SingleOrDefaultAsync(w => w.RunnerId == runnerId && w.WeekStart == week, cancellationToken);
        if (existing is not null)
        {
            if (!existing.CanRetryAt(now)) return null;
            var attempts = existing.Attempts;
            var status = existing.Status;
            var claimed = await db.PersonalCoachWeeks
                .Where(w => w.Id == existing.Id && w.Status == status && w.Attempts == attempts)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, PersonalCoachWeekStatus.Reviewing)
                    .SetProperty(w => w.Attempts, attempts + 1).SetProperty(w => w.ClaimedAt, now), cancellationToken);
            return claimed == 0 ? null : await db.PersonalCoachWeeks.SingleOrDefaultAsync(
                w => w.Id == existing.Id && w.Status == PersonalCoachWeekStatus.Reviewing && w.Attempts == attempts + 1, cancellationToken);
        }

        var claim = PersonalCoachWeek.Claim(runnerId, week, now);
        db.PersonalCoachWeeks.Add(claim);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return claim;
        }
        catch (DbUpdateException)
        {
            // Another instance claimed it first (one row per runner and week).
            db.PersonalCoachWeeks.Remove(claim);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Weekly plan for the week after {Week}: outcome {Outcome}, {Edits} edits proposed.")]
    private static partial void LogWeeklyPlan(ILogger logger, DateOnly week, string outcome, int edits);

    [LoggerMessage(Level = LogLevel.Information, Message = "Personal coach reviewed the week of {Week}: {Verdict}, suggestion {Change}.")]
    private static partial void LogReviewed(ILogger logger, DateOnly week, PersonalVerdict verdict, CoachChangeKind change);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Personal coach notification for the week of {Week} failed; the review is saved.")]
    private static partial void LogNotificationFailed(ILogger logger, DateOnly week, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Personal coach review for the week of {Week} failed (attempt {Attempt}).")]
    private static partial void LogFailed(ILogger logger, DateOnly week, int attempt, Exception exception);
}

/// <summary>The coach's latest weekly review for Home, its suggestion, and every change the runner has accepted.</summary>
public sealed record PersonalCoachDto(PersonalWeekReview? Latest, IReadOnlyList<PersonalCoachChangeDto> Changes, PersonalCoachSuggestionDto? Suggestion = null)
{
    /// <summary>Provisional feedback on the latest checked-in run of the last three days, worked out on every read.</summary>
    public PostRunNote? AfterRun { get; init; }
}

public sealed record PersonalCoachChangeDto(DateOnly WeekStart, DateTimeOffset At, CoachChangeKind Kind, string Summary)
{
    /// <summary>Every session it changed is still in the future and as it wrote it: undo puts them all back.</summary>
    public bool Undoable { get; init; }

    public DateTimeOffset? UndoneAt { get; init; }

    public IReadOnlyList<SessionEdit> Edits { get; init; } = [];

    /// <summary>Sessions this change rewrote after they were downloaded to the watch: the watch still has the old copy.</summary>
    public IReadOnlyList<Guid> OnWatch { get; init; } = [];
}

/// <param name="Status">Pending, Accepted, Declined or Expired (still pending after the week it was for).</param>
public sealed record PersonalCoachSuggestionDto(DateOnly WeekStart, DateOnly ForWeek, CoachChangeKind Kind, string Summary, string Status)
{
    /// <summary>The full weekly recommendation, with every session before and after, when the change is a weekly plan.</summary>
    public WeeklyProposal? Proposal { get; init; }

    /// <summary>Every run a new marathon target would change, before and after.</summary>
    public IReadOnlyList<SessionEdit> Edits { get; init; } = [];

    /// <summary>Edited sessions already downloaded to the watch as they are now: accepting makes that copy out of date.</summary>
    public IReadOnlyList<Guid> OnWatch { get; init; } = [];
}

public sealed record GetPersonalCoachQuery : IRequest<PersonalCoachDto>;

/// <summary>Only the runner the coach is for ever sees it; for everyone else it doesn't exist (404).</summary>
internal sealed class GetPersonalCoachHandler(IApplicationDbContext db, CurrentRunner current, IPersonalCoachSettings settings, TimeProvider time)
    : IRequestHandler<GetPersonalCoachQuery, PersonalCoachDto>
{
    internal const string FeedbackChangedMessage = "Your effort or pain feedback no longer supports faster paces. Keep your current paces and review the next coach suggestion.";
    internal const string TargetChangedMessage = "Your target changed since this suggestion, and your paces with it. Keep your current plan; the next review will look again.";
    internal const string WeeklyPlanChangedMessage = "Your plan, training or feedback changed since this recommendation. Keep your current plan; the next review will look again.";
    public async Task<PersonalCoachDto> Handle(GetPersonalCoachQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireAsync(cancellationToken);
        if (!settings.Enabled || settings.RunnerId != runner.Id || !runner.PrivatePrescriptionsEnabled)
            throw new NotFoundException("Personal coach", "me");
        return await LoadAsync(db, runner, time, cancellationToken);
    }

    internal static async Task<PersonalCoachDto> LoadAsync(IApplicationDbContext db, Runner runner, TimeProvider time, CancellationToken cancellationToken)
    {
        var plan = await db.SavedPlans.AsNoTracking()
            .SingleOrDefaultAsync(p => p.RunnerId == runner.Id && p.Status == SavedPlanStatus.Active, cancellationToken);
        if (plan?.Prescription is not { } prescription) return new PersonalCoachDto(null, []);
        var afterRun = await AfterRunAsync(db, runner, plan, prescription, time, cancellationToken);
        var latest = await db.PersonalCoachWeeks.AsNoTracking()
            .Where(w => w.RunnerId == runner.Id && w.SavedPlanId == plan.Id && w.Status == PersonalCoachWeekStatus.Done)
            .OrderByDescending(w => w.WeekStart).Select(w => w.Review).FirstOrDefaultAsync(cancellationToken);
        var today = CoachCalls.LocalToday(runner, time);
        var changes = plan.PrescriptionChanges.Select(c => new PersonalCoachChangeDto(c.WeekStart, c.At, c.Kind, c.Summary)
        {
            UndoneAt = c.UndoneAt,
            Undoable = plan.CanUndoWeeklyPlan(c, today),
            Edits = c.After is { } written ? [.. written.Select(a => c.Before.SingleOrDefault(b => b.Id == a.Id) is { } b ? new SessionEdit(a.Id, b, a, "") : null).OfType<SessionEdit>()] : [],
        }).Reverse().ToList();
        var display = latest is null ? null : Domain.Coaching.PersonalCoach.ForDisplay(latest, prescription);
        var suggestion = Suggestion(latest, today);
        if (suggestion?.Status == "Pending" && latest is not null && IsIncrease(latest.Change)
            && await FeedbackBlocksProgressionAsync(db, plan, latest.WeekStart, today, cancellationToken))
        {
            suggestion = suggestion with { Status = "NeedsReview", Summary = FeedbackChangedMessage };
            display = display! with { Verdict = PersonalVerdict.Hold, Change = CoachChange.None };
        }

        if (suggestion?.Status == "Pending" && latest is not null && PacesForAnotherTarget(latest.Change, plan))
        {
            suggestion = suggestion with { Status = "NeedsReview", Summary = TargetChangedMessage };
            display = display! with { Change = CoachChange.None };
        }

        if (suggestion?.Status == "Pending" && latest?.Change is { Kind: CoachChangeKind.MarathonGoal, GoalSeconds: { } goal })
        {
            try
            {
                var change = plan.PreviewGoal(goal, today, PersonalCoachRunner.ProtectedDates(plan));
                var speed = change.Training.Speed - (plan.GoalTraining?.Speed ?? 0);
                suggestion = suggestion with
                {
                    Summary = speed == 0 ? suggestion.Summary : FormattableString.Invariant($"{suggestion.Summary} Tempo runs and intervals get {Math.Abs(speed)} seconds per km {(speed > 0 ? "faster" : "easier")} too."),
                    Edits = [.. prescription.Sessions.Zip(change.Plan.Sessions).Where(p => !PrescriptionRevision.Same(p.First, p.Second)).Select(p => new SessionEdit(p.First.Id, p.First, p.Second, ""))],
                };
            }
            catch (Domain.Common.DomainException)
            {
                // It no longer fits the plan. Accepting it says so.
            }
        }

        if (suggestion?.Status == "Pending" && latest is { Change.Kind: CoachChangeKind.WeeklyPlan })
        {
            suggestion = await WeeklyPlanStillHoldsAsync(db, plan, latest, today, cancellationToken) is not { } holds
                ? suggestion with { Status = "NeedsReview", Summary = WeeklyPlanChangedMessage }
                : holds.Proposal == latest.Proposal ? suggestion with { Proposal = holds.Proposal }
                : suggestion with { Proposal = holds.Proposal, Summary = WeeklyPlanEngine.Summary(holds.Proposal) };
        }
        else if (suggestion is not null && latest?.Proposal is { } shown)
            suggestion = suggestion with { Proposal = shown };

        var exports = await db.WatchExports.AsNoTracking().Where(e => e.SavedPlanId == plan.Id).ToListAsync(cancellationToken);
        if (exports.Count > 0)
        {
            var current = prescription.Sessions.ToDictionary(s => s.Id);
            if (suggestion?.Proposal is { } offered)
                suggestion = suggestion with
                {
                    OnWatch = [.. offered.Edits.Where(e => exports.Any(x => x.SessionId == e.SessionId && x.Matches(e.Before))).Select(e => e.SessionId)],
                };
            changes = [.. changes.Select(c => c with
            {
                OnWatch = [.. c.Edits.Where(e => current.TryGetValue(e.SessionId, out var now) && now.Date > today
                    && exports.Any(x => x.SessionId == e.SessionId && !x.Matches(now))).Select(e => e.SessionId)],
            })];
        }
        return new PersonalCoachDto(display, changes, suggestion) { AfterRun = afterRun };
    }

    /// <summary>
    /// Feedback on the runner's most recent check-in in the last three days: their own answers, and an upload of the run
    /// if one is linked. Never a Strava copy, never a Garmin call on a page load. Provisional until Sunday's review.
    /// </summary>
    private static async Task<PostRunNote?> AfterRunAsync(IApplicationDbContext db, Runner runner, SavedPlan plan, PrivatePrescription prescription,
        TimeProvider time, CancellationToken cancellationToken)
    {
        var today = CoachCalls.LocalToday(runner, time);
        var recent = await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == plan.Id && !c.IsAdditional && c.Date >= today.AddDays(-2) && c.Date <= today)
            .OrderByDescending(c => c.UpdatedAt).ToListAsync(cancellationToken);
        foreach (var checkIn in recent)
        {
            var session = (plan.PrescriptionAsRun ?? prescription).Sessions.FirstOrDefault(s => s.Date == checkIn.Date && s.Type == checkIn.SessionType);
            if (session is null) continue;
            var evidence = new AfterRunEvidence(checkIn.Status, checkIn.Effort, checkIn.Pain == PainLevel.ChangedRunning, checkIn.Ill, checkIn.Soreness,
                checkIn.Cramps, checkIn.DistanceKm, checkIn.Duration, checkIn.UpdatedAt);
            if (checkIn.ActivityId is { } activityId && await db.Activities.AsNoTracking()
                .Where(a => a.Id == activityId && a.RunnerId == runner.Id && a.Source == Domain.Activities.ActivitySource.Upload)
                .Select(a => new { a.DistanceMetres, a.MovingTime, a.HeartRateDriftPercent }).SingleOrDefaultAsync(cancellationToken) is { } upload)
                evidence = evidence with { Upload = (upload.DistanceMetres / 1000, upload.MovingTime, upload.HeartRateDriftPercent) };
            return PostRunFeedback.For(session, evidence, prescription.Paces);
        }

        return null;
    }

    /// <summary>
    /// The plan with the weekly recommendation applied, if it still applies to the plan and the training as they are now;
    /// otherwise null. Gym changes whose day has come are left out of it, so they never hold back the runs. Read and accept run exactly this check, so the card never offers what accepting would refuse.
    /// </summary>
    internal static async Task<(PrivatePrescription Plan, WeeklyProposal Proposal)?> WeeklyPlanStillHoldsAsync(IApplicationDbContext db, SavedPlan saved, PersonalWeekReview review,
        DateOnly today, CancellationToken cancellationToken)
    {
        if (review.Proposal is not { Limits: { } limits } proposal || saved.Prescription is not { } prescription
            || review.Change.PlanStamp != Convert.ToBase64String(saved.Version)) return null;
        var blocked = PersonalCoachRunner.ProtectedDates(saved);
        blocked.UnionWith(await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id && c.Date >= today).Select(c => c.Date).ToListAsync(cancellationToken));
        if (await FeedbackBlocksProgressionAsync(db, saved, review.WeekStart, today, cancellationToken))
            limits = limits with { NoIncrease = true };
        try
        {
            var gym = GymFacts.Of(saved);
            var ahead = GymAdaptation.StillAhead(proposal, gym, today);
            return (WeeklyProposalRules.Apply(prescription, ahead, today, blocked, limits, gym), ahead);
        }
        catch (Domain.Common.DomainException)
        {
            return null;
        }
    }

    internal static bool PacesForAnotherTarget(CoachChange change, SavedPlan saved) =>
        change is { Kind: CoachChangeKind.Paces, GoalSeconds: { } goal } && goal != (int)saved.Inputs.GoalTime.TotalSeconds;

    internal static bool IsIncrease(CoachChange change) => MarathonProgression.IsBuild(change.Kind)
        || change is { Kind: CoachChangeKind.Paces, PaceShiftSeconds: > 0 };

    internal static async Task<bool> FeedbackBlocksProgressionAsync(IApplicationDbContext db, SavedPlan saved, DateOnly from, DateOnly today,
        CancellationToken cancellationToken)
    {
        var feedback = await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == saved.Id && !c.IsAdditional && c.Date >= from && c.Date <= today)
            .Select(c => new PersonalFeedback(c.Date, c.Status == CheckInStatus.Done ? c.Effort : null,
                c.Pain == PainLevel.ChangedRunning, c.SessionType)
            { Ill = c.Ill, Cramps = c.Cramps, Soreness = c.Soreness, Niggle = c.Pain == PainLevel.Niggle }).ToListAsync(cancellationToken);
        return Domain.Coaching.PersonalCoach.FeedbackBlocksProgression(saved.PrescriptionAsRun!, feedback);
    }

    internal static PersonalCoachSuggestionDto? Suggestion(PersonalWeekReview? review, DateOnly today) =>
        review is null || review.Suggestion == CoachSuggestionStatus.None || review.Change.Kind == CoachChangeKind.None ? null
            : new PersonalCoachSuggestionDto(review.WeekStart, review.TargetWeek, review.Change.Kind, review.Change.Summary,
                review.Suggestion == CoachSuggestionStatus.Pending && today > review.TargetWeek.AddDays(6) ? "Expired" : review.Suggestion.ToString());
}

/// <summary>The runner's answer to the coach's suggestion for a reviewed week. Accepting makes the change; declining keeps the plan.</summary>
public sealed record AnswerPersonalCoachSuggestionCommand(DateOnly WeekStart, bool Accept) : IRequest<PersonalCoachDto>;

internal sealed class AnswerPersonalCoachSuggestionHandler(IApplicationDbContext db, CurrentRunner current, IPersonalCoachSettings settings,
    PlanBuilder builder, TimeProvider time, IPrivateCoachPilotSettings pilot) : IRequestHandler<AnswerPersonalCoachSuggestionCommand, PersonalCoachDto>
{
    public async Task<PersonalCoachDto> Handle(AnswerPersonalCoachSuggestionCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireAsync(cancellationToken);
        if (!settings.Enabled || settings.RunnerId != runner.Id || !runner.PrivatePrescriptionsEnabled)
            throw new NotFoundException("Personal coach", "me");
        var saved = await db.SavedPlans.SingleOrDefaultAsync(p => p.RunnerId == runner.Id && p.Status == SavedPlanStatus.Active, cancellationToken);
        var week = saved?.Prescription is null ? null : await db.PersonalCoachWeeks.SingleOrDefaultAsync(w => w.RunnerId == runner.Id
            && w.WeekStart == request.WeekStart && w.SavedPlanId == saved.Id && w.Status == PersonalCoachWeekStatus.Done, cancellationToken);
        if (saved?.Prescription is not { } prescription || week?.Review is not { } review)
            throw new NotFoundException("Coach suggestion", request.WeekStart.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        if (review.Suggestion != CoachSuggestionStatus.Pending)
        {
            // A weekly recommendation answered the same way twice (a double tap, two tabs) is one answer: nothing more happens.
            if (review.Change.Kind == CoachChangeKind.WeeklyPlan && review.Suggestion == (request.Accept ? CoachSuggestionStatus.Accepted : CoachSuggestionStatus.Declined))
                return await GetPersonalCoachHandler.LoadAsync(db, runner, time, cancellationToken);
            throw new ConflictException("suggestion_answered", "This suggestion has already been answered.");
        }
        var today = CoachCalls.LocalToday(runner, time);
        if (today > review.TargetWeek.AddDays(6))
            throw new ConflictException("suggestion_expired", "This suggestion was for a week that has finished.");

        var now = time.GetUtcNow();
        (WeeklyProposal? Proposal, string? Summary) applied = default;
        if (request.Accept && review.Change.Kind == CoachChangeKind.WeeklyPlan)
        {
            var (revisedWeek, ahead) = await GetPersonalCoachHandler.WeeklyPlanStillHoldsAsync(db, saved, review, today, cancellationToken)
                ?? throw new ConflictException("suggestion_changed", GetPersonalCoachHandler.WeeklyPlanChangedMessage);
            var weekBaseline = builder.BuildPlan(SavedPlanMapping.ToQuery(saved));
            revisedWeek.Validate(weekBaseline, weekBaseline.StartDate);
            GymFacts.Of(saved).Overlay(revisedWeek).Validate(weekBaseline, weekBaseline.StartDate);
            applied = (ahead, ahead == review.Proposal ? review.Change.Summary : WeeklyPlanEngine.Summary(ahead));
            saved.ReviseByWeeklyPlan(revisedWeek, ahead, review.WeekStart, now, applied.Summary!, today);
        }
        else if (request.Accept)
        {
            if (MarathonProgression.IsBuild(review.Change.Kind))
            {
                if (!pilot.Enabled || pilot.RunnerId != runner.Id || !saved.PilotConsent.AssistantAccess
                    || review.Change.PlanStamp != Convert.ToBase64String(saved.Version)
                    || await db.SessionCheckIns.AnyAsync(c => c.SavedPlanId == saved.Id && c.Date > today, cancellationToken)
                    || review.Change.SessionId is { } target && !prescription.Sessions.Any(s => s.Id == target && s.Date > today))
                    throw new ConflictException("suggestion_changed", "Your plan or training changed. Review it before progressing.");
            }
            if (GetPersonalCoachHandler.PacesForAnotherTarget(review.Change, saved))
                throw new ConflictException("suggestion_changed", GetPersonalCoachHandler.TargetChangedMessage);
            if (GetPersonalCoachHandler.IsIncrease(review.Change))
            {
                if (await GetPersonalCoachHandler.FeedbackBlocksProgressionAsync(db, saved, review.WeekStart, today, cancellationToken))
                    throw new ConflictException("suggestion_feedback_changed", GetPersonalCoachHandler.FeedbackChangedMessage);
            }
            var protectedDates = PersonalCoachRunner.ProtectedDates(saved);
            var revised = PersonalCoachRunner.Revised(saved, review.Change, today, protectedDates);
            var baseline = builder.BuildPlan(SavedPlanMapping.ToQuery(saved));
            revised.Validate(baseline, baseline.StartDate);
            var touched = prescription.Sessions.Where(s => !revised.Sessions.Contains(s)).ToList();
            var change = new PrescriptionChange(review.WeekStart, now, review.Change.Kind, review.Change.Summary, touched, prescription.Paces);
            if (review.Change.Kind == CoachChangeKind.MarathonGoal) saved.TrainForCoachGoal(review.Change.GoalSeconds!.Value, change, today, protectedDates);
            else saved.ReviseByCoach(revised, change, today);
        }

        week.Answer(request.Accept, now, applied.Proposal, applied.Summary);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another device changed the plan or answered first: this attempt changes nothing.
            throw new ConflictException("suggestion_changed", GetPersonalCoachHandler.WeeklyPlanChangedMessage);
        }
        return await GetPersonalCoachHandler.LoadAsync(db, runner, time, cancellationToken);
    }
}

/// <summary>Puts back every session one accepted weekly recommendation changed, together, while they are all still ahead.</summary>
public sealed record UndoPersonalCoachChangeCommand(DateOnly WeekStart) : IRequest<PersonalCoachDto>;

internal sealed class UndoPersonalCoachChangeHandler(IApplicationDbContext db, CurrentRunner current, IPersonalCoachSettings settings,
    PlanBuilder builder, TimeProvider time) : IRequestHandler<UndoPersonalCoachChangeCommand, PersonalCoachDto>
{
    public async Task<PersonalCoachDto> Handle(UndoPersonalCoachChangeCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireAsync(cancellationToken);
        if (!settings.Enabled || settings.RunnerId != runner.Id || !runner.PrivatePrescriptionsEnabled)
            throw new NotFoundException("Personal coach", "me");
        var saved = await db.SavedPlans.SingleOrDefaultAsync(p => p.RunnerId == runner.Id && p.Status == SavedPlanStatus.Active, cancellationToken);
        if (saved?.Prescription is null)
            throw new NotFoundException("Coach change", request.WeekStart.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        var today = CoachCalls.LocalToday(runner, time);
        var logged = (await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id).Select(c => c.Date).ToListAsync(cancellationToken)).ToHashSet();
        try
        {
            saved.UndoWeeklyPlan(request.WeekStart, today, logged, time.GetUtcNow());
            var baseline = builder.BuildPlan(SavedPlanMapping.ToQuery(saved));
            saved.Prescription!.Validate(baseline, baseline.StartDate);
            GymFacts.Of(saved).Overlay(saved.Prescription).Validate(baseline, baseline.StartDate);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Domain.Common.DomainException e)
        {
            throw new ConflictException("undo_refused", e.Message);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("undo_refused", "Your plan changed at the same time. Reload and try again.");
        }
        return await GetPersonalCoachHandler.LoadAsync(db, runner, time, cancellationToken);
    }
}
