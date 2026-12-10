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
}

/// <summary>Authenticated, purpose-separated proof; implementations must reject tampering.</summary>
public interface IPrivateCoachPilotProofs
{
    string Protect(string payload);
    string Unprotect(string token);
}

public sealed record PrivateCoachPilotConsentRequest(bool AssistantAccess, bool AutoEase, bool AssistantApply = false, bool AutoProgress = false);
public sealed record PrivateCoachPilotAvailabilityRequest(DateOnly From, DateOnly Until, string Reason);
public sealed record PrivateCoachPilotAvailabilityDto(bool Applied, string Message, IReadOnlyList<DateOnly> Dates, TrainingPlanDto Plan);
public sealed record PrivateCoachPilotBenchmarkRequest(DateOnly Date, double DistanceKm, int ElapsedSeconds, int Effort, PrivateBenchmarkKind Kind);
public sealed record PrivateCoachPilotPreviewRequest(PilotChangeKind Kind, string Reason, Guid? SessionId = null,
    DateOnly? WeekStart = null, int? PaceShiftSeconds = null, Guid? BenchmarkId = null);
public sealed record PrivateCoachPilotApplyRequest(string Token);
public sealed record PrivateCoachPilotUndoRequest(Guid RevisionId);
public sealed record PrivateCoachPilotRevisionDto(Guid Id, DateTimeOffset At, PilotChangeKind Kind, string Reason,
    bool Assistant, Guid? Undoes, IReadOnlyList<DateOnly> Dates)
{
    public bool Automatic { get; init; }
}
public sealed record PrivateCoachPilotCheckInDto(DateOnly Date, SessionType SessionType, CheckInStatus Status,
    int? Effort, PainLevel Pain, double? DistanceKm, double? DurationSeconds, bool? TargetsMet = null);
public sealed record PrivateCoachAssessmentDto(PrivateCoachVerdict Verdict, string Summary, DateOnly? SessionDate,
    int EvidenceCount, bool AutomaticAllowed);
public sealed record PrivateCoachPilotUploadDto(DateOnly Date, double DistanceKm, double ElapsedSeconds, int? AverageHeartRate);
public sealed record PrivateCoachPilotDto(Guid PlanId, PrivateCoachPilotConsent Consent,
    IReadOnlyList<PrivateBenchmarkResult> Benchmarks, PrivateTrainingOutlook Outlook, TrainingPlanDto Plan,
    IReadOnlyList<PrivateCoachPilotRevisionDto> Revisions, IReadOnlyList<PrivateCoachPilotCheckInDto> CheckIns,
    IReadOnlyList<PrivateCoachPilotUploadDto> Uploads, PersonalWeekReview? LatestReview)
{
    public PrivateCoachAssessmentDto? Assessment { get; init; }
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
    Task<PrivateCoachPilotAvailabilityDto> ApplyAvailabilityAsync(PrivateCoachPilotAvailabilityRequest input, CancellationToken cancellationToken);
    /// <summary>Owner only: re-checks an existing preview, such as one an assistant made, and shows it again. Never writes.</summary>
    Task<PrivateCoachPilotPreviewDto> ReviewAsync(PrivateCoachPilotApplyRequest input, CancellationToken cancellationToken);
    Task<PrivateCoachPilotApplyDto> UndoAsync(PrivateCoachPilotUndoRequest input, CancellationToken cancellationToken);
}

/// <summary>One runner's bounded private-plan operations, shared by the owner app and the separately scoped MCP transport.</summary>
internal sealed class PrivateCoachPilotService(IApplicationDbContext db, CurrentRunner current,
    IPrivateCoachPilotSettings settings, IPrivateCoachPilotProofs proofs, PlanBuilder builder, TimeProvider time) : IPrivateCoachPilot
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
        access.Saved.SetPilotConsent(input.AssistantAccess, input.AutoEase, input.AssistantApply, input.AutoProgress);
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
        var proposal = await ProposeAsync(access, input, protectedDates, cancellationToken);
        var revised = proposal.Prescription;
        var expires = access.Now.Add(PreviewLifetime);
        var proof = new Proof(access.Runner.Id, access.Saved.Id, access.Today, expires,
            await FingerprintAsync(access, protectedDates, cancellationToken), input, Guid.NewGuid(), assistant);
        var before = builder.Build(access.Saved, paceDate: access.Today);
        return new(proofs.Protect(JsonSerializer.Serialize(proof)), expires,
            input.Kind == PilotChangeKind.CalibratePaces || assistant && (!access.Saved.PilotConsent.AssistantApply
                || input.Kind == PilotChangeKind.ProgressSession && !access.Saved.PilotConsent.AutoProgress || AutomaticChangeThisWeek(access)),
            Summary(input), before, Describe(access, revised), input.Reason.Trim(), assistant);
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
        if (proof.Fingerprint != await FingerprintAsync(access, protectedDates, cancellationToken)) throw Changed();
        var revised = (await ProposeAsync(access, proof.Request, protectedDates, cancellationToken)).Prescription;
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
        if (proof.Fingerprint != await FingerprintAsync(access, protectedDates, cancellationToken)) throw Changed();
        var proposal = await ProposeAsync(access, proof.Request, protectedDates, cancellationToken);
        var revised = proposal.Prescription;
        if (assistant && (!access.Saved.PilotConsent.AssistantApply || !proof.FromAssistant || proof.Request.Kind == PilotChangeKind.CalibratePaces
            || proof.Request.Kind == PilotChangeKind.ProgressSession && !access.Saved.PilotConsent.AutoProgress))
            return new(false, true, null, "Only the owner can apply this. Give them the preview's review link: it opens this exact proposal in Taperday, where they can check it and choose Apply.", await ContextAsync(access, cancellationToken, assistant: true));
        if (assistant && AutomaticChangeThisWeek(access))
            return new(false, true, null, "An automatic change was already made this local week. Ask the owner to review any further change.", await ContextAsync(access, cancellationToken, assistant: true));
        var revision = MakeRevision(access, revised, proof.ReceiptId, proof.Request.Kind, proof.Request.Reason.Trim(), proof.FromAssistant, receiptHash);
        if (proposal.EvidenceIds.Count > 0)
            revision = revision with { Automatic = assistant, EvidenceIds = proposal.EvidenceIds };
        else if (assistant)
        {
            var feedbackIds = await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == access.Saved.Id
                && !c.IsAdditional && c.Status == CheckInStatus.Done && c.Effort != null
                && c.Date >= access.Today.AddDays(-PrivateCoachPilotAutoReview.FeedbackWindowDays) && c.Date <= access.Today)
                .Select(c => c.Id).ToListAsync(cancellationToken);
            revision = revision with { Automatic = true, EvidenceIds = feedbackIds };
        }
        access.Saved.ReviseByPilot(revised, revision, access.Today, protectedDates);
        await SaveAsync(cancellationToken);
        return new(true, false, revision.Id, "Your private plan was updated in place.", await ContextAsync(access, cancellationToken, assistant));
    }

    public async Task<PrivateCoachPilotAvailabilityDto> ApplyAvailabilityAsync(PrivateCoachPilotAvailabilityRequest input, CancellationToken cancellationToken)
    {
        var access = await RequireAsync(true, true, cancellationToken);
        if (!access.Saved.PilotConsent.AssistantApply)
            throw new ForbiddenException("pilot_assistant_apply_required", "Allow bounded assistant changes in the owner app first.");
        var race = access.Saved.Prescription!.Sessions.Single(s => s.Type == SessionType.Race);
        if (input is null || input.From <= access.Today || input.Until < input.From
            || input.Until >= access.Today.AddDays(LifeHappens.HorizonDays)
            || input.Until >= race.Date.AddDays(-PrivateCoachPilotRevisionRules.TaperDays)
            || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 280 || input.Reason.Any(char.IsControl))
            throw new Domain.Common.DomainException("Give the owner's stated future travel dates within the next 14 days, before the protected taper, and a reason of 1–280 characters.");
        var change = new LifeChange(LifeSituation.Travelling, input.From, input.Until, CanRun: false);
        if (access.Saved.Adjustments.Any(r => r.MovedFrom is not null && r.Date >= access.Today))
            throw new ConflictException("private_move_restore_required", "Restore upcoming moved runs before changing travel dates.");
        var plan = RemainingWeek.Apply(builder.BuildPlan(access.Saved, paceDate: access.Today, original: true), access.Saved.Adjustments);
        var entries = await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == access.Saved.Id
            && c.Date >= access.Today.AddDays(-7) && c.Date < access.Today.AddDays(LifeHappens.HorizonDays)).ToListAsync(cancellationToken);
        var proposal = LifeHappens.Propose(plan, access.Today, change, entries, access.Saved.Adjustments);
        if (proposal.Changes.Count == 0)
            return new(false, "No prescribed running remains in those travel dates.", [], builder.Build(access.Saved, paceDate: access.Today));
        var protectedDates = await ProtectedDatesAsync(access, cancellationToken);
        if (proposal.Changes.Any(c => protectedDates.Contains(c.Date)))
            throw new ConflictException("pilot_availability_protected", "A travel date has logged running or an existing adjustment. Review it in the owner app.");
        // Same domain travel rules and row-version-protected owner entity; a concurrent consent change also rejects the save.
        access.Saved.ApplyLifeChange([.. proposal.Changes.Select(c => c with { Reason = input.Reason.Trim(), Assistant = true })], access.Today);
        await SaveAsync(cancellationToken);
        return new(true, "The stated travel dates are rest. No missed kilometres were moved elsewhere. Restore them through Change my plan if needed.",
            proposal.Changes.Select(c => c.Date).Distinct().ToList(), builder.Build(access.Saved, paceDate: access.Today));
    }

    private static bool AutomaticChangeThisWeek(Access access)
    {
        var monday = access.Today.AddDays(-(((int)access.Today.DayOfWeek + 6) % 7));
        var zone = TimeProviderExtensions.ZoneOf(access.Runner.TimeZone);
        return access.Saved.PilotRevisions.Any(r => r.Automatic
            && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.At, zone).Date) >= monday);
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
            || pacesChanged && !PrivateCoachPilotRevisionRules.SamePaces(target.PacesAfter, prescription.Paces))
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
            .Concat(access.Saved.Adjustments.Where(a => a.MovedFrom != null).Select(a => a.MovedFrom!.Value)).ToHashSet();
    }

    private sealed record Proposal(PrivatePrescription Prescription, IReadOnlyList<Guid> EvidenceIds);

    private async Task<Proposal> ProposeAsync(Access access, PrivateCoachPilotPreviewRequest input,
        IReadOnlySet<DateOnly> protectedDates, CancellationToken cancellationToken)
    {
        if (input is null || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 280 || input.Reason.Any(char.IsControl))
            throw new Domain.Common.DomainException("Give a short reason of 1–280 characters for the proposed change.");
        IReadOnlyList<Guid> evidenceIds = [];
        if (input.Kind is PilotChangeKind.ProgressSession or PilotChangeKind.EaseIntensity)
        {
            var entries = await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == access.Saved.Id
                && c.Date >= access.Today.AddDays(-PrivateCoachReadiness.EvidenceWindowDays) && c.Date <= access.Today).ToListAsync(cancellationToken);
            var readiness = PrivateCoachPolicy.Assess(access.Saved, entries, access.Today, protectedDates,
                builder.BuildPlan(access.Saved, paceDate: access.Today));
            if (readiness.Kind != input.Kind || readiness.SessionId != input.SessionId)
                throw new Domain.Common.DomainException(readiness.Summary);
            evidenceIds = readiness.EvidenceIds;
        }
        if (input.Kind == PilotChangeKind.CalibratePaces)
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
            access.Today, protectedDates, input.SessionId, input.WeekStart, input.PaceShiftSeconds);
        Validate(access, revised);
        return new(revised, evidenceIds);
    }

    private void Validate(Access access, PrivatePrescription revised)
    {
        var baseline = builder.BuildPlan(SavedPlanMapping.ToQuery(access.Saved));
        revised.Validate(baseline, baseline.StartDate);
    }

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
            .OrderByDescending(c => c.Date).ToListAsync(cancellationToken);
        var uploads = await db.Activities.AsNoTracking().Where(a => a.RunnerId == access.Runner.Id && a.Source == ActivitySource.Upload && a.LocalDate >= from && a.LocalDate <= access.Today)
            .OrderByDescending(a => a.LocalDate).Take(60).ToListAsync(cancellationToken);
        // Provider-derived Garmin disclosure has not been verified for this pilot. Keep it in the owner app only.
        var latest = assistant ? null : await db.PersonalCoachWeeks.AsNoTracking().Where(w => w.RunnerId == access.Runner.Id && w.SavedPlanId == access.Saved.Id && w.Status == PersonalCoachWeekStatus.Done)
            .OrderByDescending(w => w.WeekStart).Select(w => w.Review).FirstOrDefaultAsync(cancellationToken);
        var readiness = PrivateCoachPolicy.Assess(access.Saved, entries, access.Today, await ProtectedDatesAsync(access, cancellationToken),
            builder.BuildPlan(access.Saved, paceDate: access.Today));
        var weeklyLimit = AutomaticChangeThisWeek(access);
        if (weeklyLimit) readiness = PrivateCoachReadiness.Hold("Your coach already made this local week's adjustment. Follow the updated targets; the next change needs fresh workout evidence.");
        var automaticAllowed = !weeklyLimit && (readiness.Verdict == PrivateCoachVerdict.Progress
            ? access.Saved.PilotConsent.AutoProgress : readiness.Verdict == PrivateCoachVerdict.Ease && access.Saved.PilotConsent.AutoEase);
        return new(access.Saved.Id, access.Saved.PilotConsent, access.Saved.PilotBenchmarks.OrderByDescending(b => b.Date).ToList(),
            PrivateTrainingOutlook.Assess(access.Saved.Inputs.DistanceKm!.Value, (int)access.Saved.Inputs.GoalTime.TotalSeconds, access.Today, access.Saved.PilotBenchmarks),
            builder.Build(access.Saved, paceDate: access.Today),
            access.Saved.PilotRevisions.Where(r => !assistant || !r.Automatic || r.Assistant
                || r.Kind is PilotChangeKind.ProgressSession or PilotChangeKind.EaseIntensity).Reverse().Take(50).Select(r => new PrivateCoachPilotRevisionDto(r.Id, r.At, r.Kind, r.Reason, r.Assistant, r.Undoes, r.After.Select(s => s.Date).Distinct().ToList()) { Automatic = r.Automatic }).ToList(),
            entries.Take(60).Select(c => new PrivateCoachPilotCheckInDto(c.Date, c.SessionType, c.Status, c.Effort, c.Pain, c.DistanceKm, c.Duration?.TotalSeconds, c.TargetsMet)).ToList(),
            uploads.Select(a => new PrivateCoachPilotUploadDto(a.LocalDate, a.DistanceKm, a.ElapsedTime.TotalSeconds, a.AverageHeartRate)).ToList(), latest)
        {
            Assessment = new(readiness.Verdict, readiness.Summary,
            readiness.SessionId is { } sessionId ? access.Saved.Prescription!.Sessions.Single(s => s.Id == sessionId).Date : null,
            readiness.EvidenceIds.Count, automaticAllowed)
        };
    }

    private static PrivateCoachPilotRevision MakeRevision(Access access, PrivatePrescription revised, Guid id, PilotChangeKind kind,
        string reason, bool assistant, string receiptHash, Guid? undoes = null)
    {
        var changed = revised.Sessions.Where(s => !PrescriptionRevision.Same(s, access.Saved.Prescription!.Sessions.Single(p => p.Id == s.Id))).ToList();
        var ids = changed.Select(s => s.Id).ToHashSet();
        return new(id, access.Now, kind, reason, assistant, receiptHash, undoes,
            access.Saved.Prescription!.Sessions.Where(s => ids.Contains(s.Id)).ToList(), changed, access.Saved.Prescription.Paces, revised.Paces);
    }

    private async Task<string> FingerprintAsync(Access access, IReadOnlySet<DateOnly> protectedDates, CancellationToken cancellationToken)
    {
        var from = access.Today.AddDays(-42);
        var entries = await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == access.Saved.Id
            && c.Date >= from && c.Date <= access.Today).OrderBy(c => c.Id).ToListAsync(cancellationToken);
        var uploads = await db.Activities.AsNoTracking().Where(a => a.RunnerId == access.Runner.Id
            && a.Source == ActivitySource.Upload && a.LocalDate >= from && a.LocalDate <= access.Today)
            .OrderBy(a => a.Id).Select(a => new { a.Id, a.LocalDate, a.DistanceKm, a.ElapsedTime, a.AverageHeartRate })
            .ToListAsync(cancellationToken);
        return Hash(JsonSerializer.Serialize(new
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
            feedback = entries.Select(c => new { c.Id, c.Date, c.SessionType, c.IsAdditional, c.Answers }),
            uploads,
        }));
    }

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
        PilotChangeKind.ProgressSession => "Progress the next comparable work reps by 3 seconds/km after repeated comfortable, on-target workouts. Keep the same reps and recovery.",
        PilotChangeKind.EaseIntensity => "Make the next comparable work reps 3 seconds/km easier after repeated missed targets. Keep the session's purpose, reps and recovery.",
        _ => "Calibrate Tempo and Interval only by at most 8 seconds/km from your hard result. Your race goal and Race pace band stay fixed. Owner review required.",
    };
}
