using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <summary>
/// Which of the five long-run formats a week gets, from how long runs have been going. The distance never changes here,
/// and a week the plan wrote as easy stays easy unless the whole week has earned one step up (<see cref="WeeklyReview"/>).
/// </summary>
public static class LongRunChoice
{
    /// <summary>The dress rehearsal goes about three weeks out: late enough to be specific, early enough to recover from.</summary>
    public const int RehearsalFromDays = 14;
    public const int RehearsalToDays = 27;

    /// <summary>Shorter than this, a long run has no room for the format.</summary>
    public const double MinProgressionKm = 10;
    public const double MinBlocksKm = 14;
    public const double MinRehearsalKm = 14;

    public static SessionType TypeOf(LongRunFormat format) => format switch
    {
        LongRunFormat.Easy => SessionType.LongRun,
        LongRunFormat.Progression or LongRunFormat.FastFinish => SessionType.LongRunFastFinish,
        _ => SessionType.LongRunRacePace,
    };

    /// <summary>The format for a long run the plan wrote with faster running in it; null keeps it exactly as written.</summary>
    /// <param name="easing">The coach is easing this week, so nothing faster belongs in its longest run.</param>
    /// <param name="lastFormat">The last format the coach chose, so two durable weeks don't repeat the same one.</param>
    public static LongRunFormat? For(PlannedSession written, DistanceCategory category, int daysToRace, EnduranceStatus durability, bool easing, LongRunFormat? lastFormat)
    {
        ArgumentNullException.ThrowIfNull(written);
        if (written.Type is not (SessionType.LongRunFastFinish or SessionType.LongRunRacePace)) return null;
        if (easing || durability == EnduranceStatus.Fading) return LongRunFormat.Easy;
        // Race-pace blocks the plan already sized to this runner (generator v4) are run as written, or not at all.
        if (IsSizedToTheRunner(written)) return null;

        var km = written.DistanceKm;
        var chosen = daysToRace is >= RehearsalFromDays and <= RehearsalToDays && km >= MinRehearsalKm && Durability.Matters(category) ? LongRunFormat.DressRehearsal
            : durability switch
            {
                // Endurance still being built: finish a little quicker rather than hold goal pace on tired legs.
                EnduranceStatus.Building when km >= MinProgressionKm => LongRunFormat.Progression,
                EnduranceStatus.Durable when Durability.Matters(category) && km >= MinBlocksKm && lastFormat != LongRunFormat.MarathonPaceBlocks => LongRunFormat.MarathonPaceBlocks,
                EnduranceStatus.Durable => LongRunFormat.FastFinish,
                _ => (LongRunFormat?)null,
            };

        // The plan's own fast finish and rehearsal are these two formats already.
        return chosen is LongRunFormat.FastFinish && written.Type == SessionType.LongRunFastFinish
            || chosen is LongRunFormat.DressRehearsal && written.Type == SessionType.LongRunRacePace ? null : chosen;
    }

    /// <summary>A long run with the plan's own race-pace blocks: the only repeats a plan writes into one.</summary>
    public static bool IsSizedToTheRunner(PlannedSession? longRun) => longRun is { Type: SessionType.LongRunRacePace, Shape.Shape: WorkShape.Reps };

    /// <summary>
    /// The week's call, for the plan the runner is offered on the latest generator. A marathon's long runs are sized there by
    /// the plan itself, so a format chosen for the older plan's long run doesn't carry over; an easy one always does.
    /// </summary>
    public static CoachDecision ForUpdatedPlan(CoachDecision call, DistanceCategory category)
    {
        ArgumentNullException.ThrowIfNull(call);
        return category == DistanceCategory.Marathon && call.LongRun != LongRunFormat.Easy ? call with { LongRun = null } : call;
    }

    /// <summary>Goal-pace work in a long run that needs nothing behind it: the opening step of the biggest ladder.</summary>
    public const double OpeningBlocksKm = 6;

    /// <summary>The most goal-pace work a long run may add over the biggest one the runner has shown they can finish.</summary>
    public const double LargestBlocksStepKm = 3;

    /// <summary>A race-pace long run counts as finished well at this share of its distance, and at this effort or less.</summary>
    public const double FinishedWellShare = 0.95;
    public const int FinishedWellEffort = 8;

    /// <summary>
    /// The most goal-pace running in one of these long runs the runner finished well: run as planned, with no pain, illness or
    /// cramps, and rated. What they said counts as said: "done" with no distance is the planned one. A check-in shows the
    /// run was finished, not what each split was.
    /// </summary>
    public static double FinishedRacePaceKm(IEnumerable<RunEvidence> longRuns)
    {
        ArgumentNullException.ThrowIfNull(longRuns);
        return longRuns
            .Where(e => e.Session is { Type: SessionType.LongRunRacePace or SessionType.LongRunFastFinish, Shape.WorkZone: PaceZone.Race })
            .Where(e => e.CompletedAsPlanned
                && e.CheckIn is { Effort: <= FinishedWellEffort, Pain: not (PainLevel.Niggle or PainLevel.ChangedRunning), Ill: false, Cramps: false } said
                && (!said.DistanceUnreported || e.RecordedKm is not null)
                && WeeklyCoach.KmRun(e) >= e.Session.DistanceKm * FinishedWellShare)
            .Select(e => e.Session.Shape.WorkKm).DefaultIfEmpty(0).Max();
    }

    /// <summary>Whether an update may start with this much goal-pace work in a long run, given what was finished lately.</summary>
    public static bool CanEnterBlocks(double nextKm, double completedKm) =>
        nextKm <= Math.Max(OpeningBlocksKm, completedKm + LargestBlocksStepKm);

    /// <summary>Whether an easy long run may become a progression run as the week's one step up.</summary>
    public static bool MayStepUp(PlannedSession? written, EnduranceStatus durability, bool lastWasQuality) =>
        written is { Type: SessionType.LongRun, DistanceKm: >= MinProgressionKm } && !lastWasQuality
        && durability is EnduranceStatus.Building or EnduranceStatus.Durable;
}
