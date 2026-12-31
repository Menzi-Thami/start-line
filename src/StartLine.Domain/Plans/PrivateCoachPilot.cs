using System.Globalization;
using System.Text.RegularExpressions;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

public enum PilotChangeKind { EaseWeek, EaseSession, CalibratePaces, Undo }

/// <summary>Independent permission for assistant reads/previews and bounded easing by the existing weekly coach.</summary>
/// <summary>AutoEase is retained only to read historic consent. The pilot is suggestion-only and never grants automatic writes.</summary>
public sealed record PrivateCoachPilotConsent(bool AssistantAccess = false, bool AutoEase = false);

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

    public static double ReviewPace(IEnumerable<double> recentFitness, TimeSpan? marathonGoal)
    {
        var values = recentFitness.Take(3).Order().ToArray();
        if (values.Length == 0) return double.NaN;
        var fitness = (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;
        if (marathonGoal is { } goal) fitness = Math.Min(fitness, Daniels.Vdot(42195, goal.TotalSeconds));
        return Daniels.SecondsPerKm(fitness, 0.87);
    }

    /// <summary>
    /// How much faster (positive) or slower tempo should be for these results, in seconds per kilometre, before any limit.
    /// A marathon target holds back faster paces it doesn't need. It never makes a good result look like a slow one.
    /// </summary>
    public static double TempoGap(PrivatePace tempo, IEnumerable<double> recentFitness, TimeSpan? marathonGoal)
    {
        ArgumentNullException.ThrowIfNull(tempo);
        var now = (tempo.FastestSecondsPerKm + tempo.SlowestSecondsPerKm) / 2;
        var gap = now - ReviewPace(recentFitness, null);
        return gap > 0 && marathonGoal is { } goal ? Math.Clamp(now - GoalTraining.TempoPace(goal.TotalSeconds), 0, gap) : gap;
    }

    public static PrivatePrescription Propose(PrivatePrescription current, PrivatePrescription written,
        PilotChangeKind kind, DateOnly today, IReadOnlySet<DateOnly> protectedDates,
        Guid? sessionId = null, DateOnly? weekStart = null, int? paceShiftSeconds = null, bool provenByTimeTrial = false)
    {
        var race = current.Sessions.Single(s => s.Type == SessionType.Race);
        var marathonSpeed = kind == PilotChangeKind.CalibratePaces && Math.Abs(race.DistanceKm - 42.195) <= 0.1;
        if (marathonSpeed && (race.Date <= today.AddDays(21) || (paceShiftSeconds > 0 && race.Date < today.AddDays(provenByTimeTrial ? GoalTraining.ClosedDays : 42))))
            throw new DomainException("Keep speed work fixed during taper and avoid faster repetitions with under six weeks left.");
        if (!Enum.IsDefined(kind) || kind == PilotChangeKind.Undo || today >= race.Date.AddDays(-TaperDays))
            throw new DomainException("The pilot keeps the last 14 days before the race unchanged.");
        var protectedDays = protectedDates.Concat(current.Sessions.Where(s => s.Date >= race.Date.AddDays(marathonSpeed ? -21 : -TaperDays)).Select(s => s.Date)).ToHashSet();
        PrivatePrescription revised;
        if (kind == PilotChangeKind.CalibratePaces)
        {
            if (paceShiftSeconds is not { } shift || shift == 0 || Math.Abs((long)shift) > MaxPaceShiftSeconds
                || sessionId is not null || weekStart is not null)
                throw new DomainException("Calibrate only Tempo and Interval by 1–8 seconds per kilometre, using a recorded hard benchmark.");
            PrivateStep Shift(PrivateStep step) => step.Kind == StepKind.Repeat
                ? step with { Steps = [.. step.Steps.Select(Shift)] }
                : step.Zone is PaceZone.Tempo or PaceZone.Interval && !WeeklyOperations.IsSteadyFinish(step)
                    && step.FastestSecondsPerKm is { } fast && step.SlowestSecondsPerKm is { } slow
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
                Sessions = [.. current.Sessions.Select(s => s.Date > today && s.Type is not (SessionType.Race or SessionType.Strength) && !s.IsTimeTrial && !protectedDays.Contains(s.Date)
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
    private static string? ShiftQuotedPaces(string? text, IReadOnlyList<PrivateStep> steps, int shift) =>
        RequotePaces(text, steps, zone => zone is PaceZone.Tempo or PaceZone.Interval ? shift : 0);

    /// <summary>Rewrites each quoted pace band that belongs to one of these steps by how much its zone gets faster. Other numbers stay.</summary>
    internal static string? RequotePaces(string? text, IReadOnlyList<PrivateStep> steps, Func<PaceZone?, int> fasterBy)
    {
        if (text is null) return null;
        IEnumerable<PrivateStep> Leaves(IEnumerable<PrivateStep> source) => source.SelectMany(s =>
            s.Kind == StepKind.Repeat ? Leaves(s.Steps) : [s]);
        var bands = Leaves(steps).Where(s => fasterBy(s.Zone) != 0 && s.FastestSecondsPerKm is not null && s.SlowestSecondsPerKm is not null)
            .GroupBy(s => (Fast: (int)Math.Round(s.FastestSecondsPerKm!.Value), Slow: (int)Math.Round(s.SlowestSecondsPerKm!.Value)))
            .ToDictionary(g => g.Key, g => fasterBy(g.First().Zone));
        return QuotedPaceBand().Replace(text, match =>
        {
            int Seconds(int minutes) => int.Parse(match.Groups[minutes].Value, CultureInfo.InvariantCulture) * 60
                + int.Parse(match.Groups[minutes + 1].Value, CultureInfo.InvariantCulture);
            var (fast, slow) = (Seconds(1), Seconds(4));
            // The dash stays as it was written, so going back to the first paces puts back the same words.
            return bands.TryGetValue((fast, slow), out var by)
                ? $"{PersonalCoach.Clock(fast - by)}{match.Groups[3].Value}{PersonalCoach.Clock(slow - by)}" : match.Value;
        });
    }

    [GeneratedRegex(@"(\d{1,2}):(\d{2})(\s*[-–]\s*)(\d{1,2}):(\d{2})", RegexOptions.CultureInvariant, 200)]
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

    /// <summary>The target hasn't moved in between, so sessions put back would still match it.</summary>
    public static bool SameRacePace(IReadOnlyList<PrivatePace> a, IReadOnlyList<PrivatePace> b) =>
        a.Where(p => p.Zone == PaceZone.Race).SequenceEqual(b.Where(p => p.Zone == PaceZone.Race));

    private static bool SameMeasuredWork(PrivateSession a, PrivateSession b) => a.Type == b.Type && a.Zone == b.Zone
        && a.TargetRpe == b.TargetRpe && a.Steps.Count == b.Steps.Count && a.Steps.Zip(b.Steps).All(p => SameMeasuredStep(p.First, p.Second));

    private static bool SameMeasuredStep(PrivateStep a, PrivateStep b) => a.Kind == b.Kind && a.Zone == b.Zone && a.Times == b.Times
        && a.DistanceKm == b.DistanceKm && a.DurationSeconds == b.DurationSeconds && a.Steps.Count == b.Steps.Count
        && a.Steps.Zip(b.Steps).All(p => SameMeasuredStep(p.First, p.Second));
}
