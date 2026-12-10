using System.Globalization;
using System.Text.RegularExpressions;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

public enum PilotChangeKind { EaseWeek, EaseSession, CalibratePaces, Undo, ProgressSession, EaseIntensity }

/// <summary>Separate permissions for assistant context, automatic easing/progression and bounded assistant writes.</summary>
public sealed record PrivateCoachPilotConsent(bool AssistantAccess = false, bool AutoEase = false, bool AssistantApply = false,
    bool AutoProgress = false);

/// <summary>A durable receipt and the exact prescription values needed for a safe, explicit undo.</summary>
public sealed record PrivateCoachPilotRevision(Guid Id, DateTimeOffset At, PilotChangeKind Kind, string Reason,
    bool Assistant, string ReceiptHash, Guid? Undoes, IReadOnlyList<PrivateSession> Before,
    IReadOnlyList<PrivateSession> After, IReadOnlyList<PrivatePace> PacesBefore, IReadOnlyList<PrivatePace> PacesAfter)
{
    public bool Automatic { get; init; }
    public IReadOnlyList<Guid> EvidenceIds { get; init; } = [];
}

/// <summary>The pilot's complete edit vocabulary. It cannot alter the race, goal, dates, identities or gym.</summary>
public static partial class PrivateCoachPilotRevisionRules
{
    public const int TaperDays = 14;
    public const int HorizonDays = 14;
    public const int MaxPaceShiftSeconds = 8;
    public const double MinimumWrittenShare = 0.85;
    public const int IntensityStepSeconds = 3;
    public const double MaximumIntensityChange = 0.10;

    public static PrivatePrescription Propose(PrivatePrescription current, PrivatePrescription written,
        PilotChangeKind kind, DateOnly today, IReadOnlySet<DateOnly> protectedDates,
        Guid? sessionId = null, DateOnly? weekStart = null, int? paceShiftSeconds = null)
    {
        var race = current.Sessions.Single(s => s.Type == SessionType.Race);
        if (!Enum.IsDefined(kind) || kind == PilotChangeKind.Undo || today >= race.Date.AddDays(-TaperDays))
            throw new DomainException("The pilot keeps the last 14 days before the race unchanged.");
        var protectedDays = protectedDates.Concat(current.Sessions.Where(s => s.Date >= race.Date.AddDays(-TaperDays)).Select(s => s.Date)).ToHashSet();
        PrivatePrescription revised;
        if (kind is PilotChangeKind.ProgressSession or PilotChangeKind.EaseIntensity)
        {
            var target = current.Sessions.SingleOrDefault(s => s.Id == sessionId);
            if (target is null || target.Date <= today || target.Date >= today.AddDays(HorizonDays)
                || protectedDays.Contains(target.Date) || !PrivateCoachReadiness.IsQuality(target)
                || weekStart is not null || paceShiftSeconds is not null)
                throw new DomainException("Choose an eligible future paced quality session in the next two weeks.");
            var shift = kind == PilotChangeKind.ProgressSession ? IntensityStepSeconds : -IntensityStepSeconds;
            var original = written.Sessions.Single(s => s.Id == target.Id);
            PrivateStep ShiftWork(PrivateStep step, PrivateStep baseline)
            {
                if (step.Kind == StepKind.Repeat)
                    return step with { Steps = [.. step.Steps.Zip(baseline.Steps).Select(pair => ShiftWork(pair.First, pair.Second))] };
                if (!PrivateCoachReadiness.IsWork(step)) return step;
                var fast = step.FastestSecondsPerKm!.Value - shift;
                var slow = step.SlowestSecondsPerKm!.Value - shift;
                if (fast < 90 || slow > 1800 || Math.Abs(shift) > step.FastestSecondsPerKm.Value * 0.02
                    || fast < baseline.FastestSecondsPerKm!.Value * (1 - MaximumIntensityChange)
                    || slow > baseline.SlowestSecondsPerKm!.Value * (1 + MaximumIntensityChange))
                    throw new DomainException("Work pace changes gradually, within 10% of the written workout. Keep this target until more training is reviewed.");
                return step with
                {
                    FastestSecondsPerKm = fast,
                    SlowestSecondsPerKm = slow,
                    Effort = ShiftQuotedPaces(step.Effort, [step], shift)
                };
            }
            if (!SameMeasuredWork(original, target))
                throw new DomainException("Keep the measured workout structure before changing its intensity.");
            var note = ShiftQuotedPaces(target.Notes, target.Steps, shift);
            var previousNotes = string.Join('\n', (note ?? "").Split('\n').Where(line => !line.StartsWith("Coach update:", StringComparison.Ordinal)));
            var instruction = kind == PilotChangeKind.ProgressSession
                ? "Coach update: Work reps are 3 seconds/km quicker after repeated comfortable, on-target sessions. Keep the same recoveries."
                : "Coach update: Work reps are 3 seconds/km easier after repeated missed targets. Keep the same reps and recoveries.";
            if (previousNotes.Length + instruction.Length + 1 > 1000)
                throw new DomainException("Keep the current workout until its long instructions can be reviewed without losing any guidance.");
            var changed = target with
            {
                Steps = [.. target.Steps.Zip(original.Steps).Select(pair => ShiftWork(pair.First, pair.Second))],
                Title = ShiftQuotedPaces(target.Title, target.Steps, shift)!,
                Notes = string.IsNullOrWhiteSpace(previousNotes) ? instruction : $"{previousNotes}\n{instruction}"
            };
            revised = current with { Sessions = [.. current.Sessions.Select(s => s.Id == target.Id ? changed : s)] };
        }
        else if (kind == PilotChangeKind.CalibratePaces)
        {
            if (paceShiftSeconds is not { } shift || shift == 0 || Math.Abs((long)shift) > MaxPaceShiftSeconds
                || sessionId is not null || weekStart is not null)
                throw new DomainException("Calibrate only Tempo and Interval by 1–8 seconds per kilometre, using a recorded hard benchmark.");
            PrivateStep Shift(PrivateStep step) => step.Kind == StepKind.Repeat
                ? step with { Steps = [.. step.Steps.Select(Shift)] }
                : step.Zone is PaceZone.Tempo or PaceZone.Interval && step.FastestSecondsPerKm is { } fast && step.SlowestSecondsPerKm is { } slow
                    ? step with
                    {
                        FastestSecondsPerKm = fast - shift,
                        SlowestSecondsPerKm = slow - shift,
                        Effort = ShiftQuotedPaces(step.Effort, [step], shift)
                    } : step;
            revised = current with
            {
                Paces = [.. current.Paces.Select(p => p.Zone is PaceZone.Tempo or PaceZone.Interval
                    ? p with { FastestSecondsPerKm = p.FastestSecondsPerKm - shift, SlowestSecondsPerKm = p.SlowestSecondsPerKm - shift } : p)],
                Sessions = [.. current.Sessions.Select(s => s.Date > today && s.Type is not (SessionType.Race or SessionType.Strength) && !protectedDays.Contains(s.Date)
                    ? s with { Steps = [.. s.Steps.Select(Shift)], Title = ShiftQuotedPaces(s.Title, s.Steps, shift)!,
                        Notes = ShiftQuotedPaces(s.Notes, s.Steps, shift) } : s)],
            };
            foreach (var pace in revised.Paces.Where(p => p.Zone is PaceZone.Tempo or PaceZone.Interval))
            {
                var original = written.Paces.Single(p => p.Zone == pace.Zone);
                if (Math.Abs(pace.FastestSecondsPerKm - original.FastestSecondsPerKm) > MaxPaceShiftSeconds
                    || Math.Abs(pace.SlowestSecondsPerKm - original.SlowestSecondsPerKm) > MaxPaceShiftSeconds)
                    throw new DomainException("Repeated calibrations cannot move a pace band more than 8 seconds/km from the written plan.");
            }
        }
        else if (kind == PilotChangeKind.EaseWeek)
        {
            var monday = today.AddDays(-((int)today.DayOfWeek + 6) % 7);
            var week = weekStart ?? monday;
            if (week != monday && week != monday.AddDays(7) || sessionId is not null || paceShiftSeconds is not null)
                throw new DomainException("Ease only the current or next week, without adding or moving sessions.");
            revised = PrescriptionRevision.Apply(current,
                new CoachChange(CoachChangeKind.LighterWeek, week, MinimumWrittenShare), today, protectedDays);
        }
        else
        {
            var target = current.Sessions.SingleOrDefault(s => s.Id == sessionId);
            if (target is null || !PrivatePrescription.IsHard(target) || target.Date >= today.AddDays(HorizonDays)
                || weekStart is not null || paceShiftSeconds is not null)
                throw new DomainException("Choose one future quality session in the next two weeks to ease.");
            revised = PrescriptionRevision.Apply(current,
                new CoachChange(CoachChangeKind.EasyInstead, SessionId: sessionId), today, protectedDays);
        }

        // A repeat request may never compound a 15% reduction. Keep at least 85% of the plan as written.
        var originals = written.Sessions.ToDictionary(s => s.Id);
        revised = revised with
        {
            Sessions = [.. revised.Sessions.Select(s =>
        {
            var before = current.Sessions.Single(p => p.Id == s.Id);
            if (PrescriptionRevision.Same(before, s)) return s;
            var minimum = originals[s.Id].DistanceKm * MinimumWrittenShare;
            if (s.DistanceKm >= minimum - 0.001) return s;
            if (kind == PilotChangeKind.CalibratePaces)
                throw new DomainException("Calibration cannot reduce running below the pilot's written-plan limit.");
            if (before.DistanceKm < minimum - 0.001)
                throw new DomainException("This session has already reached the pilot's easing limit.");
            if (kind == PilotChangeKind.EaseSession)
                return s with { Steps = [s.Steps[0] with { DistanceKm = Math.Ceiling(minimum * 1000) / 1000 }] };
            return before; // An already-eased easy run stays exactly as it was.
        })]
        };
        if (kind is PilotChangeKind.EaseWeek or PilotChangeKind.EaseSession)
            revised = revised with
            {
                Sessions = [.. revised.Sessions.Select(s =>
            {
                var before = current.Sessions.Single(p => p.Id == s.Id);
                if (PrescriptionRevision.Same(before, s)) return s;
                // Imported words can quote the old workout/distance. Keep the steps authoritative after easing.
                if (kind == PilotChangeKind.EaseSession)
                    return s with { Notes = "The original quality session has been replaced with easy, conversational running. Follow the updated distance below; no fast repetitions today." };
                var title = s.Type switch
                {
                    SessionType.LongRunFastFinish => "Long run with fast finish",
                    SessionType.LongRunRacePace => "Long run with race-pace blocks",
                    SessionType.LongRun or SessionType.MediumLongRun => "Long run",
                    SessionType.EasyWithStrides => "Easy run with strides",
                    SessionType.Recovery => "Recovery run",
                    SessionType.Shakeout => "Short easy run",
                    _ => "Easy run",
                };
                return s with { Title = $"{title} (eased by your coach)",
                    Notes = "Your coach shortened the easy running. Follow the updated steps below; any strides or quality blocks keep their prescribed effort and recovery." };
            })]
            };
        EnsureSafe(current, revised, today, protectedDates);
        if (current.Sessions.Zip(revised.Sessions).All(p => PrescriptionRevision.Same(p.First, p.Second)) && SamePaces(current.Paces, revised.Paces))
            throw new DomainException("There are no eligible sessions to change within the pilot's limits.");
        return revised;
    }

    // Only replace quoted bands that match an edited quality step. Other numbers and race/easy bands stay intact.
    private static string? ShiftQuotedPaces(string? text, IReadOnlyList<PrivateStep> steps, int shift)
    {
        if (text is null) return null;
        IEnumerable<PrivateStep> Leaves(IEnumerable<PrivateStep> source) => source.SelectMany(s =>
            s.Kind == StepKind.Repeat ? Leaves(s.Steps) : [s]);
        var bands = Leaves(steps).Where(s => s.Zone is PaceZone.Tempo or PaceZone.Interval
            && s.FastestSecondsPerKm is not null && s.SlowestSecondsPerKm is not null)
            .Select(s => (Fast: (int)Math.Round(s.FastestSecondsPerKm!.Value), Slow: (int)Math.Round(s.SlowestSecondsPerKm!.Value))).ToHashSet();
        return QuotedPaceBand().Replace(text, match =>
        {
            var fast = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            var slow = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
            return bands.Contains((fast, slow)) ? $"{PersonalCoach.Clock(fast - shift)}–{PersonalCoach.Clock(slow - shift)}" : match.Value;
        });
    }

    [GeneratedRegex(@"(\d{1,2}):(\d{2})\s*[-–]\s*(\d{1,2}):(\d{2})", RegexOptions.CultureInvariant, 200)]
    private static partial Regex QuotedPaceBand();

    public static void EnsureSafe(PrivatePrescription before, PrivatePrescription after, DateOnly today, IReadOnlySet<DateOnly> protectedDates)
    {
        PrescriptionRevision.EnsureOnlyFutureChanged(before, after, today);
        foreach (var old in before.Sessions)
        {
            var updated = after.Sessions.Single(s => s.Id == old.Id);
            if (old.Date != updated.Date || ((old.Type is SessionType.Race or SessionType.Strength || protectedDates.Contains(old.Date)) && !PrescriptionRevision.Same(old, updated)))
                throw new DomainException("The race, gym, logged runs, dates and existing adjustments stay unchanged.");
            // Duration steps estimate kilometres from pace. A pace calibration keeps their actual seconds/reps fixed.
            if (updated.DistanceKm > old.DistanceKm + 0.001 && !SameMeasuredWork(old, updated))
                throw new DomainException("The pilot cannot increase running distance.");
        }
        foreach (var old in before.Paces.Where(p => p.Zone is not (PaceZone.Tempo or PaceZone.Interval)))
            if (after.Paces.Single(p => p.Zone == old.Zone) != old)
                throw new DomainException("The race, easy, recovery and long-run pace bands stay unchanged.");
    }

    public static bool SamePaces(IReadOnlyList<PrivatePace> a, IReadOnlyList<PrivatePace> b) =>
        a.Count == b.Count && a.OrderBy(p => p.Zone).SequenceEqual(b.OrderBy(p => p.Zone));

    private static bool SameMeasuredWork(PrivateSession a, PrivateSession b) => a.Type == b.Type && a.Zone == b.Zone
        && a.TargetRpe == b.TargetRpe && a.Steps.Count == b.Steps.Count && a.Steps.Zip(b.Steps).All(p => SameMeasuredStep(p.First, p.Second));

    private static bool SameMeasuredStep(PrivateStep a, PrivateStep b) => a.Kind == b.Kind && a.Zone == b.Zone && a.Times == b.Times
        && a.DistanceKm == b.DistanceKm && a.DurationSeconds == b.DurationSeconds && a.Steps.Count == b.Steps.Count
        && a.Steps.Zip(b.Steps).All(p => SameMeasuredStep(p.First, p.Second));
}
