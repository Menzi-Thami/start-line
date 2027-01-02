using System.Globalization;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <summary>
/// One change to next week's own session of the kind that is holding the runner back. It only ever makes that session more
/// doable: more rest, then a slower target, or a slower start to an easy long run. The distance stays the same and nothing
/// gets harder, so it can go with a week that is otherwise held.
/// </summary>
public static class LimiterWorkouts
{
    /// <summary>A long run shorter than this has no late stretch to save anything for.</summary>
    public const double PatientFromKm = 14;
    private const double PatientShare = 1.0 / 3;

    // Kept under what the long-run read calls a pick-up, so the run is still judged as a steady easy one.
    private const double MostHoldBack = 18;

    public static SessionEdit? Suggest(WeeklyEvidence evidence, WeeklyAssessment assessment, IEnumerable<PrivateSession> week)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        ArgumentNullException.ThrowIfNull(week);
        // Two different problems in the same weeks are a reason to hold, not to start changing workouts.
        return PrivateWeekFocus.Limiter(evidence, assessment) switch
        {
            TrainingLimiter.Threshold => Easier(evidence, week.FirstOrDefault(s => WeeklySpeed.Eligible(s) && PrivateWeekFocus.IsThreshold(s.Type)), "Tempo"),
            TrainingLimiter.Speed => Easier(evidence, week.FirstOrDefault(s => WeeklySpeed.Eligible(s) && s.Type == SessionType.Intervals), "Interval"),
            TrainingLimiter.Endurance => week.FirstOrDefault(s => s.Type == SessionType.LongRun) is { } longRun && PatientStart(longRun) is { } patient
                ? new SessionEdit(longRun.Id, longRun, patient, "Recent long runs faded late. Start this one slower to hold the last third. Same distance, all easy.") : null,
            _ => null,
        };
    }

    private static SessionEdit? Easier(WeeklyEvidence evidence, PrivateSession? session, string kind)
    {
        if (session is null) return null;
        foreach (var (workout, how) in new[] { (SpeedWorkout.LongerRecovery, "30 seconds more between reps, at the same pace"), (SpeedWorkout.Slower, "3 s/km slower, so the work holds to the end") })
        {
            try
            {
                var after = WeeklySpeed.Build(session, evidence.Plan.Paces, workout);
                if (!WeeklySpeed.IsEasier(session, after)) continue;
                return new SessionEdit(session.Id, session, after, string.Create(CultureInfo.InvariantCulture, $"{kind} pace fell short in two recent weeks: {how}."));
            }
            catch (DomainException)
            {
                // No timed rests to lengthen, or no cool-down to give: try the next.
            }
        }

        return null;
    }

    /// <summary>The same easy long run with its first third in the slower half of its own pace range. Null unless it is one plain easy step.</summary>
    public static PrivateSession? PatientStart(PrivateSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session is not { Type: SessionType.LongRun, Steps: [{ Kind: StepKind.Run, Zone: PaceZone.LongRun or PaceZone.Easy, DistanceKm: >= PatientFromKm, FastestSecondsPerKm: { } fast, SlowestSecondsPerKm: { } slow } run] }
            || slow - fast < 10)
            return null;
        var start = Math.Round(run.DistanceKm!.Value * PatientShare);
        return session with
        {
            Title = "Long run with a patient start",
            Steps =
            [
                run with { DistanceKm = start, FastestSecondsPerKm = Math.Round(fast + Math.Min(MostHoldBack, (slow - fast) / 2)), Effort = "easy, hold back" },
                run with { DistanceKm = Math.Round(run.DistanceKm.Value - start, 3), Effort = "easy, same effort to the end" },
            ],
        };
    }
}
