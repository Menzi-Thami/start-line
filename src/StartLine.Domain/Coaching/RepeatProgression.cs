using System.Globalization;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <summary>One measured change to an existing repeat set, reviewed with the rest of the week.</summary>
public static class RepeatProgression
{
    public static SessionEdit? Suggest(WeeklyEvidence evidence, WeeklyAssessment assessment, PrivateSession session)
    {
        if (!WeeklySpeed.Eligible(session) || session.Date <= evidence.Today || evidence.ProtectedDates.Contains(session.Date)
            || session.Date < evidence.ForWeek || session.Date >= evidence.ForWeek.AddDays(7)
            || evidence.Race.Date.DayNumber - session.Date.DayNumber <= WeeklyProposalRules.TaperDays
            || assessment.Recovery.Status is RecoveryState.Stop or RecoveryState.Unknown
            || session.Steps is not [{ Kind: StepKind.WarmUp }, { Kind: StepKind.Repeat } block, { Kind: StepKind.CoolDown } cool]
            || block.Steps is not [{ Kind: StepKind.Run, Zone: PaceZone.Tempo or PaceZone.Interval, FastestSecondsPerKm: > 0, SlowestSecondsPerKm: > 0 } work,
            { Kind: StepKind.Recover, Zone: PaceZone.Easy or PaceZone.Recovery, DurationSeconds: >= 30 and <= 240 } rest])
            return null;

        // Never transfer a short interval result to a longer or faster workout. Missing traces are unknown.
        var history = evidence.Reviews.Where(r => r.WeekStart == evidence.ForWeek.AddDays(-7) || r.WeekStart == evidence.ForWeek.AddDays(-14))
            .OrderByDescending(r => r.WeekStart).Select(r => (Review: r, Outcome: r.Sessions
                .Where(s => s.Reps is { Found: >= 2 } reps && reps.Planned == block.Times && s.WorkMinutesPlanned > 0 && s.WorkMinutesAtPace != null
                    && evidence.Written.Any(p => p.Id == s.SessionId && !p.IsTimeTrial && p.Type == session.Type
                        && p.Steps.Any(b => b.Kind == StepKind.Repeat && b.Times == block.Times && b.Steps.Count == 2
                            && b.Steps.Zip(block.Steps).All(pair => pair.First.Kind == pair.Second.Kind && pair.First.Zone == pair.Second.Zone
                                && pair.First.DurationSeconds == pair.Second.DurationSeconds && pair.First.DistanceKm == pair.Second.DistanceKm
                                && pair.First.FastestSecondsPerKm == pair.Second.FastestSecondsPerKm && pair.First.SlowestSecondsPerKm == pair.Second.SlowestSecondsPerKm))))
                .OrderByDescending(s => s.Date).FirstOrDefault()))
            .DistinctBy(x => x.Review.WeekStart).ToList();
        if (history.Count == 0 || history[0].Review.WeekStart != evidence.ForWeek.AddDays(-7)
            || history[0].Outcome?.Reps is not { } latest) return null;

        static bool Miss(SessionOutcome? s) => s?.Reps is { } reps &&
            (reps.FadeSeconds > RepRead.RepeatableFade || s.WorkMinutesAtPace < PersonalCoach.WorkShareFailed * s.WorkMinutesPlanned);
        var count = block.Times;
        var seconds = rest.DurationSeconds!.Value;
        var recovery = seconds;
        string reason;
        if (Miss(history[0].Outcome))
        {
            if (count > 2 && (assessment.Recovery.Status == RecoveryState.Strained || history.Count == 2 && Miss(history[1].Outcome)))
                count--;
            // The extra jogs must not consume the whole removed repetition, even for short sets.
            var extra = 30;
            if (count < block.Times)
            {
                var workSeconds = work.DurationSeconds ?? work.Kilometres * (work.FastestSecondsPerKm!.Value + work.SlowestSecondsPerKm!.Value) / 2;
                var distanceBudget = (work.Kilometres + rest.Kilometres) * seconds / rest.Kilometres;
                var budget = Math.Min(workSeconds + seconds, distanceBudget);
                while (extra > 0 && extra * count >= budget) extra -= 15;
            }
            recovery = Math.Min(240, seconds + extra);
            if (count == block.Times && recovery == seconds) return null;
            reason = "Recent repetitions slowed or fell short of pace.";
        }
        else
        {
            if (history.Count != 2 || history.Any(x => x.Review.Verdict != PersonalVerdict.Progress
                || x.Outcome?.Reps is not { Repeatable: true, RecoverySeconds: { } actual } read
                || read.Found != count || actual > seconds + 10 || x.Outcome.WorkMinutesAtPace < PersonalCoach.WorkShareHeld * x.Outcome.WorkMinutesPlanned)
                || assessment.Speed.Status != SpeedStatus.Improving || WeeklyPlanner.Limits(evidence, assessment).NoIncrease
                || assessment.Endurance.RecentWeeklyKm is null || evidence.Race.Date < session.Date.AddDays(42)
                || PersonalCoach.FeedbackBlocksProgression(evidence.Plan, evidence.Feedback)) return null;

            if (count is >= 8 and < 30 && WeeklyOperations.WorkMinutes(session) / count <= 2)
                count++;
            else if (seconds >= 90 && latest.RecoverySeconds <= seconds - 15 && history.All(x => x.Outcome?.Reps?.RecoverySeconds <= seconds - 15))
                recovery -= 15;
            else return null;
            reason = "Two weeks of steady repetitions at the planned pace.";
        }

        var revised = block with { Times = count, Steps = [work, rest with { DurationSeconds = recovery, Effort = null }] };
        var delta = block.Kilometres - revised.Kilometres;
        if (delta < 0)
        {
            if (cool is not { DistanceKm: { } km, Zone: PaceZone.Easy } || km + delta < 1) return null;
            cool = cool with { DistanceKm = Math.Round(km + delta, 3), Effort = null };
        }
        var title = string.Create(CultureInfo.InvariantCulture, $"{count} reps with {recovery:0} seconds recovery");
        var after = session with
        {
            Steps = [session.Steps[0], revised, cool],
            Title = title,
            Notes = "Keep the work pace steady. Follow the revised recovery and cool-down steps."
        };
        if (after.DistanceKm > session.DistanceKm || (Miss(history[0].Outcome) && after.DistanceKm == session.DistanceKm
            && assessment.Recovery.Status == RecoveryState.Strained)) return null;
        return new SessionEdit(session.Id, session, after,
            string.Create(CultureInfo.InvariantCulture, $"{reason} {block.Times} to {count} reps, {seconds:0} to {recovery:0} seconds recovery. Work pace stays the same."));
    }
}
