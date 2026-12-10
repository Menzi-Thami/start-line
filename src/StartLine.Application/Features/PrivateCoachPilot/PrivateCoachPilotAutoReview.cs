using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Plans;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.PrivateCoachPilot;

public interface IPrivateCoachPilotAutoReview
{
    Task<bool> RunDueAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>One evidence-based progression or easing a week; neither direction requires a Garmin coach.</summary>
internal sealed class PrivateCoachPilotAutoReview(IApplicationDbContext db, IPrivateCoachPilotSettings settings,
    PlanBuilder builder) : IPrivateCoachPilotAutoReview
{
    public const int FeedbackWindowDays = 7;
    public const int EffortAbovePlan = 2;
    public const int MinimumFeedbackDays = 2;

    public async Task<bool> RunDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!settings.Enabled || settings.RunnerId is not { } runnerId) return false;
        var runner = await db.Runners.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runnerId, cancellationToken);
        if (runner is not { PrivatePrescriptionsEnabled: true } || !runner.HasAccepted(PrivacyNotice.CurrentVersion)) return false;
        var saved = await db.SavedPlans.SingleOrDefaultAsync(p => p.RunnerId == runnerId && p.Status == SavedPlanStatus.Active, cancellationToken);
        if (saved?.Prescription is not { } prescription || !(saved.PilotConsent.AutoEase || saved.PilotConsent.AutoProgress)) return false;
        var zone = TimeProviderExtensions.ZoneOf(runner.TimeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).Date);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var race = prescription.Sessions.Single(s => s.Type == SessionType.Race);
        if (today >= race.Date.AddDays(-PrivateCoachPilotRevisionRules.TaperDays)
            || saved.PilotRevisions.Any(r => r.Automatic && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.At, zone).Date) >= monday)) return false;

        var consumed = saved.PilotRevisions.SelectMany(r => r.EvidenceIds).ToHashSet();
        var feedback = await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id
            && c.Date >= today.AddDays(-PrivateCoachReadiness.EvidenceWindowDays) && c.Date <= today)
            .ToListAsync(cancellationToken);
        var watch = await db.PersonalCoachWeeks.AsNoTracking().Where(w => w.RunnerId == runnerId && w.SavedPlanId == saved.Id
            && w.Status == PersonalCoachWeekStatus.Done && w.WeekStart >= monday.AddDays(-7) && w.WeekStart <= monday)
            .OrderByDescending(w => w.WeekStart).FirstOrDefaultAsync(cancellationToken);
        // Two separate owner-authored feedback days are sufficient. Garmin access is not a prerequisite, and
        // missing provider data must not invalidate the runner's own reported effort.
        var harder = feedback.Where(c => !c.IsAdditional && c.Status == CheckInStatus.Done && c.Date >= today.AddDays(-FeedbackWindowDays)
            && !consumed.Contains(c.Id) && prescription.Sessions.Any(s => s.Date == c.Date
            && s.Type == c.SessionType && c.Effort >= s.TargetRpe + EffortAbovePlan)).ToList();
        var watchSaysEase = watch?.Review?.Verdict == PersonalVerdict.Ease && !consumed.Contains(watch.Id);

        var protectedDates = (await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id)
            .Select(c => c.Date).ToListAsync(cancellationToken))
            .Concat(await db.Activities.AsNoTracking().Where(a => a.RunnerId == runnerId && a.Source == ActivitySource.Upload)
                .Select(a => a.LocalDate).ToListAsync(cancellationToken))
            .Concat(saved.Adjustments.Select(a => a.Date))
            .Concat(saved.Adjustments.Where(a => a.MovedFrom != null).Select(a => a.MovedFrom!.Value)).ToHashSet();
        var readiness = PrivateCoachPolicy.Assess(saved, feedback, today, protectedDates, builder.BuildPlan(saved, paceDate: today));
        var adaptive = !watchSaysEase && (readiness.Kind == PilotChangeKind.ProgressSession && saved.PilotConsent.AutoProgress
            || readiness.Kind == PilotChangeKind.EaseIntensity && saved.PilotConsent.AutoEase);
        if (!adaptive && (!saved.PilotConsent.AutoEase
            || harder.Select(c => c.Date).Distinct().Count() < MinimumFeedbackDays && !watchSaysEase)) return false;
        var quality = prescription.Sessions.Where(s => s.Date > today && s.Date < today.AddDays(PrivateCoachPilotRevisionRules.HorizonDays)
            && s.Date < race.Date.AddDays(-PrivateCoachPilotRevisionRules.TaperDays) && !protectedDates.Contains(s.Date)
            && s.Type is not (SessionType.Race or SessionType.Strength or SessionType.LongRun or SessionType.MediumLongRun)
            && PrivatePrescription.IsHard(s)).OrderBy(s => s.Date);
        var candidates = quality.Select(s => (Kind: PilotChangeKind.EaseSession, SessionId: (Guid?)s.Id, WeekStart: (DateOnly?)null))
            .Append((Kind: PilotChangeKind.EaseWeek, SessionId: (Guid?)null, WeekStart: (DateOnly?)monday));
        if (adaptive) candidates = [(readiness.Kind!.Value, readiness.SessionId, null)];
        var baseline = builder.BuildPlan(SavedPlanMapping.ToQuery(saved));
        var kind = PilotChangeKind.EaseWeek;
        PrivatePrescription? revised = null;
        foreach (var candidate in candidates)
        {
            try
            {
                var proposed = PrivateCoachPilotRevisionRules.Propose(prescription, saved.WrittenForPilot(), candidate.Kind, today, protectedDates,
                    sessionId: candidate.SessionId, weekStart: candidate.WeekStart);
                proposed.Validate(baseline, baseline.StartDate);
                revised = proposed;
                kind = candidate.Kind;
                break;
            }
            catch (DomainException)
            {
                // A short or already-eased workout may have no safe replacement. Try the next bounded option.
            }
        }
        if (revised is null) return false; // Every candidate was ineligible; retain the plan.
        var changed = revised.Sessions.Where(s => !PrescriptionRevision.Same(s, prescription.Sessions.Single(old => old.Id == s.Id))).ToList();
        var ids = changed.Select(s => s.Id).ToHashSet();
        var receipt = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"private-auto:v1:{saved.Id:N}:{monday:yyyy-MM-dd}")));
        var reason = adaptive ? readiness.Summary : watchSaysEase ? "Automatic review: recent recovery and training signals support an easier session."
            : "Automatic review: at least two recent runs felt harder than their planned effort in your recorded feedback.";
        var revision = new PrivateCoachPilotRevision(Guid.NewGuid(), now, kind, reason, false, receipt, null,
            prescription.Sessions.Where(s => ids.Contains(s.Id)).ToList(), changed, prescription.Paces, revised.Paces)
        {
            Automatic = true,
            EvidenceIds = adaptive ? readiness.EvidenceIds : [.. harder.Select(c => c.Id), .. watchSaysEase ? new[] { watch!.Id } : []],
        };
        saved.ReviseByPilot(revised, revision, today, protectedDates);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return false; }
        return true;
    }

}
