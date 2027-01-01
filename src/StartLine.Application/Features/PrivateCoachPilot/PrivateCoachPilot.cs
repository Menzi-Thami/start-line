using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Plans;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;

namespace StartLine.Application.Features.PrivateCoachPilot;

public interface IPrivateCoachPilotSettings
{
    bool Enabled { get; }
    Guid? RunnerId { get; }
    Guid? GarminAssistantRunnerId => null;
}

/// <summary>Authenticated, purpose-separated proof; implementations must reject tampering.</summary>
public interface IPrivateCoachPilotProofs
{
    string Protect(string payload);
    string Unprotect(string token);
}

public sealed record PrivateCoachPilotConsentRequest(bool AssistantAccess, bool AutoEase);
public sealed record PrivateCoachPilotRecordingFeedbackRequest(Guid ActivityId, bool HardEffort, int? Effort);
public sealed record PrivateCoachPilotBenchmarkRequest(DateOnly Date, double DistanceKm, int ElapsedSeconds, int Effort, PrivateBenchmarkKind Kind);
public sealed record PrivateCoachPilotPreviewRequest(PilotChangeKind Kind, string Reason, Guid? SessionId = null,
    DateOnly? WeekStart = null, int? PaceShiftSeconds = null, Guid? BenchmarkId = null, bool FitnessReview = false);
public sealed record PrivateCoachPilotApplyRequest(string Token);
public sealed record PrivateCoachPilotUndoRequest(Guid RevisionId);
public sealed record PrivateCoachPilotRevisionDto(Guid Id, DateTimeOffset At, PilotChangeKind Kind, string Reason,
    bool Assistant, Guid? Undoes, IReadOnlyList<DateOnly> Dates)
{
    public bool Automatic { get; init; }
}
public sealed record PrivateCoachPilotCheckInDto(DateOnly Date, SessionType SessionType, CheckInStatus Status,
    int? Effort, PainLevel Pain, double? DistanceKm, double? DurationSeconds);
public sealed record PrivateCoachPilotUploadDto(DateOnly Date, double DistanceKm, double ElapsedSeconds, int? AverageHeartRate);
public sealed record AssistantRun(DateOnly Date, double PlannedKm, double DoneKm, DateOnly? DoneOn,
    double? ShareAboveCap, double? WorkMinutesPlanned, double? WorkMinutesAtPace);

public sealed record AssistantGarminWeek(DateOnly WeekStart, double PlannedKm, double DoneKm,
    int? RunsMatched, int RunsPlanned, double? LoadRatio, double? RestingHeartRateChange,
    int HrvOffNights, double? SleepHours, double? EasyPaceAtCap, double? EasyPaceAtCapBefore,
    IReadOnlyList<AssistantRun> Sessions);

public sealed record PrivateCoachPilotDto(Guid PlanId, PrivateCoachPilotConsent Consent,
    IReadOnlyList<PrivateBenchmarkResult> Benchmarks, PrivateTrainingOutlook Outlook, TrainingPlanDto Plan,
    IReadOnlyList<PrivateCoachPilotRevisionDto> Revisions, IReadOnlyList<PrivateCoachPilotCheckInDto> CheckIns,
    IReadOnlyList<PrivateCoachPilotUploadDto> Uploads, PersonalWeekReview? LatestReview)
{
    public IReadOnlyList<AssistantGarminWeek>? GarminWeeks { get; init; }

    /// <summary>Owner-app only. Never included in external MCP context, previews or receipts.</summary>
    public PrivateTrainingSnapshot? ImportedTraining { get; init; }
    public PrivateCoachPilotPreviewRequest? PaceReview { get; init; }
    public string? PaceReviewNote { get; init; }

    /// <summary>The latest time trial from the plan. Owner app only, like the recordings it comes from.</summary>
    public TimeTrialRead? TimeTrial { get; init; }

    /// <summary>The finish the runner dreams of, beside the goal the plan trains for. Owner app only, like the evidence above.</summary>
    public TimeSpan? RaceAim { get; init; }

    public GoalVerdict RaceAimVerdict { get; init; } = GoalVerdict.NotAssessed;

    /// <summary>The weekly coach's current verdict, the same one Home shows, for the owner and the MCP tools alike.</summary>
    public PersonalCoach.WeeklyCoachView? WeeklyCoach { get; init; }
}
public sealed record PrivateCoachPilotPreviewDto(string Token, DateTimeOffset ExpiresAt, bool ReviewRequired,
    string Summary, TrainingPlanDto Before, TrainingPlanDto Proposed, string Reason, bool FromAssistant);
public sealed record PrivateCoachPilotApplyDto(bool Applied, bool ReviewRequired, Guid? RevisionId, string Message, PrivateCoachPilotDto Context);

public interface IPrivateCoachPilot
{
    Task EnsureAssistantAccessAsync(CancellationToken cancellationToken);
    Task<PrivateCoachPilotDto> ReadContextAsync(bool assistant, CancellationToken cancellationToken);
    Task<PrivateCoachPilotDto> SetConsentAsync(PrivateCoachPilotConsentRequest input, CancellationToken cancellationToken);
    Task<PrivateCoachPilotDto> AddBenchmarkAsync(PrivateCoachPilotBenchmarkRequest input, CancellationToken cancellationToken);
    Task<PrivateCoachPilotDto> DeleteBenchmarkAsync(Guid id, CancellationToken cancellationToken);
    Task<PrivateCoachPilotPreviewDto> PreviewAsync(PrivateCoachPilotPreviewRequest input, bool assistant, CancellationToken cancellationToken);
    Task<PrivateCoachPilotApplyDto> ApplyAsync(PrivateCoachPilotApplyRequest input, bool assistant, CancellationToken cancellationToken);
    /// <summary>Owner only: re-checks an existing preview, such as one an assistant made, and shows it again. Never writes.</summary>
    Task<PrivateCoachPilotPreviewDto> ReviewAsync(PrivateCoachPilotApplyRequest input, CancellationToken cancellationToken);
    Task<PrivateCoachPilotApplyDto> UndoAsync(PrivateCoachPilotUndoRequest input, CancellationToken cancellationToken);
}

/// <summary>Owner-app feedback only. Deliberately absent from the MCP service contract.</summary>
public interface IPrivateRecordingFeedback
{
    Task<PrivateCoachPilotDto> RecordingFeedbackAsync(PrivateCoachPilotRecordingFeedbackRequest input, CancellationToken cancellationToken);
    Task<PrivateCoachPilotDto> DeleteRecordingFeedbackAsync(Guid activityId, CancellationToken cancellationToken);
}

/// <summary>One runner's bounded private-plan operations, shared by the owner app and the separately scoped MCP transport.</summary>
internal sealed class PrivateCoachPilotService(IApplicationDbContext db, CurrentRunner current,
    IPrivateCoachPilotSettings settings, IPrivateCoachPilotProofs proofs, PlanBuilder builder, TimeProvider time) : IPrivateCoachPilot, IPrivateRecordingFeedback
{
    public static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(15);
    private sealed record Access(Runner Runner, SavedPlan Saved, DateOnly Today, DateTimeOffset Now);
    private sealed record Proof(Guid RunnerId, Guid PlanId, DateOnly Today, DateTimeOffset ExpiresAt,
        string Fingerprint, PrivateCoachPilotPreviewRequest Request, Guid ReceiptId, bool FromAssistant = false);

    public async Task EnsureAssistantAccessAsync(CancellationToken cancellationToken) =>
        _ = await RequireAsync(true, false, cancellationToken);

    public async Task<PrivateCoachPilotDto> ReadContextAsync(bool assistant, CancellationToken cancellationToken) =>
        await ContextAsync(await RequireAsync(assistant, false, cancellationToken), cancellationToken, assistant);

    public async Task<PrivateCoachPilotDto> SetConsentAsync(PrivateCoachPilotConsentRequest input, CancellationToken cancellationToken)
    {
        var access = await RequireAsync(false, true, cancellationToken);
        if (input.AutoEase)
            throw new Domain.Common.DomainException("Coach changes require your acceptance. Automatic plan changes are unavailable.");
        access.Saved.SetPilotConsent(input.AssistantAccess, false);
        await SaveAsync(cancellationToken);
        return await ContextAsync(access, cancellationToken);
    }

    public async Task<PrivateCoachPilotDto> RecordingFeedbackAsync(PrivateCoachPilotRecordingFeedbackRequest input, CancellationToken cancellationToken)
    {
        var access = await RequireAsync(false, true, cancellationToken);
        var recording = await db.Activities.AsNoTracking().Visible(access.Now).Include(a => a.Splits)
            .SingleOrDefaultAsync(a => a.Id == input.ActivityId && a.RunnerId == access.Runner.Id
                && a.LocalDate >= access.Today.AddDays(-PrivateObservedTraining.WindowDays) && a.LocalDate <= access.Today, cancellationToken)
            ?? throw new NotFoundException("Recording", input.ActivityId.ToString());
        if (input.HardEffort && PrivateObservedTraining.BenchmarkProblem(recording) is { } problem)
            throw new Domain.Common.DomainException(problem);
        var live = await ContextAsync(access, cancellationToken);
        if (live.ImportedTraining?.Recordings.SingleOrDefault(r => r.ActivityId == input.ActivityId) is not { } candidate)
            throw new NotFoundException("Recording", input.ActivityId.ToString());
        if (input.HardEffort && !candidate.CanConfirm)
            throw new Domain.Common.DomainException("This recording is not a continuous hard result, or your run feedback says it was easy, cut short or skipped. Correct that feedback before using it as a benchmark.");
        access.Saved.SetPilotRecordingFeedback(new(input.ActivityId, input.HardEffort, input.Effort));
        await SaveAsync(cancellationToken);
        return await ContextAsync(access, cancellationToken);
    }

    public async Task<PrivateCoachPilotDto> DeleteRecordingFeedbackAsync(Guid activityId, CancellationToken cancellationToken)
    {
        var access = await RequireAsync(false, true, cancellationToken);
        access.Saved.DeletePilotRecordingFeedback(activityId);
        await SaveAsync(cancellationToken);
        return await ContextAsync(access, cancellationToken);
    }

    public async Task<PrivateCoachPilotDto> AddBenchmarkAsync(PrivateCoachPilotBenchmarkRequest input, CancellationToken cancellationToken)
    {
        var access = await RequireAsync(false, true, cancellationToken);
        access.Saved.AddPilotBenchmark(new(Guid.NewGuid(), input.Date, input.DistanceKm, input.ElapsedSeconds, input.Effort, input.Kind), access.Today);
        await SaveAsync(cancellationToken);
        return await ContextAsync(access, cancellationToken);
    }

    public async Task<PrivateCoachPilotDto> DeleteBenchmarkAsync(Guid id, CancellationToken cancellationToken)
    {
        var access = await RequireAsync(false, false, cancellationToken);
        if (!access.Saved.PilotBenchmarks.Any(b => b.Id == id)) throw new NotFoundException("Benchmark", id.ToString());
        access.Saved.DeletePilotBenchmark(id);
        await SaveAsync(cancellationToken);
        return await ContextAsync(access, cancellationToken);
    }

    public async Task<PrivateCoachPilotPreviewDto> PreviewAsync(PrivateCoachPilotPreviewRequest input, bool assistant, CancellationToken cancellationToken)
    {
        var access = await RequireAsync(assistant, true, cancellationToken);
        var protectedDates = await ProtectedDatesAsync(access, cancellationToken);
        await EnsureAgreesWithWeeklyCoachAsync(access, input, cancellationToken);
        var revised = await ProposeAsync(access, input, protectedDates, assistant, cancellationToken);
        var expires = access.Now.Add(PreviewLifetime);
        var proof = new Proof(access.Runner.Id, access.Saved.Id, access.Today, expires,
            Fingerprint(access, protectedDates), input, Guid.NewGuid(), assistant);
        var before = builder.Build(access.Saved, paceDate: access.Today);
        return new(proofs.Protect(JsonSerializer.Serialize(proof)), expires, true,
            Summary(input), Shared(before, assistant), Shared(Describe(access, revised), assistant), input.Reason.Trim(), assistant);
    }

    public async Task<PrivateCoachPilotPreviewDto> ReviewAsync(PrivateCoachPilotApplyRequest input, CancellationToken cancellationToken)
    {
        // The same checks as Apply, so what the owner reviews is exactly what Apply would write. Opening it is not approval.
        var access = await RequireAsync(false, true, cancellationToken);
        var token = input?.Token ?? "";
        var proof = ReadProof(token);
        if (proof.RunnerId != access.Runner.Id || proof.PlanId != access.Saved.Id) throw Changed();
        var receiptHash = Hash(token);
        if (access.Saved.PilotRevisions.Any(r => r.ReceiptHash == receiptHash))
            throw new ConflictException("pilot_proposal_applied", "This proposal is already applied to your plan.");
        if (proof.ExpiresAt <= access.Now || proof.ExpiresAt > access.Now.Add(PreviewLifetime) || proof.Today != access.Today) throw Changed();
        var protectedDates = await ProtectedDatesAsync(access, cancellationToken);
        if (proof.Fingerprint != Fingerprint(access, protectedDates)) throw Changed();
        await EnsureAgreesWithWeeklyCoachAsync(access, proof.Request, cancellationToken);
        var revised = await ProposeAsync(access, proof.Request, protectedDates, proof.FromAssistant, cancellationToken);
        return new(token, proof.ExpiresAt, true, Summary(proof.Request), builder.Build(access.Saved, paceDate: access.Today),
            Describe(access, revised), proof.Request.Reason.Trim(), proof.FromAssistant);
    }

    public async Task<PrivateCoachPilotApplyDto> ApplyAsync(PrivateCoachPilotApplyRequest input, bool assistant, CancellationToken cancellationToken)
    {
        var access = await RequireAsync(assistant, true, cancellationToken);
        var proof = ReadProof(input.Token);
        if (proof.RunnerId != access.Runner.Id || proof.PlanId != access.Saved.Id) throw Changed();
        var receiptHash = Hash(input.Token);
        // A successful, uncertain response is retried with the same proof, without another write.
        var receipt = access.Saved.PilotRevisions.SingleOrDefault(r => r.ReceiptHash == receiptHash);
        if (receipt is not null)
            return new(true, false, receipt.Id, "This exact change was already applied.", await ContextAsync(access, cancellationToken, assistant));
        if (proof.ExpiresAt <= access.Now || proof.ExpiresAt > access.Now.Add(PreviewLifetime) || proof.Today != access.Today) throw Changed();
        var protectedDates = await ProtectedDatesAsync(access, cancellationToken);
        if (proof.Fingerprint != Fingerprint(access, protectedDates)) throw Changed();
        await EnsureAgreesWithWeeklyCoachAsync(access, proof.Request, cancellationToken);
        var revised = await ProposeAsync(access, proof.Request, protectedDates, proof.FromAssistant || assistant, cancellationToken);
        if (assistant)
            return new(false, true, null, "Only the owner can apply this. Give them the preview's review link: it opens this exact proposal in Taperday, where they can check it and choose Apply.", await ContextAsync(access, cancellationToken, assistant: true));
        var revision = MakeRevision(access, revised, proof.ReceiptId, proof.Request.Kind, proof.Request.Reason.Trim(), proof.FromAssistant, receiptHash);
        access.Saved.ReviseByPilot(revised, revision, access.Today, protectedDates);
        await SaveAsync(cancellationToken);
        return new(true, false, revision.Id, "Your private plan was updated in place.", await ContextAsync(access, cancellationToken));
    }

    public async Task<PrivateCoachPilotApplyDto> UndoAsync(PrivateCoachPilotUndoRequest input, CancellationToken cancellationToken)
    {
        var access = await RequireAsync(false, true, cancellationToken);
        var saved = access.Saved;
        var receiptHash = Hash($"undo:{input.RevisionId:N}");
        var priorUndo = saved.PilotRevisions.SingleOrDefault(r => r.ReceiptHash == receiptHash);
        if (priorUndo is not null)
            return new(true, false, priorUndo.Id, "This change was already undone.", await ContextAsync(access, cancellationToken));
        var target = saved.PilotRevisions.SingleOrDefault(r => r.Id == input.RevisionId && r.Kind != PilotChangeKind.Undo)
            ?? throw new NotFoundException("Pilot revision", input.RevisionId.ToString());
        if (access.Today >= saved.Prescription!.Sessions.Single(s => s.Type == SessionType.Race).Date.AddDays(-PrivateCoachPilotRevisionRules.TaperDays))
            throw new ConflictException("pilot_undo_taper", "The last 14 days before the race stay fixed, including undoing earlier changes.");
        var protectedDates = await ProtectedDatesAsync(access, cancellationToken);
        var prescription = saved.Prescription!;
        var pacesChanged = !PrivateCoachPilotRevisionRules.SamePaces(target.PacesBefore, target.PacesAfter);
        if (target.After.Any(s => s.Date <= access.Today || protectedDates.Contains(s.Date)
            || !PrescriptionRevision.Same(s, prescription.Sessions.Single(p => p.Id == s.Id)))
            || pacesChanged && !PrivateCoachPilotRevisionRules.SamePaces(target.PacesAfter, prescription.Paces)
            || !PrivateCoachPilotRevisionRules.SameRacePace(target.PacesAfter, prescription.Paces))
            throw new ConflictException("pilot_undo_changed", "A session has been logged, its day has come, or a later change replaced it. Keep the current plan.");
        // A later overlapping revision is protected even when its final values happen to match.
        var index = saved.PilotRevisions.ToList().FindIndex(r => r.Id == target.Id);
        var ids = target.After.Select(s => s.Id).ToHashSet();
        if (saved.PilotRevisions.Skip(index + 1).Any(r => r.After.Any(s => ids.Contains(s.Id))
            || pacesChanged && !PrivateCoachPilotRevisionRules.SamePaces(r.PacesBefore, r.PacesAfter)))
            throw new ConflictException("pilot_undo_changed", "A later change touches this revision. Keep the current plan.");
        var before = target.Before.ToDictionary(s => s.Id);
        var revised = prescription with
        {
            Sessions = [.. prescription.Sessions.Select(s => before.GetValueOrDefault(s.Id) ?? s)],
            Paces = pacesChanged ? target.PacesBefore : prescription.Paces
        };
        Validate(access, revised);
        var revision = MakeRevision(access, revised, Guid.NewGuid(), PilotChangeKind.Undo,
            $"Owner undid {target.Kind}.", false, receiptHash, target.Id);
        saved.ReviseByPilot(revised, revision, access.Today, protectedDates);
        await SaveAsync(cancellationToken);
        return new(true, false, revision.Id, "The eligible future sessions were restored.", await ContextAsync(access, cancellationToken));
    }

    private async Task<Access> RequireAsync(bool assistant, bool writes, CancellationToken cancellationToken)
    {
        var runner = writes ? await current.RequireConsentedAsync(cancellationToken) : await current.RequireAsync(cancellationToken);
        if (!settings.Enabled || settings.RunnerId is not { } owner || owner == Guid.Empty || owner != runner.Id || !runner.PrivatePrescriptionsEnabled)
            throw new NotFoundException("Private coach pilot", "me");
        var saved = await db.SavedPlans.SingleOrDefaultAsync(p => p.RunnerId == runner.Id && p.Status == SavedPlanStatus.Active, cancellationToken);
        if (saved?.Prescription is null) throw new NotFoundException("Private coach pilot", "me");
        if (assistant && !saved.PilotConsent.AssistantAccess)
            throw new ForbiddenException("pilot_assistant_consent_required", "Allow assistant access in the owner app first.");
        return new(runner, saved, CoachCalls.LocalToday(runner, time), time.GetUtcNow());
    }

    private async Task<HashSet<DateOnly>> ProtectedDatesAsync(Access access, CancellationToken cancellationToken)
    {
        var dates = await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == access.Saved.Id).Select(c => c.Date).ToListAsync(cancellationToken);
        var uploads = await db.Activities.AsNoTracking().Where(a => a.RunnerId == access.Runner.Id && a.Source == ActivitySource.Upload)
            .Select(a => a.LocalDate).ToListAsync(cancellationToken);
        return dates.Concat(uploads).Concat(access.Saved.Adjustments.Select(a => a.Date))
            .Concat(access.Saved.Adjustments.Where(a => a.MovedFrom != null).Select(a => a.MovedFrom!.Value))
            .Concat(access.Saved.Breaks.SelectMany(b => b.Dates))
            .Concat(access.Saved.RanElsewhere.SelectMany(r => new[] { r.Written, r.Planned, r.Ran }))
            .Concat(access.Saved.Prescription?.Sessions.Where(s => s.Event == true).Select(s => s.Date) ?? []).ToHashSet();
    }

    private const string NoEffortYet = "No speed change to review. A hard run you upload or a result you enter starts one.";

    // Only runner-entered results and uploads can influence a saved change. Detect efforts
    // again without synced activities, even as comparison samples. Recheck on accept.
    private async Task<(PrivateCoachPilotPreviewRequest? Request, string? Note, bool Proven)> FitnessAsync(Access access, bool hasUploads, CancellationToken cancellationToken)
    {
        var plan = access.Saved.Prescription!;
        var race = plan.Sessions.Single(s => s.Type == SessionType.Race);
        var marathon = Math.Abs(race.DistanceKm - 42.195) <= 0.1;
        var days = race.Date.DayNumber - access.Today.DayNumber;
        if (marathon && days <= 21) return (null, "Speed work stays fixed in the final three weeks of your marathon plan.", false);
        if (access.Today >= race.Date.AddDays(-PrivateCoachPilotRevisionRules.TaperDays))
            return (null, "Paces stay fixed in the final two weeks.", false);
        var recent = await WorkoutEvidence.RecentAsync(db, access.Saved, access.Today, access.Now, hasUploads, cancellationToken);
        if (recent.Length == 0)
            return (null, NoEffortYet, false);
        var tempo = plan.Paces.SingleOrDefault(p => p.Zone == Domain.Running.PaceZone.Tempo);
        if (tempo is null) return (null, "This plan has no tempo pace range.", false);
        var latest = recent[0];
        var gap = PrivateCoachPilotRevisionRules.TempoGap(tempo, recent.Select(r => Daniels.Vdot(r.DistanceKm * 1000, r.ElapsedSeconds)),
            marathon ? access.Saved.Inputs.GoalTime : null);
        if (!double.IsFinite(gap)) return (null, "Keep current paces until another hard result is available.", false);
        var limit = PrivateCoachPilotRevisionRules.MaxPaceShiftSeconds;
        var shift = (int)Math.Round(Math.Clamp(gap, -limit, limit));
        var proven = ProvenByTimeTrial(recent);
        // One hard run found in training is thin evidence for going faster. A time trial was run to be measured, so it isn't held back.
        var fasterLimit = latest is { Trial: true, Hurt: true } ? 0
            : !marathon || proven && days >= GoalTraining.ClosedDays ? limit
            : Math.Min(recent.Length == 1 ? 4 : limit, days < 42 ? 0 : days < 56 ? 4 : limit);
        shift = Math.Min(shift, fasterLimit);
        var written = access.Saved.WrittenForPilot();
        foreach (var pace in plan.Paces.Where(p => p.Zone is Domain.Running.PaceZone.Tempo or Domain.Running.PaceZone.Interval))
        {
            var original = written.Paces.Single(p => p.Zone == pace.Zone);
            var delta = pace.FastestSecondsPerKm - original.FastestSecondsPerKm;
            shift = (int)Math.Clamp(shift, Math.Max(-limit, delta - limit), Math.Max(0, Math.Min(limit, delta + fasterLimit)));
        }
        var result = FormattableString.Invariant($"{latest.DistanceKm:0.##} km on {latest.Date:dd MMM yyyy}.");
        var note = recent.Length > 1 ? $"Based on {recent.Length} separate hard run days. Latest run was {result}" : $"Based on {result}";
        if (marathon) note += " Your marathon target limits how fast the review can take you.";
        if (latest.Trial) note = FormattableString.Invariant($"Based on your {latest.DistanceKm:0.##} km time trial on {latest.Date:dd MMM yyyy}.");
        if (latest is { Trial: true, Hurt: true }) note += " You weren't at your best that day, so no faster paces are suggested from it.";
        if (marathon && days < 42 && fasterLimit == 0) note += " With under six weeks left, only easier speed work is offered.";
        if (shift == 0) return (null, note + " Keep your current paces.", false);
        if (marathon && shift > 0 && fasterLimit == 4) note += " A single result or fewer than eight weeks left limits this increase to 4 sec/km.";
        var request = new PrivateCoachPilotPreviewRequest(PilotChangeKind.CalibratePaces, "Review speed work against recent hard efforts.",
            PaceShiftSeconds: shift, BenchmarkId: latest.Id, FitnessReview: true);
        return (request, note, proven);
    }

    private static bool ProvenByTimeTrial(IReadOnlyList<PrivateOutlookObservation> recent) => recent is [{ Trial: true, Hurt: false }, ..];

    private async Task<PrivatePrescription> ProposeAsync(Access access, PrivateCoachPilotPreviewRequest input,
        IReadOnlySet<DateOnly> protectedDates, bool assistant, CancellationToken cancellationToken)
    {
        if (input is null || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 280 || input.Reason.Any(char.IsControl))
            throw new Domain.Common.DomainException("Give a short reason of 1–280 characters for the proposed change.");
        var proven = false;
        if (input.FitnessReview)
        {
            if (assistant || input.Kind != PilotChangeKind.CalibratePaces) throw Changed();
            var review = await FitnessAsync(access, true, cancellationToken);
            if (review.Request != input) throw Changed();
            proven = review.Proven;
        }
        else if (input.Kind == PilotChangeKind.CalibratePaces)
        {
            var benchmark = access.Saved.PilotBenchmarks.SingleOrDefault(b => b.Id == input.BenchmarkId);
            if (benchmark is null || benchmark.Effort < PrivateTrainingOutlook.MinimumHardEffort
                || benchmark.Date > access.Today || benchmark.Date < access.Today.AddDays(-PrivateTrainingOutlook.EvidenceWindowDays)
                || benchmark.DistanceKm < PrivateTrainingOutlook.MinimumResultKm
                || benchmark.DistanceKm > PrivateTrainingOutlook.MaximumRaceKm
                || benchmark.ElapsedSeconds / benchmark.DistanceKm is < PrivateTrainingOutlook.MinimumSecondsPerKm or > PrivateTrainingOutlook.MaximumSecondsPerKm)
                throw new Domain.Common.DomainException("Choose an owned hard elapsed-time result of at least 3 km, at effort 8–10, from the last 42 days before calibrating paces.");
            var tempo = access.Saved.Prescription!.Paces.Single(p => p.Zone == Domain.Running.PaceZone.Tempo);
            var target = Daniels.SecondsPerKm(Daniels.Vdot(benchmark.DistanceKm * 1000, benchmark.ElapsedSeconds), 0.87);
            var supportedShift = (int)Math.Round(Math.Clamp((tempo.FastestSecondsPerKm + tempo.SlowestSecondsPerKm) / 2 - target,
                -PrivateCoachPilotRevisionRules.MaxPaceShiftSeconds, PrivateCoachPilotRevisionRules.MaxPaceShiftSeconds));
            if (input.PaceShiftSeconds is not { } shift || supportedShift == 0 || Math.Sign(shift) != Math.Sign(supportedShift)
                || Math.Abs((long)shift) > Math.Abs(supportedShift))
                throw new Domain.Common.DomainException("The pace adjustment must follow the selected result, by no more than the supported 8 seconds/km. Preview a smaller change in the supported direction.");
        }
        else if (input.BenchmarkId is not null)
            throw new Domain.Common.DomainException("A benchmark reference is used only for pace calibration.");
        var revised = PrivateCoachPilotRevisionRules.Propose(access.Saved.Prescription!, access.Saved.WrittenForPilot(), input.Kind,
            access.Today, protectedDates, input.SessionId, input.WeekStart, input.PaceShiftSeconds, proven);
        Validate(access, revised);
        return revised;
    }

    private void Validate(Access access, PrivatePrescription revised)
    {
        var baseline = builder.BuildPlan(SavedPlanMapping.ToQuery(access.Saved));
        revised.Validate(baseline, baseline.StartDate);
    }

    /// <summary>Why someone is away can be about their health, so an assistant gets the plan without its breaks. Those days have no sessions either way.</summary>
    private static TrainingPlanDto Shared(TrainingPlanDto plan, bool assistant) => assistant ? plan with { Breaks = null } : plan;

    private TrainingPlanDto Describe(Access access, PrivatePrescription revised)
    {
        // Use the canonical resolver so gym moves and approved adjustments are identical to every owner read path.
        var copy = access.Saved.PreviewPilotPrescription(revised);
        return builder.Build(copy, adjustments: access.Saved.Adjustments, paceDate: access.Today);
    }

    private async Task<PrivateCoachPilotDto> ContextAsync(Access access, CancellationToken cancellationToken, bool assistant = false)
    {
        var from = access.Today.AddDays(-42);
        var entries = await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == access.Saved.Id && c.Date >= from && c.Date <= access.Today)
            .OrderByDescending(c => c.Date).Take(60).ToListAsync(cancellationToken);
        var uploads = await db.Activities.AsNoTracking().Where(a => a.RunnerId == access.Runner.Id && a.Source == ActivitySource.Upload && a.LocalDate >= from && a.LocalDate <= access.Today
                // Runs fetched from Garmin are Garmin data too: an assistant sees them only with Garmin sharing on.
                && (!assistant || !a.RecordedOnGarmin || settings.GarminAssistantRunnerId == access.Runner.Id))
            .OrderByDescending(a => a.LocalDate).Take(60).ToListAsync(cancellationToken);
        // Provider-derived Garmin disclosure has not been verified for this pilot. Keep it in the owner app only.
        var reviews = db.PersonalCoachWeeks.AsNoTracking().Where(w => w.RunnerId == access.Runner.Id && w.SavedPlanId == access.Saved.Id && w.Status == PersonalCoachWeekStatus.Done)
            .OrderByDescending(w => w.WeekStart).Select(w => w.Review);
        var latest = assistant ? null : await reviews.FirstOrDefaultAsync(cancellationToken);
        IReadOnlyList<AssistantGarminWeek>? weeks = null;
        if (assistant && settings.GarminAssistantRunnerId == access.Runner.Id)
        {
            // Keep provider data out of the outlook. Project only numeric watch summaries
            // from completed reviews for this active plan, never free text or raw traces.
            var history = await reviews.Take(6).ToListAsync(cancellationToken);
            weeks = history.OfType<PersonalWeekReview>().Select(w => new AssistantGarminWeek(
                w.WeekStart, w.Signals.PlannedKm, w.Signals.DoneKm, w.Signals.RunsMatched,
                w.Signals.RunsPlanned, w.Signals.LoadRatio, w.Signals.RestingHeartRateChange,
                w.Signals.HrvOffNights, w.Signals.SleepHours, w.Signals.EasyPaceAtCap,
                w.Signals.EasyPaceAtCapBefore, w.Sessions.Select(s => new AssistantRun(
                    s.Date, s.PlannedKm, s.DoneKm, s.DoneOn, s.ShareAboveCap,
                    s.WorkMinutesPlanned, s.WorkMinutesAtPace)).ToArray())).ToArray();
        }
        PrivateObservedEvidence? observed = null;
        if (!assistant)
        {
            var connection = await db.ProviderConnections.AsNoTracking()
                .Where(c => c.RunnerId == access.Runner.Id && c.Provider == Domain.Sync.SyncProvider.Strava)
                .Select(c => (Domain.Sync.ConnectionStatus?)c.Status).SingleOrDefaultAsync(cancellationToken);
            var available = await db.Activities.AsNoTracking().Visible(access.Now).Include(a => a.Splits)
                .Where(a => a.RunnerId == access.Runner.Id && (a.Source == ActivitySource.Upload || connection != null) && a.LocalDate >= from && a.LocalDate <= access.Today)
                .OrderByDescending(a => a.LocalDate).Take(Activity.MaxPerRunner).ToListAsync(cancellationToken);
            var history = await RunnerHistory.PreviousAsync(db, access.Runner.Id, access.Saved.Id, from, access.Today, cancellationToken);
            observed = PrivateObservedTraining.Assess(access.Saved.Inputs.DistanceKm!.Value, access.Today, access.Now,
                available, entries, access.Saved.PilotRecordingFeedback, access.Saved.PrescriptionAsRun!.Sessions, history,
                await PlannedTimeTrials.ForAsync(db, access.Saved, access.Today, cancellationToken));
            observed = observed with { Training = observed.Training with { StravaStatus = connection?.ToString() ?? "NotConnected" } };
        }
        var weekly = await PersonalCoach.WeeklyCoachConsistency.ViewAsync(db, access.Saved, access.Today, cancellationToken);
        var fitness = assistant ? default : await FitnessAsync(access, uploads.Count > 0, cancellationToken);
        if (weekly.IncreasesPaused && fitness.Request?.PaceShiftSeconds > 0)
            fitness = (null, "Your weekly coach has paused faster paces while you recover.", false);
        var manual = access.Saved.PilotBenchmarks.Select(b => new PrivateOutlookObservation(b.Id, b.Date, b.DistanceKm, b.ElapsedSeconds, b.Effort, b.Kind));
        var outlook = PrivateTrainingOutlook.AssessObservations(access.Saved.Inputs.DistanceKm!.Value,
            (int)access.Saved.Inputs.GoalTime.TotalSeconds, access.Today, [.. manual, .. observed?.Results ?? []]);
        if (observed != null) outlook = PrivateObservedTraining.WithContext(outlook, observed.Training, access.Saved.Inputs.DistanceKm.Value);
        if (!assistant && observed is not null && fitness.Note == NoEffortYet && !weekly.IncreasesPaused
            && !outlook.ReviewSlowerGoal && access.Saved.Inputs.RaceDate > access.Today.AddDays(21)
            && access.Saved.Prescription!.Paces.SingleOrDefault(p => p.Zone == Domain.Running.PaceZone.Tempo) is { } tempo)
        {
            var synced = observed.Training.Recordings.Where(r => r.Source == ActivitySource.Strava && r.Used).Select(r => r.ActivityId).ToHashSet();
            var efforts = observed.Results.Where(r => synced.Contains(r.Id) && r.Date >= from && r.Date <= access.Today
                && !entries.Any(c => c.Date == r.Date && (c.Pain != PainLevel.None || c.Ill || c.Cramps)))
                .OrderByDescending(r => r.Date).ThenByDescending(r => r.DistanceKm).DistinctBy(r => r.Date).Take(3).ToList();
            if (efforts.Count > 0)
            {
                var goal = Math.Abs(access.Saved.Inputs.DistanceKm!.Value - 42.195) <= 0.1 ? access.Saved.Inputs.GoalTime : (TimeSpan?)null;
                var pace = (tempo.FastestSecondsPerKm + tempo.SlowestSecondsPerKm) / 2 - PrivateCoachPilotRevisionRules.TempoGap(tempo, efforts.Select(r => Daniels.Vdot(r.DistanceKm * 1000, r.ElapsedSeconds)), goal);
                if (double.IsFinite(pace))
                {
                    var direction = pace > tempo.SlowestSecondsPerKm ? "slower than" : pace < tempo.FastestSecondsPerKm ? "faster than" : "within";
                    fitness = (null, $"Your recent hard efforts point to a tempo pace {direction} your current range. To review a change, upload one of those runs or enter its result.", false);
                }
            }
        }
        if (outlook.ReviewSlowerGoal && fitness.Request?.PaceShiftSeconds > 0)
            fitness = (null, "Review your training target before increasing speed work.", false);
        return new(access.Saved.Id, access.Saved.PilotConsent with { AutoEase = false }, access.Saved.PilotBenchmarks.OrderByDescending(b => b.Date).ToList(),
            outlook,
            Shared(builder.Build(access.Saved, paceDate: access.Today), assistant),
            access.Saved.PilotRevisions.Where(r => !assistant || !r.Automatic).Reverse().Take(50).Select(r => new PrivateCoachPilotRevisionDto(r.Id, r.At, r.Kind, r.Reason, r.Assistant, r.Undoes, r.After.Select(s => s.Date).Distinct().ToList()) { Automatic = r.Automatic }).ToList(),
            entries.Select(c => new PrivateCoachPilotCheckInDto(c.Date, c.SessionType, c.Status, c.Effort, c.Pain, c.DistanceKm, c.Duration?.TotalSeconds)).ToList(),
            uploads.Select(a => new PrivateCoachPilotUploadDto(a.LocalDate, a.DistanceKm, a.ElapsedTime.TotalSeconds, a.AverageHeartRate)).ToList(), latest)
        {
            ImportedTraining = observed?.Training,
            PaceReview = fitness.Request,
            PaceReviewNote = fitness.Note,
            TimeTrial = observed?.LatestTrial is { } trial
                ? TimeTrialRead.Of(trial, access.Saved.Inputs.DistanceKm.Value, (int)access.Saved.Inputs.GoalTime.TotalSeconds, access.Today) : null,
            RaceAim = assistant ? null : access.Saved.RaceAim,
            RaceAimVerdict = assistant ? GoalVerdict.NotAssessed : outlook.VerdictOn(access.Saved.RaceAim),
            GarminWeeks = weeks,
            WeeklyCoach = weekly,
        };
    }

    /// <summary>
    /// The pilot and its MCP tools can ease, but never make paces quicker while the weekly coach has paused increases:
    /// the same pain, illness, soreness, cramp and effort holds apply to every way of changing the plan.
    /// </summary>
    private async Task EnsureAgreesWithWeeklyCoachAsync(Access access, PrivateCoachPilotPreviewRequest input, CancellationToken cancellationToken)
    {
        if (input is not { Kind: PilotChangeKind.CalibratePaces, PaceShiftSeconds: > 0 }) return;
        var latest = await db.PersonalCoachWeeks.AsNoTracking()
            .Where(w => w.RunnerId == access.Runner.Id && w.SavedPlanId == access.Saved.Id && w.Status == PersonalCoachWeekStatus.Done)
            .OrderByDescending(w => w.WeekStart).Select(w => w.Review).FirstOrDefaultAsync(cancellationToken);
        if (await PersonalCoach.WeeklyCoachConsistency.IncreasesPausedAsync(db, access.Saved, latest, access.Today, cancellationToken))
            throw new ConflictException("weekly_coach_hold", "The weekly coach has paused increases after your recent feedback or recovery. Quicker paces wait for the next review; easing is still allowed.");
    }

    private static PrivateCoachPilotRevision MakeRevision(Access access, PrivatePrescription revised, Guid id, PilotChangeKind kind,
        string reason, bool assistant, string receiptHash, Guid? undoes = null)
    {
        var changed = revised.Sessions.Where(s => !PrescriptionRevision.Same(s, access.Saved.Prescription!.Sessions.Single(p => p.Id == s.Id))).ToList();
        var ids = changed.Select(s => s.Id).ToHashSet();
        return new(id, access.Now, kind, reason, assistant, receiptHash, undoes,
            access.Saved.Prescription!.Sessions.Where(s => ids.Contains(s.Id)).ToList(), changed, access.Saved.Prescription.Paces, revised.Paces);
    }

    private static string Fingerprint(Access access, IReadOnlySet<DateOnly> protectedDates) => Hash(JsonSerializer.Serialize(new
    {
        access.Saved.Id,
        access.Saved.Version,
        access.Saved.Inputs,
        access.Saved.Prescription,
        access.Saved.Adjustments,
        access.Saved.GymMoves,
        access.Saved.PilotConsent,
        access.Saved.PilotBenchmarks,
        protectedDates = protectedDates.Order().ToList(),
    }));

    private Proof ReadProof(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 16384) throw Changed();
        try { return JsonSerializer.Deserialize<Proof>(proofs.Unprotect(token)) ?? throw Changed(); }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException or ArgumentException) { throw Changed(); }
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { throw Changed(); }
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static ConflictException Changed() => new("pilot_preview_changed", "Your plan, evidence or local day changed, or this preview expired. Preview again before applying.");
    private static string Summary(PrivateCoachPilotPreviewRequest input) => input.Kind switch
    {
        PilotChangeKind.EaseWeek => "Ease eligible future easy and long runs by at most 15% of the written plan. Logged sessions, gym and taper stay fixed.",
        PilotChangeKind.EaseSession => "Replace one eligible future quality session with an easy run, keeping at least 85% of its written distance.",
        _ => "Calibrate Tempo and Interval only by at most 8 seconds/km from your hard result. Your race goal and Race pace band stay fixed. Owner review required.",
    };
}
