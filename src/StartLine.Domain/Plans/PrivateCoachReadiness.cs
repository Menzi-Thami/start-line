using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

public enum PrivateCoachVerdict { Hold, Progress, Ease }

/// <summary>A decision from the runner's own feedback. Missing performance evidence is a hold, never a failed workout.</summary>
public sealed record PrivateCoachReadiness(PrivateCoachVerdict Verdict, string Summary, PilotChangeKind? Kind,
    Guid? SessionId, IReadOnlyList<Guid> EvidenceIds)
{
    public const int EvidenceWindowDays = 21;
    public const int RecoveryWindowDays = 7;
    public const int MinimumComparableDays = 2;
    public const int ComfortableMargin = 2;
    public const double ComparableWorkFactor = 1.0;

    public static PrivateCoachReadiness Assess(PrivatePrescription current, PrivatePrescription written,
        IReadOnlyList<SessionCheckIn> feedback, DateOnly today, IReadOnlySet<DateOnly> protectedDates,
        IReadOnlySet<DateOnly> progressionBlockedDates, IReadOnlySet<Guid> consumed)
    {
        var race = current.Sessions.Single(s => s.Type == SessionType.Race);
        if (today >= race.Date.AddDays(-PrivateCoachPilotRevisionRules.TaperDays))
            return Hold("Your taper stays as prescribed. No automatic increase or reduction is due.");
        var recent = feedback.Where(c => c.Date >= today.AddDays(-EvidenceWindowDays) && c.Date <= today).ToList();
        var recovery = recent.Where(c => c.Date >= today.AddDays(-RecoveryWindowDays)).ToList();
        var own = recent.Where(c => !c.IsAdditional && !consumed.Contains(c.Id)).Select(c =>
            (Entry: c, Session: current.Sessions.SingleOrDefault(s => s.Date == c.Date && s.Type == c.SessionType)))
            .Where(pair => pair.Session is not null).Select(pair => (pair.Entry, Session: pair.Session!)).ToList();
        var hard = own.Where(pair => pair.Entry.Date >= today.AddDays(-RecoveryWindowDays)
            && pair.Entry.Status == CheckInStatus.Done && pair.Entry.Effort >= pair.Session.TargetRpe + ComfortableMargin).ToList();
        if (hard.Select(pair => pair.Entry.Date).Distinct().Count() >= MinimumComparableDays)
            return new(PrivateCoachVerdict.Ease, "Two recent runs felt substantially harder than planned. Ease upcoming training while you recover.",
                PilotChangeKind.EaseSession, null, hard.Select(pair => pair.Entry.Id).ToList());

        var candidates = current.Sessions.Where(s => s.Date > today
            && s.Date < today.AddDays(PrivateCoachPilotRevisionRules.HorizonDays)
            && s.Date < race.Date.AddDays(-PrivateCoachPilotRevisionRules.TaperDays)
            && !protectedDates.Contains(s.Date) && IsQuality(s)).OrderBy(s => s.Date).ToList();
        foreach (var session in candidates)
        {
            var missed = own.Where(pair => pair.Entry.Date >= today.AddDays(-RecoveryWindowDays)
                && Family(pair.Session) == Family(session) && IsMissed(pair.Entry)).ToList();
            if (missed.Select(pair => pair.Entry.Date).Distinct().Count() >= MinimumComparableDays)
            {
                if (WorkKm(session) < missed.Min(pair => WorkKm(pair.Session)) - .001
                    || WorkPace(session) > missed.Max(pair => WorkPace(pair.Session)) + 1)
                    return Hold("Your next written workout already eases the work or pace. Follow that adjustment rather than stacking another reduction.");
                return Bounded(current, written, today, protectedDates, session, PilotChangeKind.EaseIntensity,
                    "Two recent comparable workouts missed their work targets. Make the next work reps 3 seconds/km easier; keep the reps and recovery.",
                    missed.Select(pair => pair.Entry.Id).ToList());
            }
        }
        if (recovery.Any(c => c.Pain != PainLevel.None))
            return Hold("Recent feedback includes pain. Hold off on harder targets while you recover; use your plan's recovery options.");
        if (recovery.Any(c => c.Status is CheckInStatus.CutShort or CheckInStatus.SwappedForEasy || c.TargetsMet == false)
            || own.Any(pair => pair.Entry.Date >= today.AddDays(-RecoveryWindowDays) && pair.Entry.Effort >= pair.Session.TargetRpe + ComfortableMargin))
            return Hold("Recent results are mixed. Keep the current targets until recovery and workout completion are consistent.");

        var strong = own.Where(pair => IsQuality(pair.Session) && pair.Entry.Status == CheckInStatus.Done
            && pair.Entry.TargetsMet == true && pair.Entry.Pain == PainLevel.None
            && pair.Entry.Effort is { } rpe && rpe <= pair.Session.TargetRpe - ComfortableMargin
            && (pair.Entry.ActualSessionType is null || pair.Entry.ActualSessionType == pair.Session.Type)).ToList();
        var alreadyProgressing = false;
        foreach (var session in candidates.Where(s => !progressionBlockedDates.Contains(s.Date)))
        {
            var sameFamily = strong.Where(pair => Family(pair.Session) == Family(session)).ToList();
            var comparable = sameFamily.Where(pair => WorkKm(session) <= WorkKm(pair.Session) * ComparableWorkFactor + .001
                && WorkPace(session) >= WorkPace(pair.Session) - 1).ToList();
            if (sameFamily.Select(pair => pair.Entry.Date).Distinct().Count() >= MinimumComparableDays
                && comparable.Select(pair => pair.Entry.Date).Distinct().Count() < MinimumComparableDays)
                alreadyProgressing = true;
            if (comparable.Select(pair => pair.Entry.Date).Distinct().Count() >= MinimumComparableDays)
                return Bounded(current, written, today, protectedDates, session, PilotChangeKind.ProgressSession,
                    "Two comparable workouts were completed on target at least two effort points below the plan. Make the next work reps 3 seconds/km quicker; keep the reps and recovery.",
                    comparable.Select(pair => pair.Entry.Id).ToList());
        }
        if (alreadyProgressing)
            return Hold("Your next written workout already increases the work or pace. Keep that progression rather than adding another increase.");
        if (candidates.Count > 0 && candidates.All(s => progressionBlockedDates.Contains(s.Date)))
            return Hold("Keep the planned recovery or volume build. Extra intensity waits until after the cutback or return week.");
        return Hold("Keep the current targets. Progression needs two comparable workouts completed on target at a comfortably lower effort; a tick or easy run alone is not enough.");
    }

    public static bool IsQuality(PrivateSession session) => session.TargetRpe is >= 6 and <= 8
        && session.Type is SessionType.Intervals or SessionType.Tempo or SessionType.CruiseIntervals or SessionType.Fartlek or SessionType.ProgressionRun
        && Family(session) is not null;

    public static bool IsWork(PrivateStep step) => step.Kind == StepKind.Run && step.Zone is PaceZone.Tempo or PaceZone.Interval
        && step.FastestSecondsPerKm is not null && step.SlowestSecondsPerKm is not null;

    public static bool IsMissed(SessionCheckIn entry) => entry.TargetsMet == false
        || entry.Status is CheckInStatus.CutShort or CheckInStatus.SwappedForEasy;

    private static PaceZone? Family(PrivateSession session)
    {
        var zones = Leaves(session.Steps).Where(IsWork).Select(s => s.Zone!.Value).Distinct().ToList();
        return zones.Count == 1 ? zones[0] : null;
    }

    private static IEnumerable<PrivateStep> Leaves(IEnumerable<PrivateStep> source) => source.SelectMany(s =>
        s.Kind == StepKind.Repeat ? Leaves(s.Steps) : [s]);
    private static double WorkKm(PrivateSession session) => WorkOf(session.Steps).Km;
    private static double WorkPace(PrivateSession session)
    {
        var work = WorkOf(session.Steps);
        return work.Seconds / work.Km;
    }

    private static (double Km, double Seconds) WorkOf(IEnumerable<PrivateStep> steps)
    {
        double km = 0, seconds = 0;
        foreach (var step in steps)
        {
            if (step.Kind == StepKind.Repeat)
            {
                var block = WorkOf(step.Steps); km += step.Times * block.Km; seconds += step.Times * block.Seconds;
            }
            else if (IsWork(step)) { km += step.Kilometres; seconds += step.Kilometres * (step.FastestSecondsPerKm!.Value + step.SlowestSecondsPerKm!.Value) / 2; }
        }
        return (km, seconds);
    }

    private static PrivateCoachReadiness Bounded(PrivatePrescription current, PrivatePrescription written, DateOnly today,
        IReadOnlySet<DateOnly> protectedDates, PrivateSession session, PilotChangeKind kind, string summary, IReadOnlyList<Guid> evidence)
    {
        try { _ = PrivateCoachPilotRevisionRules.Propose(current, written, kind, today, protectedDates, sessionId: session.Id); }
        catch (DomainException exception) { return Hold($"Keep this workout unchanged. {exception.Message}"); }
        return new(kind == PilotChangeKind.ProgressSession ? PrivateCoachVerdict.Progress : PrivateCoachVerdict.Ease,
            summary, kind, session.Id, evidence);
    }

    public static PrivateCoachReadiness Hold(string reason) => new(PrivateCoachVerdict.Hold, reason, null, null, []);
}
