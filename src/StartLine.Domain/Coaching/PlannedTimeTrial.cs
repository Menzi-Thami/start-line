using StartLine.Domain.Activities;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <summary>
/// A time trial in a private plan. It's run to be measured, so its time is the result: how hard the runner says it felt
/// never decides whether it counts.
/// </summary>
/// <param name="Date">The day it was moved to or done on, or else the day it was planned.</param>
/// <param name="EasyPace">The plan's quickest easy pace. Anything slower wasn't a time trial.</param>
/// <param name="TempoPace">The plan's slowest tempo pace. On another day, only something this quick can be the trial.</param>
/// <param name="HardDays">Days with a hard session of their own, which can't stand in for the trial.</param>
public sealed record PlannedTimeTrial(DateOnly PlannedOn, DateOnly Date, double Km, double EasyPace, double TempoPace, IReadOnlySet<DateOnly> HardDays)
{
    /// <summary>What the runner said on the earlier plan it comes from. Empty for the current plan's own.</summary>
    public IReadOnlyList<SessionCheckIn> CheckIns { get; init; } = [];

    public IReadOnlyList<PrivateRecordingFeedback> Feedback { get; init; } = [];

    /// <summary>Results over the usual race distances are kept with a run. One this close to the trial's distance measures it.</summary>
    private const double NearDistanceShare = 0.005;

    /// <summary>How close a run's own fast stretch has to be to the trial's distance to be the trial.</summary>
    private const double StretchFrom = 0.97, StretchTo = 1.03;

    /// <summary>A trial run this many days early or late is still found, when its own day has no run.</summary>
    public const int NearbyDays = 2;

    /// <summary>A watch can read a little short of the distance. This much of it is the whole distance.</summary>
    public const double WholeDistanceShare = 0.99;

    /// <summary>A typed distance this much over the trial's includes a warm-up, so its time says nothing about the trial.</summary>
    public const double TypedDistanceShare = 1.02;

    public static IReadOnlyList<PlannedTimeTrial> Of(SavedPlan plan, DateOnly from, DateOnly until)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Prescription is not { } written || plan.PrescriptionAsRun is not { } asRun) return [];
        var hard = asRun.Sessions.Where(s => PrivatePrescription.IsHard(s) && !s.IsTimeTrial).Select(s => s.Date).ToHashSet();
        double Pace(PaceZone zone, Func<PrivatePace, double> of) => written.Paces.Where(p => p.Zone == zone).Select(of).DefaultIfEmpty(0).First();
        return [.. asRun.Sessions.Where(s => s.IsTimeTrial && s.TrialKm is not null && s.Date >= from && s.Date <= until).OrderBy(s => s.Date)
            .Select(s => new PlannedTimeTrial(written.Sessions.Single(w => w.Id == s.Id).Date, s.Date, s.TrialKm!.Value,
                Pace(PaceZone.Easy, p => p.FastestSecondsPerKm), Pace(PaceZone.Tempo, p => p.SlowestSecondsPerKm), hard))];
    }

    /// <summary>The run it was done in, with the time over its distance. Null when no run covers the distance.</summary>
    public (Activity Run, int Seconds)? Find(IReadOnlyList<Activity> runs, IReadOnlyList<SessionCheckIn> checkIns)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(checkIns);
        var own = runs.Where(r => r.LocalDate == Date).ToList();
        if (own.Count > 0) return Best(own, EasyPace);
        // They say they did it that day, without a recording, so a run on another day is a different one.
        if (checkIns.Any(c => c.Date == Date && !c.IsAdditional && c.Status == CheckInStatus.Done)) return null;
        for (var away = 1; away <= NearbyDays; away++)
        {
            var near = runs.Where(r => Math.Abs(r.LocalDate.DayNumber - Date.DayNumber) == away && !HardDays.Contains(r.LocalDate)).ToList();
            if (Best(near, TempoPace) is { } found) return found;
        }

        return null;
    }

    /// <summary>The time the runner typed in for exactly the trial, when there's no recording of that day.</summary>
    public int? Typed(IReadOnlyList<SessionCheckIn> checkIns)
    {
        ArgumentNullException.ThrowIfNull(checkIns);
        var entry = checkIns.Where(c => c.Date == Date && c is { ActivityId: null, Status: CheckInStatus.Done, DistanceUnreported: false, Duration: not null, DistanceKm: not null }
            && c.DistanceKm >= Km * WholeDistanceShare && c.DistanceKm <= Km * TypedDistanceShare).OrderBy(c => c.IsAdditional).FirstOrDefault();
        return entry is null || !Quicker(Whole(entry.Duration!.Value.TotalSeconds, entry.DistanceKm!.Value), EasyPace) ? null
            : (int)Math.Round(Whole(entry.Duration.Value.TotalSeconds, entry.DistanceKm.Value));
    }

    private (Activity, int)? Best(IEnumerable<Activity> runs, double slowest) => runs
        // A treadmill's distance is the watch's guess, and an impossible kilometre means the GPS jumped.
        .Where(r => r.Kind != ActivityKind.TreadmillRun && !r.Splits.Any(s => s.DistanceMetres >= 500
            && s.MovingTime.TotalSeconds * 1000 / s.DistanceMetres < PrivateTrainingOutlook.MinimumSecondsPerKm))
        .Select(r => (Run: r, Seconds: Over(r))).Where(r => r.Seconds is { } s && Quicker(s, slowest))
        .OrderBy(r => r.Seconds).Select(r => ((Activity, int)?)(r.Run, (int)Math.Round(r.Seconds!.Value))).FirstOrDefault();

    /// <summary>The clock never stops during the stretch, so a rest inside it counts.</summary>
    private double? Over(Activity run) =>
        run.BestEfforts.Where(e => Math.Abs(e.DistanceMetres / 1000 - Km) <= Km * NearDistanceShare).OrderBy(e => Math.Abs(e.DistanceMetres / 1000 - Km)).FirstOrDefault() is { } near
            ? near.Elapsed.TotalSeconds * (Km * 1000) / near.DistanceMetres
        : run.DistanceKm >= Km * WholeDistanceShare && run.DistanceKm <= Km * TypedDistanceShare ? Whole(run.ElapsedTime.TotalSeconds, run.DistanceKm)
        : Stretch(run);

    /// <summary>For a distance without a kept result, such as 8 km with a warm-up: the faster stretch of the run that is as long as the trial.</summary>
    private double? Stretch(Activity run)
    {
        double? best = null;
        var (metres, seconds) = (0d, 0d);
        foreach (var block in run.PaceBlocks ?? [])
        {
            (metres, seconds) = block.Faster ? (metres + block.Metres, seconds + block.Seconds) : (0, 0);
            if (metres >= Km * 1000 * StretchFrom && metres <= Km * 1000 * StretchTo && (best is null || seconds * Km * 1000 / metres < best)) best = seconds * Km * 1000 / metres;
        }

        return best;
    }

    /// <summary>Only makes up the few metres a watch reads short; a longer run's time stays as it was.</summary>
    private double Whole(double seconds, double km) => km < Km ? seconds * Km / km : seconds;

    private bool Quicker(double seconds, double slowest) => seconds / Km is >= PrivateTrainingOutlook.MinimumSecondsPerKm and var pace && (slowest <= 0 || pace < slowest);
}

public enum TimeTrialReach { NotAssessed, WithinReach, Stretch, Beyond }

/// <summary>The runner's latest time trial, and what its speed says about the target they train for.</summary>
/// <param name="FasterPacesHeld">They reported pain, illness or cramps that day: the time counts, but no faster paces are suggested from it.</param>
public sealed record TimeTrialRead(DateOnly PlannedOn, DateOnly Date, double DistanceKm, int ElapsedSeconds, int? EstimatedRaceSeconds,
    TimeTrialReach Reach, bool FasterPacesHeld)
{
    /// <summary>A target this much quicker than the estimate is a stretch. Past it, it's beyond what the result shows.</summary>
    public const double StretchShare = 0.05;

    public static TimeTrialRead Of(TimeTrialRun trial, double raceKm, int goalSeconds, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(trial);
        var estimate = PrivateTrainingOutlook.AssessObservations(raceKm, goalSeconds, today, [trial.Result]).CentralSeconds;
        return new(trial.PlannedOn, trial.Result.Date, trial.Result.DistanceKm, trial.Result.ElapsedSeconds, estimate, ReachOf(goalSeconds, estimate), trial.Result.Hurt);
    }

    public static TimeTrialReach ReachOf(int goalSeconds, int? estimate) => estimate is not { } seconds || goalSeconds <= 0 ? TimeTrialReach.NotAssessed
        : goalSeconds >= seconds ? TimeTrialReach.WithinReach
        : goalSeconds >= seconds * (1 - StretchShare) ? TimeTrialReach.Stretch
        : TimeTrialReach.Beyond;
}

/// <summary>A planned time trial with its result.</summary>
public sealed record TimeTrialRun(DateOnly PlannedOn, PrivateOutlookObservation Result);
