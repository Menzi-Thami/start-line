using StartLine.Domain.Activities;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

public sealed record PrivateRecordingCandidate(Guid ActivityId, DateOnly Date, double DistanceKm, int ElapsedSeconds,
    ActivitySource Source, DateTimeOffset? CachedUntil, bool RecordedOnGarmin, string? ViewUrl, bool Used, bool TrainingOnly, bool CanConfirm, bool HasFeedback, int? Effort, string Reason);
public sealed record PrivateTrainingWeek(DateOnly Start, double DistanceKm, int Runs, bool Complete);
public sealed record TrainingPaceReference(DateOnly Date, double DistanceKm, int ElapsedSeconds, int EquivalentSeconds);
public sealed record PrivateTrainingSnapshot(DateOnly From, DateOnly Through, int Runs, int StravaRuns, int Uploads,
    double DistanceKm, double LongestRunKm, double TypicalWeeklyKm, int CompleteWeeks, int LongRuns,
    int QualityRuns, int RatedRuns, int HeartRateRuns, double? MedianEasyDriftPercent, string Advice,
    IReadOnlyList<string> Reasons, IReadOnlyList<PrivateTrainingWeek> Weeks,
    IReadOnlyList<PrivateRecordingCandidate> Recordings, DateTimeOffset? ExpiresAt)
{
    public TrainingPaceReference? PaceReference { get; init; }
    public string StravaStatus { get; init; } = "Unknown";
}
public sealed record PrivateObservedEvidence(PrivateTrainingSnapshot Training, IReadOnlyList<PrivateOutlookObservation> Results);

/// <summary>Owner-only, computed on read. No provider measurements or conclusions are written to saved history.</summary>
public static class PrivateObservedTraining
{
    public const int WindowDays = 42;
    public const int RecentDays = 14;
    public const int MaximumPauseSeconds = 120;
    public const double MaximumPauseShare = .05;
    public const int ComfortableSessions = 2;
    public const int RequiredCompleteWeeks = 3;
    public const double MinimumWeeklyRaceShare = .8;

    public static PrivateObservedEvidence Assess(double raceKm, DateOnly today, DateTimeOffset now,
        IReadOnlyList<Activity> recordings, IReadOnlyList<SessionCheckIn> checkIns,
        IReadOnlyList<PrivateRecordingFeedback> feedback, IReadOnlyList<PrivateSession> sessions)
    {
        var from = today.AddDays(-WindowDays);
        var runs = recordings.Where(a => a.LocalDate >= from && a.LocalDate <= today && Usable(a)
            && (a.Source != ActivitySource.Strava || a.CachedUntil > now)).DistinctBy(a => a.Id).ToList();
        var monday = Monday(today);
        var weeks = Enumerable.Range(0, 7).Select(offset => monday.AddDays(-7 * offset)).Where(start => start.AddDays(6) >= from)
            .Order().Select(start => new PrivateTrainingWeek(start,
                Math.Round(runs.Where(a => a.LocalDate >= start && a.LocalDate <= start.AddDays(6)).Sum(a => a.DistanceKm), 2),
                runs.Count(a => a.LocalDate >= start && a.LocalDate <= start.AddDays(6)), start >= from && start.AddDays(6) < today)).ToList();
        var complete = weeks.Where(w => w.Complete).ToList();
        var weekly = complete.Count == 0 ? 0 : Median(complete.Select(w => w.DistanceKm));
        var longest = runs.Count == 0 ? 0 : runs.Max(a => a.DistanceKm);
        var longThreshold = Math.Clamp(raceKm * .4, 8, 16);
        var longRuns = runs.Count(a => a.DistanceKm >= longThreshold);
        var candidates = new List<PrivateRecordingCandidate>();
        var results = new List<PrivateOutlookObservation>();
        var quality = 0; var rated = 0; var comfortable = 0; var hard = 0; var pain = checkIns.Any(c => c.Date >= today.AddDays(-RecentDays) && c.Date <= today && c.Pain != PainLevel.None);
        TrainingPaceReference? best = null;
        var drifts = new List<double>();
        var signals = new List<string>();
        foreach (var run in runs)
        {
            var explicitEntries = checkIns.Where(c => c.ActivityId == run.Id).ToList();
            var sameDay = checkIns.Where(c => !c.IsAdditional && c.ActivityId == null && c.Date == run.LocalDate
                && (run.PlannedSession == null || c.SessionType == run.PlannedSession.SessionType)).ToList();
            // A date alone is ambiguous when several runs/answers exist. Never move a rating between recordings.
            var entry = explicitEntries.Count == 1 ? explicitEntries[0]
                : explicitEntries.Count == 0 && runs.Count(a => a.LocalDate == run.LocalDate) == 1 && sameDay.Count == 1 ? sameDay[0] : null;
            if (entry?.Effort != null) rated++;
            var assessment = SessionAssessment.Assess(run);
            var allWork = assessment.Stages.Where(s => s.Purpose == StagePurpose.Work).ToList();
            var work = allWork.Where(s => s.Limit == StageLimit.None).ToList();
            if (work.Count > 0) quality++;
            if (run.LocalDate >= today.AddDays(-RecentDays) && entry != null)
            {
                var target = sessions.FirstOrDefault(s => s.Date == entry.Date && s.Type == entry.SessionType)?.TargetRpe
                    ?? ExpectedEffort.For(entry.SessionType)?.High;
                if (entry.Pain != PainLevel.None) pain = true;
                if (entry.Effort is { } effort && target is { } expected)
                {
                    if (effort >= expected + 2)
                    {
                        hard++;
                        signals.Add(FormattableString.Invariant($"{run.LocalDate:dd MMM}: your effort was {effort}/10 against a target of {expected}/10; meeting pace does not override that report."));
                    }
                    if (entry.Status == CheckInStatus.Done && effort <= expected - 1 && work.Count > 0
                        && assessment.Completion == SessionCompletion.PlannedVolumeRecorded
                        && allWork.All(s => s.Limit == StageLimit.None && s.Observation == StageObservation.WithinGuide))
                    {
                        comfortable++;
                        signals.Add(FormattableString.Invariant($"{run.LocalDate:dd MMM}: the prescribed volume and every assessed work part were recorded within guide, at your effort {effort}/10 against target {expected}/10."));
                    }
                }
            }
            if (run.PlannedSession?.SessionType is SessionType.Easy or SessionType.LongRun or SessionType.Recovery
                && run.HeartRateDriftPercent is { } drift && double.IsFinite(drift)) drifts.Add(drift);

            // Separate from benchmark eligibility. Never infer effort or change prescribed paces.
            if (entry is not { Status: not CheckInStatus.Done } && entry is not { Pain: not PainLevel.None }
                && !feedback.Any(f => f.ActivityId == run.Id && !f.HardEffort))
            {
                var reference = Reference(run, raceKm);
                if (reference != null && (best == null || reference.EquivalentSeconds < best.EquivalentSeconds
                    || (reference.EquivalentSeconds == best.EquivalentSeconds && reference.Date > best.Date)))
                    best = reference;
            }

            if (run.DistanceKm < PrivateTrainingOutlook.MinimumResultKm || run.DistanceKm > PrivateTrainingOutlook.MaximumRaceKm) continue;
            var own = feedback.SingleOrDefault(f => f.ActivityId == run.Id);
            var problem = BenchmarkProblem(run);
            if (problem == null && (!double.IsFinite(raceKm) || raceKm < PrivateTrainingOutlook.MinimumRaceKm || raceKm > PrivateTrainingOutlook.MaximumRaceKm
                || Math.Max(raceKm / run.DistanceKm, run.DistanceKm / raceKm) > PrivateTrainingOutlook.MaximumDistanceRatio))
                problem = "This effort is too far from the supported race distance for a speed projection. It still informs training coverage.";
            var trainingOnly = own is { HardEffort: false } || entry is { Status: not CheckInStatus.Done }
                || entry?.Effort is < PrivateTrainingOutlook.MinimumHardEffort;
            var use = problem == null && !trainingOnly && (own?.HardEffort == true || run.ProviderRace || entry?.Effort == 10);
            var effortRating = own?.Effort ?? entry?.Effort;
            var reason = problem ?? (trainingOnly ? "Training only; excluded from race-time evidence."
                : own?.HardEffort == true ? "You confirmed this whole recording as a hard elapsed-time effort."
                : run.ProviderRace ? "Marked as a race in Strava; uses elapsed time, without inventing an effort rating."
                : entry?.Effort == 10 ? "You rated this continuous recording all out; its elapsed time is used automatically."
                : "Effort is unknown. Confirm only if this whole recording was a hard continuous effort, excluding warm-up and cool-down.");
            candidates.Add(new(run.Id, run.LocalDate, Math.Round(run.DistanceKm, 2), (int)Math.Round(run.ElapsedTime.TotalSeconds),
                run.Source, run.CachedUntil, run.RecordedOnGarmin, run.Source == ActivitySource.Strava ? "https://www.strava.com/activities/" + run.ExternalId : null, use, trainingOnly, problem == null && entry is not { Status: not CheckInStatus.Done } && entry?.Effort is not < 8, own != null, effortRating, reason));
            if (use) results.Add(new(run.Id, run.LocalDate, run.DistanceKm, (int)Math.Round(run.ElapsedTime.TotalSeconds),
                own?.Effort ?? entry?.Effort, run.ProviderRace ? PrivateBenchmarkKind.Race : PrivateBenchmarkKind.Benchmark, run.ProviderRace));
        }
        var advice = pain || hard >= 2 ? "ReviewRecovery" : hard > 0 ? "HoldIntensity"
            : comfortable >= ComfortableSessions ? "ReviewProgression" : "KeepSteady";
        var reasons = new List<string>
        {
            FormattableString.Invariant($"Reviewed {runs.Count} available recordings across the last {WindowDays} days. Longest run {longest:0.#} km; typical complete-week distance {weekly:0.#} km."),
            "Easy and long runs inform training consistency and endurance, not an all-out race pace. Missing recordings are not missed workouts.",
            "Advice is read-only. Your plan, paces and sessions stay as written until you accept a change."
        };
        reasons.AddRange(signals);
        reasons.Add(advice switch
        {
            "ReviewRecovery" => "Your recent pain or repeated high effort reports support reviewing recovery before adding intensity.",
            "HoldIntensity" => "A recent session felt substantially harder than its target. Hold intensity even when pace was met.",
            "ReviewProgression" => "At least two recent pace-assessed quality sessions were within guide and felt easier than their targets. A small progression is worth reviewing, rather than applying automatically.",
            _ => "Keep the current training steady while collecting reliable pace and effort evidence."
        });
        if (runs.Any(a => a.ElevationGainMetres / a.DistanceKm > 10)) reasons.Add("Hilly recordings are present. Course and conditions can change pace; no flat-course or heat adjustment has been invented.");
        var expires = runs.Where(a => a.Source == ActivitySource.Strava).Select(a => a.CachedUntil).Where(t => t != null).Min();
        return new(new(from, today, runs.Count, runs.Count(a => a.Source == ActivitySource.Strava), runs.Count(a => a.Source == ActivitySource.Upload),
            Math.Round(runs.Sum(a => a.DistanceKm), 2), Math.Round(longest, 2), Math.Round(weekly, 2), complete.Count, longRuns, quality,
            rated, runs.Count(a => a.AverageHeartRate != null), drifts.Count == 0 ? null : Math.Round(Median(drifts), 1), advice, reasons, weeks,
            candidates.OrderByDescending(c => c.Used).ThenBy(c => c.TrainingOnly).ThenBy(c => c.ElapsedSeconds / c.DistanceKm).ThenByDescending(c => c.Date).ToList(), expires)
        { PaceReference = best }, results);
    }

    private static TrainingPaceReference? Reference(Activity run, double raceKm)
    {
        if (!double.IsFinite(raceKm) || raceKm is < 5 or > 42.195 || run.DistanceKm < 5) return null;
        var pause = run.ElapsedTime.TotalSeconds - run.MovingTime.TotalSeconds;
        if (pause > MaximumPauseSeconds || pause > MaximumPauseShare * run.ElapsedTime.TotalSeconds
            || run.Splits.Any(s => s.DistanceMetres >= 500 && s.MovingTime.TotalSeconds * 1000 / s.DistanceMetres < PrivateTrainingOutlook.MinimumSecondsPerKm))
            return null;

        TrainingPaceReference? best = null;
        foreach (var effort in run.BestEfforts.Append(new BestEffort(run.DistanceKm * 1000, run.ElapsedTime)))
        {
            var km = effort.DistanceMetres / 1000;
            if (!double.IsFinite(km) || km < 5 || km > Math.Min(run.DistanceKm + .001, raceKm)
                || raceKm / km > PrivateTrainingOutlook.MaximumDistanceRatio
                || effort.Elapsed > run.ElapsedTime || effort.PaceSecondsPerKm is < PrivateTrainingOutlook.MinimumSecondsPerKm or > PrivateTrainingOutlook.MaximumSecondsPerKm)
                continue;
            var seconds = RaceTimePredictor.Predict(Distance.FromKilometres(km), effort.Elapsed, Distance.FromKilometres(raceKm)).TotalSeconds;
            if (!double.IsFinite(seconds) || seconds is < 1 or > PrivateTrainingOutlook.MaximumForecastSeconds) continue;
            if (best == null || Math.Round(seconds) < best.EquivalentSeconds)
                best = new(run.LocalDate, km, (int)Math.Round(effort.Elapsed.TotalSeconds), (int)Math.Round(seconds));
        }
        return best;
    }

    public static string? BenchmarkProblem(Activity run)
    {
        if (!Usable(run) || run.DistanceKm < PrivateTrainingOutlook.MinimumResultKm || run.DistanceKm > PrivateTrainingOutlook.MaximumRaceKm)
            return "Recording is outside the supported measured race-result bounds.";
        var elapsed = run.ElapsedTime.TotalSeconds;
        var pause = Math.Max(0, elapsed - run.MovingTime.TotalSeconds);
        if (pause > MaximumPauseSeconds || pause / elapsed > MaximumPauseShare)
            return "Substantial pauses make this unsuitable as a continuous race-time benchmark. It still contributes to training coverage.";
        if (run.PlannedSession is { } p && (p.Shape != WorkShape.Steady || p.SessionType is SessionType.Intervals or SessionType.CruiseIntervals
            or SessionType.Tempo or SessionType.Fartlek or SessionType.Hills or SessionType.EasyWithStrides or SessionType.LongRunFastFinish or SessionType.LongRunRacePace))
            return "Mixed workout or repeated efforts: do not use the whole run, recovery periods or one fast repetition as a race result.";
        if (run.Splits.Any(s => s.DistanceMetres >= 500 && s.MovingTime.TotalSeconds * 1000 / s.DistanceMetres < PrivateTrainingOutlook.MinimumSecondsPerKm))
            return "An implausibly fast split needs review before this recording can establish race fitness.";
        return null;
    }

    public static PrivateTrainingOutlook WithContext(PrivateTrainingOutlook outlook, PrivateTrainingSnapshot training, double raceKm)
    {
        var reasons = outlook.Reasons.Concat(training.Reasons).ToList();
        if (training.StravaRuns > 0) reasons.Add("Strava-derived evidence is calculated from available recordings on each read. It disappears when the source expires or is disconnected and is never copied into manual benchmarks or sent to external MCP clients.");
        if (outlook.Status != "Estimate") return outlook with { Reasons = reasons };
        var thin = training.CompleteWeeks < RequiredCompleteWeeks || training.TypicalWeeklyKm < raceKm * MinimumWeeklyRaceShare
            || training.LongestRunKm < raceKm * .5;
        if (thin)
        {
            reasons.Add("The available training does not establish race-distance durability. This is a low-confidence speed projection; the slower end is widened rather than assuming endurance from a short fast result.");
            var upper = (int)Math.Ceiling(outlook.UpperSeconds!.Value * 1.1);
            return outlook with
            {
                Confidence = "Low",
                UpperSeconds = upper,
                GoalVerdict = GoalVerdict.NotAssessed,
                ProjectionOnly = true,
                Reasons = reasons
            };

        }
        return outlook with { Reasons = reasons };
    }

    private static bool Usable(Activity a) => a.Kind != ActivityKind.Other && double.IsFinite(a.DistanceKm) && a.DistanceKm >= .2
        && a.ElapsedTime > TimeSpan.Zero && a.MovingTime > TimeSpan.Zero && a.ElapsedTime.TotalSeconds + 1 >= a.MovingTime.TotalSeconds
        && a.ElapsedTime.TotalSeconds / a.DistanceKm is >= PrivateTrainingOutlook.MinimumSecondsPerKm and <= PrivateTrainingOutlook.MaximumSecondsPerKm;
    private static DateOnly Monday(DateOnly day) => day.AddDays(-((int)day.DayOfWeek + 6) % 7);
    private static double Median(IEnumerable<double> source)
    {
        var values = source.Order().ToArray(); var middle = values.Length / 2;
        return values.Length % 2 == 0 ? (values[middle - 1] + values[middle]) / 2 : values[middle];
    }
}
