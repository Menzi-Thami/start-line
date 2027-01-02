using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

public enum LifeSituation { MissedRun, ShortOnTime, Travelling, Unwell, MoveLongRun, MoveRun, SwapRuns }

/// <summary>
/// What the runner says happened. <paramref name="Date"/> is the missed run, the short day, or the first travel day;
/// <paramref name="Until"/> the last travel day; <paramref name="Days"/> how many days unwell, from today;
/// <paramref name="MoveTo"/> the day to run a missed or moved session instead, or for a swap, the other run's day.
/// </summary>
public sealed record LifeChange(LifeSituation Situation, DateOnly? Date = null, DateOnly? Until = null, int? Minutes = null, bool CanRun = true, int? Days = null, DateOnly? MoveTo = null);

/// <summary>The changes a situation suggests, and for a move, the days it could safely go to.</summary>
public sealed record LifeProposal(IReadOnlyList<SessionRevision> Changes, IReadOnlyList<DateOnly> MoveTargets);

/// <summary>
/// Life happens: a missed run, a short day, travel, illness or a long run that has to move. Each turns into real changes
/// to upcoming sessions, previewed before they're applied and undone one day at a time. The rules keep a hard day off the
/// day either side of another hard day, never make up missed kilometres, and never touch a session already done, a
/// past day, strength or the race.
/// </summary>
public static class LifeHappens
{
    public const int HorizonDays = 14;
    public const double TravelEasyCapKm = 8;
    public const double ComebackCapKm = 5;
    public const int ComebackSessions = 2;
    public static readonly IReadOnlyList<int> ShortMinutes = [20, 30, 45, 60];

    private static readonly SessionType[] Gentle = [SessionType.Easy, SessionType.Recovery, SessionType.EasyWithStrides, SessionType.Shakeout, SessionType.Strength];

    /// <summary>Anything that isn't easy running or strength needs an easy day either side.</summary>
    public static bool IsHard(SessionType type) => !Gentle.Contains(type);

    /// <param name="plan">The plan as the runner sees it, with <paramref name="adjustments"/> already applied.</param>
    /// <param name="adjustments">The plan's saved changes, so a run that was moved before moves again from where it was written.</param>
    public static LifeProposal Propose(TrainingPlan plan, DateOnly today, LifeChange change, IReadOnlyList<SessionCheckIn> checkIns,
        IReadOnlyList<SessionRevision>? adjustments = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(checkIns);
        // The day a session was written on. A moved session points back there, because that's where the plan keeps it.
        DateOnly Origin(PlannedSession s) =>
            adjustments?.LastOrDefault(r => r.MovedFrom is not null && r.Date == s.Date && r.RunsAs() == s.Type)?.MovedFrom ?? s.Date;
        var sessions = plan.Weeks.SelectMany(w => w.Sessions).ToList();
        var runs = sessions.Where(s => SessionCheckIn.IsCheckable(s.Type) && s.Type != SessionType.Strength).ToList();
        bool Done(PlannedSession s) => checkIns.Any(c => !c.IsAdditional && c.Date == s.Date && c.SessionType == s.Type)
            || plan.RanElsewhere?.Any(r => r.Ran == s.Date) == true;
        var open = runs.Where(s => s.Date >= today && s.Date < today.AddDays(HorizonDays) && s.Type != SessionType.Race && !s.IsEvent && !Done(s)).ToList();
        if (change.Situation is LifeSituation.MissedRun or LifeSituation.ShortOnTime or LifeSituation.MoveRun or LifeSituation.SwapRuns
            && runs.Any(s => s.IsEvent && (s.Date == change.Date || s.Date == change.MoveTo))) throw new DomainException(PlannedSession.EventStays);
        var pace = plan.Paces[PaceZone.Easy];

        SessionRevision Revise(PlannedSession s, double? km) =>
            new(today, s.Date, s.Type, s.Title, s.DistanceKm, km is null ? null : Math.Min(km.Value, s.DistanceKm), pace.Fastest.SecondsPerKilometre, pace.Slowest.SecondsPerKilometre);

        switch (change.Situation)
        {
            case LifeSituation.ShortOnTime:
                {
                    var session = open.FirstOrDefault(s => s.Date == change.Date) ?? throw new DomainException("Choose a run from today on that isn't done yet.");
                    if (change.Minutes is not { } minutes || !ShortMinutes.Contains(minutes)) throw new DomainException("Choose 20, 30, 45 or 60 minutes.");
                    // Easy running for the time there is: hard work isn't squeezed into less time.
                    var km = Math.Floor(minutes * 60 / pace.Slowest.SecondsPerKilometre * 4) / 4;
                    return km >= session.DistanceKm && !IsHard(session.Type)
                        ? new([], [])
                        : new([Revise(session, km < RemainingWeek.MinimumRunKm ? null : km)], []);
                }

            case LifeSituation.Travelling:
                {
                    if (change.Date is not { } from || change.Until is not { } until || until < from || from < today || until >= today.AddDays(HorizonDays))
                        throw new DomainException($"Choose travel days from today to the next {HorizonDays} days.");
                    var away = open.Where(s => s.Date >= from && s.Date <= until).ToList();
                    return new([.. away
                    .Where(s => !change.CanRun || IsHard(s.Type) || s.DistanceKm > TravelEasyCapKm)
                    .Select(s => Revise(s, change.CanRun ? Math.Min(s.DistanceKm, TravelEasyCapKm) : null))], []);
                }

            case LifeSituation.Unwell:
                {
                    if (change.Days is not (>= 1 and <= 7) || change.Days is not { } days) throw new DomainException("Choose 1 to 7 days.");
                    // Rest while unwell, then come back easy and short for the next couple of runs.
                    var resting = open.Where(s => s.Date < today.AddDays(days)).Select(s => Revise(s, null));
                    var comeback = open.Where(s => s.Date >= today.AddDays(days)).Take(ComebackSessions)
                        .Where(s => IsHard(s.Type) || s.DistanceKm > ComebackCapKm)
                        .Select(s => Revise(s, Math.Min(s.DistanceKm, ComebackCapKm)));
                    return new([.. resting.Concat(comeback)], []);
                }

            case LifeSituation.MissedRun:
                {
                    var missed = runs.FirstOrDefault(s => s.Date == change.Date && s.Date < today && s.Date >= WeekStart(plan, today) && s.Type != SessionType.Race && !s.IsEvent)
                        ?? throw new DomainException("Choose a run from earlier this week.");
                    if (Done(missed)) throw new DomainException("That run is already logged.");
                    // Easy runs are let go: missed kilometres are never made up. A key session can move to a safe free day.
                    var targets = IsHard(missed.Type) ? SafeDays(plan, runs, today, missed, ignore: null) : [];
                    return Moved(missed, Origin(missed), targets, change.MoveTo, today, restSource: false);
                }

            case LifeSituation.MoveLongRun:
                {
                    var longRun = open.Where(s => s.Date < WeekStart(plan, today).AddDays(7))
                        .FirstOrDefault(s => s.Type is SessionType.LongRun or SessionType.LongRunFastFinish or SessionType.LongRunRacePace or SessionType.MediumLongRun)
                        ?? throw new DomainException("There's no long run left to move this week.");
                    return Moved(longRun, Origin(longRun), SafeDays(plan, runs, today, longRun, ignore: longRun.Date), change.MoveTo, today, restSource: true);
                }

            case LifeSituation.MoveRun:
                {
                    // Any run left this week (not done, not the race) to any free day this week. The runner decides: hard days
                    // side by side are allowed here, and the app warns about them, where Move my long run only offers safe days.
                    var run = open.FirstOrDefault(s => s.Date == change.Date && s.Date < WeekStart(plan, today).AddDays(7))
                        ?? throw new DomainException("Choose a run from today to the end of this week that isn't done yet.");
                    return Moved(run, Origin(run), FreeDays(plan, runs, today, run), change.MoveTo, today, restSource: true);
                }

            case LifeSituation.SwapRuns:
                {
                    // Two runs left this week trade days, each as written. Nothing is overwritten or stacked: a swap is the
                    // way onto a day that already has a run. Like Move run, hard days side by side are allowed (the app warns),
                    // including on race eve. Neither run may land on or after the race.
                    var weekEnd = WeekStart(plan, today).AddDays(7);
                    var run = open.FirstOrDefault(s => s.Date == change.Date && s.Date < weekEnd)
                        ?? throw new DomainException("Choose a run from today to the end of this week that isn't done yet.");
                    var partners = open.Where(o => o.Date < weekEnd && o.Date != run.Date && o.Date < plan.RaceDate && run.Date < plan.RaceDate).ToList();
                    var targets = partners.Select(p => p.Date).Distinct().ToList();
                    if (change.MoveTo is not { } to) return new([], targets);
                    var other = partners.FirstOrDefault(p => p.Date == to) ?? throw new DomainException("Choose one of the runs offered.");
                    var (runFrom, otherFrom) = (Origin(run), Origin(other));
                    // Rests first, then the moves: a run swapped back home cancels its own rest (SavedPlan.MergeAdjustments).
                    List<SessionRevision> changes = [];
                    if (runFrom == run.Date) changes.Add(Rest(run, today));
                    if (otherFrom == other.Date) changes.Add(Rest(other, today));
                    changes.Add(MoveTo(run, other.Date, runFrom, today));
                    changes.Add(MoveTo(other, run.Date, otherFrom, today));
                    return new(changes, targets);
                }

            default:
                throw new DomainException("Choose what happened.");
        }
    }

    /// <param name="origin">The day the session was written on: its own day, or where an earlier move took it from.</param>
    private static LifeProposal Moved(PlannedSession session, DateOnly origin, IReadOnlyList<DateOnly> targets, DateOnly? moveTo, DateOnly today, bool restSource)
    {
        if (moveTo is not { } to)
        {
            return new([], targets);
        }

        if (!targets.Contains(to))
        {
            throw new DomainException("Choose one of the days offered.");
        }

        // A session moved before already rests its written day; moving it again only changes where it's run.
        List<SessionRevision> changes = [MoveTo(session, to, origin, today)];
        if (restSource && origin == session.Date)
        {
            changes.Insert(0, Rest(session, today));
        }

        return new(changes, targets);
    }

    private static SessionRevision Rest(PlannedSession session, DateOnly today) =>
        new(today, session.Date, session.Type, session.Title, session.DistanceKm, null);

    private static SessionRevision MoveTo(PlannedSession session, DateOnly to, DateOnly origin, DateOnly today) =>
        new(today, to, session.Type, session.Title, session.DistanceKm, session.DistanceKm, MovedFrom: origin);

    /// <summary>
    /// Free days left this week (from today, no run planned) where a hard session fits: no hard run the day before or after,
    /// and not the day before the race. <paramref name="ignore"/> is the session's own day when it's moving.
    /// </summary>
    private static List<DateOnly> SafeDays(TrainingPlan plan, IReadOnlyList<PlannedSession> runs, DateOnly today, PlannedSession session, DateOnly? ignore)
    {
        var (first, end) = MoveWindow(plan, today);
        bool HardOn(DateOnly day) => runs.Any(r => r.Date == day && r.Date != ignore && (r.IsEvent || IsHard(r.Type)));
        return [.. Enumerable.Range(0, end.DayNumber - first.DayNumber + 1).Select(first.AddDays)
            .Where(day => day != ignore && day != session.Date && !runs.Any(r => r.Date == day))
            .Where(day => !HardOn(day.AddDays(-1)) && !HardOn(day.AddDays(1)) && day.AddDays(1) != plan.RaceDate && day < plan.RaceDate)];
    }

    /// <summary>Free days left this week, from today: no run planned, strictly before the race.</summary>
    private static List<DateOnly> FreeDays(TrainingPlan plan, IReadOnlyList<PlannedSession> runs, DateOnly today, PlannedSession session)
    {
        var (first, end) = MoveWindow(plan, today);
        return [.. Enumerable.Range(0, end.DayNumber - first.DayNumber + 1).Select(first.AddDays)
            .Where(day => day != session.Date && !runs.Any(r => r.Date == day) && day < plan.RaceDate)];
    }

    /// <summary>
    /// The week Life happens works on: the plan's week that holds today, or, before the plan starts, its first week (the week
    /// the runner is about to run, so a run in it can be moved ahead of time). Otherwise the calendar week of today.
    /// </summary>
    private static DateOnly WeekStart(TrainingPlan plan, DateOnly today) =>
        plan.Weeks.FirstOrDefault(w => w.StartDate <= today && today < w.StartDate.AddDays(7))?.StartDate
        ?? (plan.Weeks.Count > 0 && today < plan.Weeks[0].StartDate ? plan.Weeks[0].StartDate : today.AddDays(-(((int)today.DayOfWeek + 6) % 7)));

    /// <summary>The days a run can move to: from today (or the week's first day, before the plan starts) to the week's Sunday.</summary>
    private static (DateOnly First, DateOnly Last) MoveWindow(TrainingPlan plan, DateOnly today)
    {
        var start = WeekStart(plan, today);
        return (today > start ? today : start, start.AddDays(6));
    }
}
