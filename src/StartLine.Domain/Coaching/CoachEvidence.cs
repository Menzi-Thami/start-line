using StartLine.Domain.Activities;
using StartLine.Domain.Plans;

namespace StartLine.Domain.Coaching;

/// <summary>
/// What the coach may make a call from. A call is kept for good (<see cref="CoachWeek"/>), so it's made only from what
/// Taperday may keep for good: the runner's check-ins (ticks included) and the runs they uploaded. A run synced from
/// Strava is a 7-day cache, and anything derived from it may be kept no longer than the run itself (Strava API Policy
/// 6.2, with 5.3 and 5.5 on derived data), so it never reaches a call, however the caller found it.
/// </summary>
public static class CoachEvidence
{
    /// <summary>Whether a run may count towards a kept call: uploads only.</summary>
    public static bool MayCount(Activity run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run.Source == ActivitySource.Upload;
    }

    /// <summary>Each of the week's runs with the runner's check-in on it and the uploaded run that matched it, if any.</summary>
    public static IReadOnlyList<RunEvidence> ForWeek(IEnumerable<PlannedSession> sessions, IEnumerable<SessionCheckIn> checkIns, IEnumerable<Activity> runs)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(checkIns);
        ArgumentNullException.ThrowIfNull(runs);
        var answers = checkIns.Where(c => !c.IsAdditional).ToList();
        var uploads = runs.Where(MayCount).ToList();
        return
        [
            .. sessions
                .Where(s => SessionCheckIn.IsCheckable(s.Type))
                .Select(s =>
                {
                    var checkIn = answers.FirstOrDefault(c => c.Date == s.Date && c.SessionType == s.Type);
                    var run = uploads.FirstOrDefault(a => a.LocalDate == s.Date && a.PlannedSession?.SessionType == s.Type);
                    return new RunEvidence(s, checkIn?.Answers, run?.DistanceKm, run?.ComparedWithPlan?.Pace, run?.HeartRateDriftPercent, LateFadePercent(run));
                }),
        ];
    }

    /// <summary>
    /// How much slower a run got: its second half against its first, or its last third against the rest, whichever is worse.
    /// A fade that only starts late barely shows in the halves.
    /// </summary>
    private static double? LateFadePercent(Activity? run)
    {
        if (run?.Halves is not { FirstHalfPaceSecondsPerKm: > 0 } halves) return null;
        var fade = halves.SecondHalfSlowerBySecondsPerKm / halves.FirstHalfPaceSecondsPerKm;
        var splits = run.Splits.Where(s => s.IsFullKilometre).OrderBy(s => s.Number).ToList();
        if (splits.Count >= FewestSplitsForThirds)
        {
            var late = splits.Count / 3;
            fade = Math.Max(fade, splits.TakeLast(late).Average(s => s.PaceSecondsPerKm) / splits.SkipLast(late).Average(s => s.PaceSecondsPerKm) - 1);
        }

        return Math.Round(fade * 100, 1);
    }

    private const int FewestSplitsForThirds = 9;

    /// <summary>
    /// Runs the runner timed themselves: a distance and a time they typed in, for someone without files to upload. An entry
    /// linked to an imported run is left out, so nothing from Strava can arrive this way.
    /// </summary>
    public static IEnumerable<Effort> ReportedEfforts(IEnumerable<SessionCheckIn> checkIns)
    {
        ArgumentNullException.ThrowIfNull(checkIns);
        return checkIns
            .Where(c => c is { ActivityId: null, DistanceKm: > 0, Duration: not null } && c.Status != CheckInStatus.Skipped)
            .Select(c => new Effort(c.Date, c.DistanceKm!.Value * 1000, c.Duration!.Value));
    }

    /// <summary>
    /// A time trial the runner logged on its own: one hard, timed run of a benchmark distance. It's a test the coach asks
    /// for, not unplanned load, so it doesn't cost the week it's in.
    /// </summary>
    public static bool IsTimeTrial(SessionCheckIn checkIn)
    {
        ArgumentNullException.ThrowIfNull(checkIn);
        return checkIn is { IsAdditional: true, ActivityId: null, Status: CheckInStatus.Done, Duration: not null, Effort: >= HardestEffort, DistanceKm: >= 3 and <= 10.5 };
    }

    /// <summary>How hard a time trial has to feel to count as one.</summary>
    public const int HardestEffort = 8;

    /// <summary>
    /// The week with its time trial standing in for the hard session it replaced that day. Without this, testing yourself
    /// as asked would read as a missed session. <paramref name="aheadOfGoal"/>: it pointed to a race quicker than the goal.
    /// </summary>
    public static IReadOnlyList<RunEvidence> WithTimeTrial(IReadOnlyList<RunEvidence> week, SessionCheckIn trial, bool aheadOfGoal)
    {
        ArgumentNullException.ThrowIfNull(week);
        ArgumentNullException.ThrowIfNull(trial);
        return [.. week.Select(e =>
            e.Session.Date == trial.Date && ExpectedEffort.IsHard(e.Session.Type) && e.RecordedKm is null && (e.CheckIn is null || e.CheckIn.Status == CheckInStatus.Skipped)
                ? e with { CheckIn = new CheckInAnswers(CheckInStatus.Done, null, trial.Pain), Pace = aheadOfGoal ? PaceVerdict.Faster : null }
                : e)];
    }

    /// <summary>The best efforts the fitness estimate may use: from uploaded runs only.</summary>
    public static IEnumerable<Effort> Efforts(IEnumerable<Activity> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        return runs.Where(MayCount).SelectMany(a => a.BestEfforts.Select(e => new Effort(a.LocalDate, e.DistanceMetres, e.Elapsed)));
    }
}
