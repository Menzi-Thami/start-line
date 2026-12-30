using System.Globalization;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

public static class MarathonProgression
{
    public static bool IsBuild(CoachChangeKind kind) =>
        kind is CoachChangeKind.AddDistance or CoachChangeKind.MarathonBlock or CoachChangeKind.MarathonGoal;

    private static bool Ready(PersonalWeekReview week) =>
        week.Verdict == PersonalVerdict.Progress && week.Flags.Count == 0 && week.EaseSignals.Count == 0
        && week.Signals is
        {
            DoneKm: >= 35, RunsDone: >= 3, LoadRatio: >= 0.8 and <= 1.2,
            HrvOffNights: < 3, SleepHours: >= 6, RestingHeartRateChange: < 4
        }
        && week.Signals.DoneKm >= week.Signals.PlannedKm * 0.9
        && week.Sessions.Any(s => s.DoneKm >= 16 && s.DoneKm >= s.PlannedKm * 0.95);

    // A race aim is an upper bound on ambition. A faster suggestion still needs the full readiness review.
    public static int NextTarget(TimeSpan goal, TimeSpan? aim)
    {
        var current = (int)goal.TotalSeconds;
        var step = current - 300;
        if (aim is null) return step;
        return Math.Min(current, Math.Max(step, (int)aim.Value.TotalSeconds - 1));
    }

    public static CoachChange? Propose(PrivatePrescription plan, PersonalWeekReview current,
        PersonalWeekReview? previous, DateOnly today, IReadOnlySet<DateOnly> blocked, TimeSpan goal, TimeSpan? aim = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(blocked);
        if (previous is null || previous.WeekStart.AddDays(7) != current.WeekStart || !Ready(current) || !Ready(previous)
            || previous.Suggestion == CoachSuggestionStatus.Accepted || goal.TotalHours is < 2 or > 7
            || current.Change.Kind is not (CoachChangeKind.None or CoachChangeKind.Paces)
            || current.Change.PaceShiftSeconds < 0) return null;

        var race = plan.Sessions.Single(s => s.Type == SessionType.Race);
        var monday = current.TargetWeek;
        if (Math.Abs(race.DistanceKm - 42.195) > 0.1 || race.Date < monday.AddDays(28)) return null;
        var runs = plan.Sessions.Where(s => s.Type != SessionType.Strength && s.Date >= monday && s.Date < monday.AddDays(7)).ToList();
        var km = runs.Sum(s => s.DistanceKm);
        var recent = Math.Min(previous.Signals.DoneKm, current.Signals.DoneKm);
        if (km < current.Signals.PlannedKm * 0.95 || km > recent * 1.08) return null;

        var trial = current.TimeTrial ?? previous.TimeTrial;
        var candidate = NextTarget(goal, aim);
        if (trial is { Metres: >= 10000, RaceKm: >= 42 and <= 42.3, PredictedRaceSeconds: > 0 } &&
            candidate < goal.TotalSeconds && trial.PredictedRaceSeconds <= candidate && candidate >= 7200 && !blocked.Contains(race.Date)
            && current.Sessions.Concat(previous.Sessions).Any(s => s.DoneKm >= 24 && s.WorkMinutesPlanned >= 30
                && s.WorkMinutesAtPace >= s.WorkMinutesPlanned * 0.9
                && plan.Sessions.Any(p => p.Id == s.SessionId && p.Type == SessionType.LongRunRacePace)))
        {
            var pace = Math.Floor(candidate / race.DistanceKm);
            return new(CoachChangeKind.MarathonGoal, monday, GoalSeconds: candidate,
                Summary: string.Create(CultureInfo.InvariantCulture, $"Your timed result and long run support testing {TimeSpan.FromSeconds(candidate):h\\:mm\\:ss}. Set the race target and marathon pace to {PersonalCoach.Clock(pace)}/km. Keep distances unchanged."));
        }
        if (current.TimeTrial is not null) return null;
        bool Eligible(PrivateSession s) => s.Date > today && !blocked.Contains(s.Date)
            && s.Steps is [{ Kind: StepKind.Run, DistanceKm: > 0, Zone: PaceZone.Easy or PaceZone.LongRun }];
        var longRun = runs.FirstOrDefault(s => s.Type == SessionType.LongRun && Eligible(s) && s.DistanceKm is >= 18 and <= 30
            && s.DistanceKm <= current.Sessions.Max(o => o.DoneKm) + 2
            && !plan.Sessions.Any(p => Math.Abs(p.Date.DayNumber - s.Date.DayNumber) == 1 && PrivatePrescription.IsHard(p)));
        if (longRun is not null && runs.Count(PrivatePrescription.IsHard) < 3
            && !runs.Any(s => s.Type == SessionType.LongRunRacePace)
            && current.Sessions.Any(o => o.WorkMinutesPlanned >= 15 && o.WorkMinutesAtPace >= o.WorkMinutesPlanned * 0.9))
        {
            var pace = (int)Math.Floor(goal.TotalSeconds / race.DistanceKm);
            return new(CoachChangeKind.MarathonBlock, monday, SessionId: longRun.Id, GoalSeconds: (int)goal.TotalSeconds,
                Summary: string.Create(CultureInfo.InvariantCulture, $"After two steady weeks, run {longRun.Date:dd MMM} as {longRun.DistanceKm - 6:0.##} km easy, 4 km at {PersonalCoach.Clock(pace)}–{PersonalCoach.Clock(pace + 5)}/km and 2 km easy. Same total distance."));
        }
        var easy = runs.FirstOrDefault(s => s.Type == SessionType.Easy && Eligible(s) && s.DistanceKm is >= 5 and <= 12);
        return easy is not null && km + 1 <= recent * 1.05
            ? new(CoachChangeKind.AddDistance, monday, SessionId: easy.Id,
                Summary: string.Create(CultureInfo.InvariantCulture, $"Two steady weeks support adding 1 easy km on {easy.Date:dd MMM}, from {easy.DistanceKm:0.##} to {easy.DistanceKm + 1:0.##} km. Weekly total {km + 1:0.##} km."))
            : null;
    }
}
