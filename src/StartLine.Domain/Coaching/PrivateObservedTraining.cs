using StartLine.Domain.Activities;
using StartLine.Domain.Plans;

namespace StartLine.Domain.Coaching;

public sealed record PrivateRecordingCandidate(Guid ActivityId, DateOnly Date, double DistanceKm, int ElapsedSeconds,
    ActivitySource Source, DateTimeOffset? CachedUntil, bool RecordedOnGarmin, string? ViewUrl, bool Used, bool TrainingOnly, bool CanConfirm, bool HasFeedback, int? Effort, string Reason);
/// <param name="Complete">The week has ended.</param>
/// <param name="Known">Something says what was run that week. With nothing on record the distance is unknown, not zero.</param>
public sealed record PrivateTrainingWeek(DateOnly Start, double DistanceKm, int Runs, bool Complete, bool Known = true);
public sealed record PrivateTrainingSnapshot(DateOnly From, DateOnly Through, int Runs, int StravaRuns, int Uploads,
    double DistanceKm, double LongestRunKm, double TypicalWeeklyKm, int CompleteWeeks, int LongRuns,
    int QualityRuns, int RatedRuns, int HeartRateRuns, double? MedianEasyDriftPercent, string Advice,
    IReadOnlyList<string> Reasons, IReadOnlyList<PrivateTrainingWeek> Weeks,
    IReadOnlyList<PrivateRecordingCandidate> Recordings, DateTimeOffset? ExpiresAt)
{
    internal bool RepeatedMisses { get; init; }
    public string StravaStatus { get; init; } = "Unknown";
}
public sealed record PrivateObservedEvidence(PrivateTrainingSnapshot Training, IReadOnlyList<PrivateOutlookObservation> Results)
{
    /// <summary>The latest time trial from the plan, once it has been run.</summary>
    public TimeTrialRun? LatestTrial { get; init; }
}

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
        IReadOnlyList<PrivateRecordingFeedback> feedback, IReadOnlyList<PrivateSession> sessions,
        IReadOnlyList<SessionCheckIn>? previous = null, IReadOnlyList<PlannedTimeTrial>? trials = null)
    {
        var from = today.AddDays(-WindowDays);
        var runs = recordings.Where(a => a.LocalDate >= from && a.LocalDate <= today && Usable(a)
            && (a.Source != ActivitySource.Strava || a.CachedUntil > now)).DistinctBy(a => a.Id).ToList();
        // Historical entries inform volume and usual pace only. Keep workout matching on the current plan.
        var history = History(checkIns, previous ?? [], from, today);
        var recordedDays = runs.Select(a => a.LocalDate).ToHashSet();
        var reported = history.Where(c => ReportedKm(c) > 0 && !recordedDays.Contains(c.Date)).ToList();
        var samples = PaceSamples(history, recordedDays);
        var monday = Monday(today);
        var weeks = Enumerable.Range(0, 7).Select(offset => monday.AddDays(-7 * offset)).Where(start => start.AddDays(6) >= from)
            .Order().Select(start => new PrivateTrainingWeek(start,
                Math.Round(Enumerable.Range(0, 7).Sum(day => KmOn(start.AddDays(day), runs, history)), 2),
                runs.Count(a => a.LocalDate >= start && a.LocalDate <= start.AddDays(6)) + reported.Count(c => c.Date >= start && c.Date <= start.AddDays(6)), start >= from && start.AddDays(6) < today,
                IsKnown(start, runs, history, sessions))).ToList();
        // A week with nothing on record says nothing: counting it as 0 km would call a fit runner undertrained.
        var complete = weeks.Where(w => w.Complete && w.Known).ToList();
        var weekly = complete.Count == 0 ? 0 : Median(complete.Select(w => w.DistanceKm));
        var longest = runs.Select(a => a.DistanceKm)
            .Concat(history.Select(ReportedKm)).DefaultIfEmpty(0).Max();
        var longThreshold = Math.Clamp(raceKm * .4, 8, 16);
        var longRuns = runs.Count(a => a.DistanceKm >= longThreshold) + reported.Count(c => ReportedKm(c) >= longThreshold);
        var candidates = new List<PrivateRecordingCandidate>();
        var results = new List<PrivateOutlookObservation>();
        var quality = 0; var rated = 0; var comfortable = 0; var hard = 0; var pain = checkIns.Any(c => c.Date >= today.AddDays(-RecentDays) && c.Date <= today && c.Pain != PainLevel.None);
        var performance = new List<(DateOnly Date, bool Slow)>();
        var drifts = new List<double>();
        var signals = new List<string>();
        var trialRuns = new Dictionary<Guid, (PlannedTimeTrial Trial, int Seconds)>();
        var trialResults = new List<TimeTrialRun>();
        IReadOnlyList<SessionCheckIn> Said(PlannedTimeTrial trial) => trial.CheckIns.Count == 0 ? checkIns : [.. checkIns, .. trial.CheckIns];
        bool Hurt(PlannedTimeTrial trial, DateOnly day) => Said(trial).Any(c => c.Date == day && (c.Pain != PainLevel.None || c.Ill || c.Cramps));
        PrivateOutlookObservation TrialResult(Guid id, DateOnly day, PlannedTimeTrial trial, int seconds) =>
            new(id, day, trial.Km, seconds, null, PrivateBenchmarkKind.Benchmark) { Trial = true, Hurt = Hurt(trial, day) };
        foreach (var trial in (trials ?? []).Where(t => PrivateTrainingOutlook.CanProject(t.Km, raceKm)))
        {
            if (trial.Find(runs, Said(trial)) is { } found) trialRuns.TryAdd(found.Run.Id, (trial, found.Seconds));
            else if (trial.Date >= from && trial.Date <= today && !runs.Any(a => a.LocalDate == trial.Date) && trial.Typed(Said(trial)) is { } typed)
                trialResults.Add(new(trial.PlannedOn, TrialResult(Guid.Empty, trial.Date, trial, typed)));
        }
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
            // A time trial is a measurement: a slow one is a result, not a missed pace.
            if (run.LocalDate >= today.AddDays(-21) && !trialRuns.ContainsKey(run.Id) && work.Count > 0 && work.Count == allWork.Count
                && assessment.Completion == SessionCompletion.PlannedVolumeRecorded
                && assessment.Execution is SessionExecution.SlowerThanGuide or SessionExecution.WithinGuide or SessionExecution.FasterThanGuide
                && !checkIns.Any(c => c.Date == run.LocalDate && (c.Pain != PainLevel.None || c.Ill || c.Cramps))
                && entry is not { Status: not CheckInStatus.Done })
                performance.Add((run.LocalDate, assessment.Execution == SessionExecution.SlowerThanGuide));
            if (run.LocalDate >= today.AddDays(-RecentDays) && entry != null)
            {
                var target = sessions.FirstOrDefault(s => s.Date == entry.Date && s.Type == entry.SessionType)?.TargetRpe
                    ?? ExpectedEffort.For(entry.SessionType)?.High;
                if (entry.Pain != PainLevel.None) pain = true;
                if (entry.Effort is { } effort && target is { } expected)
                {
                    if (effort >= expected + 2 && !trialRuns.ContainsKey(run.Id))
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

            var ultra = PrivateTrainingOutlook.ComparableUltra(run.DistanceKm, raceKm);
            if (run.DistanceKm < PrivateTrainingOutlook.MinimumResultKm || (run.DistanceKm > PrivateTrainingOutlook.MaximumRaceKm && !ultra)) continue;
            var own = feedback.SingleOrDefault(f => f.ActivityId == run.Id);
            var problem = BenchmarkProblem(run);
            if (!ultra && problem == null && (!double.IsFinite(raceKm) || raceKm < PrivateTrainingOutlook.MinimumRaceKm || raceKm > PrivateTrainingOutlook.MaximumRaceKm
                || Math.Max(raceKm / run.DistanceKm, run.DistanceKm / raceKm) > PrivateTrainingOutlook.MaximumDistanceRatio))
                problem = "This effort is too far from the supported race distance for a speed projection. It still informs training coverage.";
            var saidNo = own is { HardEffort: false } || entry is { Status: not CheckInStatus.Done };
            if (!saidNo && trialRuns.TryGetValue(run.Id, out var timed)
                && !timed.Trial.Feedback.Any(f => f.ActivityId == run.Id && !f.HardEffort)
                && !timed.Trial.CheckIns.Any(c => c.Date == run.LocalDate && !c.IsAdditional && c.Status != CheckInStatus.Done))
            {
                trialResults.Add(new(timed.Trial.PlannedOn, TrialResult(run.Id, run.LocalDate, timed.Trial, timed.Seconds)));
                candidates.Add(new(run.Id, run.LocalDate, Math.Round(run.DistanceKm, 2), (int)Math.Round(run.ElapsedTime.TotalSeconds),
                    run.Source, run.CachedUntil, run.RecordedOnGarmin, run.Source == ActivitySource.Strava ? "https://www.strava.com/activities/" + run.ExternalId : null,
                    true, false, true, own != null, own?.Effort ?? entry?.Effort,
                    FormattableString.Invariant($"Counted as your planned {timed.Trial.Km:0.##} km time trial, on its time alone. You can mark it as training only.")));
                continue;
            }
            var trainingOnly = saidNo
                || entry?.Effort is < PrivateTrainingOutlook.MinimumHardEffort;
            if (ultra && run.Kind == ActivityKind.TreadmillRun) problem = "Treadmill distances cannot establish an ultra result.";
            var use = problem == null && !trainingOnly && (own?.HardEffort == true || run.ProviderRace || entry?.Effort == 10);
            // What the recording shows on its own. The runner's word still wins: a run they called easy, unfinished or
            // painful is never evidence.
            var detected = use || trainingOnly || entry is { Pain: not PainLevel.None } ? null : RunDetection.Of(run, runs, samples).Effort;
            if (detected is not null && !PrivateTrainingOutlook.CanProject(detected.DistanceMetres / 1000, raceKm)) detected = null;
            var effortRating = own?.Effort ?? entry?.Effort;
            var reason = detected is not null
                ? FormattableString.Invariant($"Counted automatically: {detected.DistanceMetres / 1000:0.#} km without a break, hard for you and close to your best recent running. You can mark it as training only.")
                : problem ?? (trainingOnly ? "Training only; excluded from race-time evidence."
                : own?.HardEffort == true ? "You confirmed this whole recording as a hard elapsed-time effort."
                : run.ProviderRace ? "Marked as a race in Strava; uses elapsed time, without inventing an effort rating."
                : entry?.Effort == 10 ? "You rated this continuous recording all out; its elapsed time is used automatically."
                : "Effort is unknown. Confirm only if this whole recording was a hard continuous effort, excluding warm-up and cool-down.");
            candidates.Add(new(run.Id, run.LocalDate, Math.Round(run.DistanceKm, 2), (int)Math.Round(run.ElapsedTime.TotalSeconds),
                run.Source, run.CachedUntil, run.RecordedOnGarmin, run.Source == ActivitySource.Strava ? "https://www.strava.com/activities/" + run.ExternalId : null, use || detected is not null, trainingOnly, problem == null && entry is not { Status: not CheckInStatus.Done } && entry?.Effort is not < 8, own != null, effortRating, reason));
            if (use) results.Add(new(run.Id, run.LocalDate, run.DistanceKm, (int)Math.Round(run.ElapsedTime.TotalSeconds),
                own?.Effort ?? entry?.Effort, run.ProviderRace ? PrivateBenchmarkKind.Race : PrivateBenchmarkKind.Benchmark, run.ProviderRace));
            else if (detected is not null) results.Add(new(run.Id, run.LocalDate, detected.DistanceMetres / 1000,
                (int)Math.Round(detected.Elapsed.TotalSeconds), null, PrivateBenchmarkKind.Benchmark, Detected: true));
        }
        results.AddRange(trialResults.Select(t => t.Result));
        var advice = pain || hard >= 2 ? "ReviewRecovery" : hard > 0 ? "HoldIntensity"
            : comfortable >= ComfortableSessions ? "ReviewProgression" : "KeepSteady";
        var reasons = new List<string>
        {
            FormattableString.Invariant($"Reviewed {runs.Count} available recordings across the last {WindowDays} days. Longest run {longest:0.#} km; typical week {weekly:0.#} km, from {complete.Count} full weeks with runs on record. Weeks with nothing on record are left out, not counted as zero."),
            "Easy and long runs inform training consistency and endurance, not an all-out race pace. Missing recordings are not missed workouts.",
            "Advice is read-only. Your plan, paces and sessions stay as written until you accept a change."
        };
        if (reported.Count > 0)
            reasons.Add(FormattableString.Invariant($"{reported.Count} runs use distances you entered on days without a recording. Your saved entries and direct uploads stay available if sync stops."));
        reasons.AddRange(signals);
        reasons.Add(advice switch
        {
            "ReviewRecovery" => "Your recent pain or repeated high effort reports support reviewing recovery before adding intensity.",
            "HoldIntensity" => "A recent session felt substantially harder than its target. Hold intensity even when pace was met.",
            "ReviewProgression" => "At least two recent pace-assessed quality sessions were within guide and felt easier than their targets. A small progression is worth reviewing, rather than applying automatically.",
            _ => "Keep the current training steady while collecting reliable pace and effort evidence."
        });
        if (runs.Any(a => a.ElevationGainMetres / a.DistanceKm > 10)) reasons.Add("Hilly recordings are present. Course and conditions can change pace; no flat-course or heat adjustment has been invented.");
        var recent = performance.GroupBy(p => p.Date).OrderByDescending(g => g.Key).Take(3).Select(g => g.All(p => p.Slow)).ToList();
        var expires = runs.Where(a => a.Source == ActivitySource.Strava).Select(a => a.CachedUntil).Where(t => t != null).Min();
        return new(new(from, today, runs.Count + reported.Count, runs.Count(a => a.Source == ActivitySource.Strava), runs.Count(a => a.Source == ActivitySource.Upload),
            Math.Round(weeks.Sum(w => w.DistanceKm), 2), Math.Round(longest, 2), Math.Round(weekly, 2), complete.Count, longRuns, quality,
            rated, runs.Count(a => a.AverageHeartRate != null), drifts.Count == 0 ? null : Math.Round(Median(drifts), 1), advice, reasons, weeks,
            candidates.OrderByDescending(c => c.Used).ThenBy(c => c.TrainingOnly).ThenBy(c => c.ElapsedSeconds / c.DistanceKm).ThenByDescending(c => c.Date).ToList(), expires)
        {
            RepeatedMisses = !pain && recent.FirstOrDefault() && recent.Count(slow => slow) >= 2
        }, results)
        { LatestTrial = trialResults.OrderByDescending(t => t.Result.Date).FirstOrDefault() };
    }

    public static string? BenchmarkProblem(Activity run)
    {
        if (!Usable(run) || run.DistanceKm < PrivateTrainingOutlook.MinimumResultKm || run.DistanceKm > PrivateTrainingOutlook.MaximumUltraKm * (1 + PrivateTrainingOutlook.UltraTolerance))
            return "Recording is outside the supported measured race-result bounds.";
        var elapsed = run.ElapsedTime.TotalSeconds;
        var pause = Math.Max(0, elapsed - run.MovingTime.TotalSeconds);
        // Declared ultras include aid stops in the result. Scale the allowance with elapsed time.
        var declaredUltra = run.ProviderRace && run.DistanceKm > PrivateTrainingOutlook.MaximumRaceKm;
        if ((!declaredUltra && pause > MaximumPauseSeconds) || pause / elapsed > MaximumPauseShare)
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
        if (outlook.Status != "Estimate") return outlook with { Reasons = reasons };
        var thin = training.CompleteWeeks < RequiredCompleteWeeks || training.TypicalWeeklyKm < raceKm * MinimumWeeklyRaceShare
            || training.LongestRunKm < raceKm * .5;
        if (thin)
        {
            reasons.Add(training.CompleteWeeks < RequiredCompleteWeeks
                ? "There are too few weeks on record to judge endurance, so the slower end is widened. That is a gap in the records, not a judgement on your training."
                : "The available training does not establish race-distance durability. This is a low-confidence speed projection; the slower end is widened rather than assuming endurance from a short fast result.");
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
        return outlook with
        {
            Reasons = reasons,
            ReviewSlowerGoal = training.RepeatedMisses && !outlook.ProjectionOnly && outlook.LowerSeconds > outlook.GoalSeconds
        };
    }

    /// <summary>What was run on a day: the recordings, or what the runner typed in when that's more. Never both added up.</summary>
    private static double KmOn(DateOnly day, List<Activity> runs, IReadOnlyList<SessionCheckIn> checkIns) =>
        Math.Max(runs.Where(a => a.LocalDate == day).Sum(a => a.DistanceKm), checkIns.Where(c => c.Date == day).Sum(ReportedKm));

    public static IReadOnlyList<SessionCheckIn> History(IEnumerable<SessionCheckIn> current, IEnumerable<SessionCheckIn> previous, DateOnly from, DateOnly today)
    {
        var entries = current.Where(c => c.Date >= from && c.Date <= today).ToList();
        var answered = entries.Select(c => c.Date).ToHashSet();
        // A replaced plan may contain the same workout. Use one plan per date, preserving its additional runs.
        entries.AddRange(previous.Where(c => c.Date >= from && c.Date <= today && !answered.Contains(c.Date) && ReportedKm(c) > 0)
            .GroupBy(c => c.Date).SelectMany(day => day.GroupBy(c => c.SavedPlanId)
                .OrderByDescending(group => group.Max(c => c.UpdatedAt)).ThenBy(group => group.Key).First()));
        return entries;
    }

    public static IReadOnlyList<(double Km, double Pace)> PaceSamples(IEnumerable<SessionCheckIn> history, IReadOnlySet<DateOnly> recordedDays) =>
        [.. history.Where(c => c.Status == CheckInStatus.Done && c.Pain == PainLevel.None && !c.Ill && !c.Cramps
                && !recordedDays.Contains(c.Date) && ReportedKm(c) >= 1 && c.Duration is not null
                && (c.ActualSessionType ?? c.SessionType) is SessionType.Easy or SessionType.LongRun or SessionType.MediumLongRun)
            .GroupBy(c => c.Date).Where(day => day.Count() == 1).Select(day => day.First())
            .Select(c => (Km: ReportedKm(c), Pace: c.Duration!.Value.TotalSeconds / ReportedKm(c)))
            .Where(s => s.Pace is >= PrivateTrainingOutlook.MinimumSecondsPerKm and <= PrivateTrainingOutlook.MaximumSecondsPerKm)];

    private static double ReportedKm(SessionCheckIn entry) =>
        entry.ActivityId == null && !entry.DistanceUnreported && entry.Status != CheckInStatus.Skipped && entry.DistanceKm is { } km && double.IsFinite(km) ? km : 0;

    /// <summary>A run, a typed distance, or a week the runner said they skipped entirely.</summary>
    private static bool IsKnown(DateOnly start, List<Activity> runs, IReadOnlyList<SessionCheckIn> checkIns, IReadOnlyList<PrivateSession> sessions)
    {
        var end = start.AddDays(6);
        var answers = checkIns.Where(c => c.Date >= start && c.Date <= end).ToList();
        var planned = sessions.Where(s => s.Date >= start && s.Date <= end && s.Type != SessionType.Strength).ToList();
        return runs.Any(a => a.LocalDate >= start && a.LocalDate <= end) || answers.Any(c => ReportedKm(c) > 0)
            || planned.Count > 0 && planned.All(s => answers.Any(c => c.Date == s.Date && c.SessionType == s.Type && c.Status == CheckInStatus.Skipped));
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
