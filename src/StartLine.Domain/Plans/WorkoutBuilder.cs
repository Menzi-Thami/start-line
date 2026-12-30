using System.Globalization;
using StartLine.Domain.Coaching;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

/// <summary>
/// Turns a session type into concrete distances and instructions. The same session type is shaped
/// differently per race distance: a 5K runner's intervals are short and sharp, a marathoner's are
/// longer, and an ultra runner's hills are long climbs with the descents practised too. Each session also gets its
/// <see cref="SessionSteps"/>, built from the same numbers as its detail, with the paces of the week it's in.
/// With <paramref name="runWalk"/>, the long runs, the medium-long run and race day are run/walk from the start, at a
/// ratio set by this builder's long-run pace (<see cref="RunWalkRules.For"/>); easy runs and hard sessions are unchanged.
/// A recovery run is never longer than <paramref name="recoveryMaxKm"/>.
/// </summary>
internal sealed class WorkoutBuilder(
    DistanceCategory category,
    IReadOnlyDictionary<PaceZone, PaceRange> paces,
    Distance raceDistance,
    bool runWalk = false,
    double recoveryMaxKm = WorkoutBuilder.UsualRecoveryMaxKm)
{
    /// <summary>The longest recovery run, unless the plan's level says otherwise (generator v5).</summary>
    public const double UsualRecoveryMaxKm = 8;

    private const double WarmUpAndCoolDownKm = 3.5;

    private const string BlocksPurpose = "Goal pace in pieces: more of it on tired legs than one long stretch would let you hold.";

    private readonly RunWalkRatio? ratio = runWalk ? RunWalkRules.For(paces[PaceZone.LongRun].Midpoint) : null;

    // The warm-up and cool-down that make up WarmUpAndCoolDownKm: a little longer to get going than to finish.
    private const double WarmUpKm = 2;
    private const double CoolDownKm = WarmUpAndCoolDownKm - WarmUpKm;

    private static readonly TimeSpan StrideTime = TimeSpan.FromSeconds(20);

    private bool IsUltra => category is DistanceCategory.Ultra or DistanceCategory.LongUltra;

    private string GoalPaceLabel => IsUltra ? "race pace" : "goal pace";

    /// <param name="progress">0 at the start of a phase, 1 at its end; sessions get harder as it rises.</param>
    /// <param name="less">How many steps under the phase's lightest session to go (generator v5): a rep or set, five minutes or a kilometre each.</param>
    public PlannedSession Quality(DateOnly date, SessionType type, TrainingPhase phase, double progress, int less = 0) => type switch
    {
        SessionType.Hills => Hills(date, progress, less),
        SessionType.Fartlek => Fartlek(date, phase, progress, less),
        SessionType.Intervals => Intervals(date, phase, progress, less),
        SessionType.Tempo => Tempo(date, phase, progress, less),
        SessionType.CruiseIntervals => CruiseIntervals(date, progress, less),
        SessionType.ProgressionRun => ProgressionRun(date, progress, less),
        SessionType.RacePace => RacePace(date, progress, less: less),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not a quality session."),
    };

    public PlannedSession Easy(DateOnly date, SessionType type, double km) => type switch
    {
        SessionType.Recovery => new(date, type, "Recovery run",
            "Very gentle running. Slower than feels necessary is about right.",
            "Gets blood into tired legs so you recover faster from yesterday's hard work.",
            Math.Min(km, recoveryMaxKm), PaceZone.Recovery, Steps: Steps(At(PaceZone.Recovery, km: Math.Min(km, recoveryMaxKm)))),
        SessionType.EasyWithStrides => new(date, type, "Easy run + strides",
            "Easy running, then 6 × 20 s strides: quick and relaxed, walk back between each.",
            "Keeps your legs quick without adding fatigue.",
            km, PaceZone.Easy, Steps: Steps(At(PaceZone.Easy, km: km), Strides(6))),
        _ => new(date, SessionType.Easy, "Easy run",
            "Conversational effort. You should be able to talk in full sentences.",
            "Most of your fitness is built here, at very little cost.",
            km, PaceZone.Easy, Steps: Steps(At(PaceZone.Easy, km: km))),
    };

    public PlannedSession Long(DateOnly date, SessionType type, double km)
    {
        var ultraNote = IsUltra ? " Walk the steep climbs as you plan to on race day, and eat something every 30 to 45 minutes." : "";
        switch (type)
        {
            case SessionType.LongRunFastFinish:
                var finish = Clamp(Round(km * 0.2), 2, 8);
                return new(date, type, "Fast-finish long run",
                    $"Run relaxed, then the last {Km(finish)} at {GoalPaceLabel}.{ultraNote}{RunWalkWithGoalPace()}",
                    "Teaches you to hold pace on tired legs, which is how the end of a race feels.",
                    km, PaceZone.LongRun, SessionStructure.Continuous(finish, PaceZone.Race),
                    Steps: Steps(At(PaceZone.LongRun, km: km - finish), At(PaceZone.Race, km: finish)), RunWalk: ratio);
            case SessionType.LongRunRacePace:
                var middle = Clamp(Round(km * 0.35), 3, IsUltra ? 15 : 16);
                var start = Round((km - middle) / 2);
                return new(date, type, "Race rehearsal long run",
                    $"Easy start, {Km(middle)} at {GoalPaceLabel} in the middle, easy to finish. Use your race-day food, drink and kit.{ultraNote}{RunWalkWithGoalPace()}",
                    "A dress rehearsal: pace, fuelling and shoes all tested before race day.",
                    km, PaceZone.LongRun, SessionStructure.Continuous(middle, PaceZone.Race),
                    Steps: Steps(At(PaceZone.LongRun, km: start), At(PaceZone.Race, km: middle), At(PaceZone.LongRun, km: km - middle - start)),
                    RunWalk: ratio);
            default:
                // With run/walk the breaks are planned, so "walk breaks are fine" becomes when to take them.
                var walking = ratio is null ? " Walk breaks are fine." : RunWalkFromTheStart();
                return new(date, SessionType.LongRun, "Long run",
                    $"Steady and relaxed the whole way.{walking}{ultraNote}",
                    IsUltra ? "Time on your feet: the single most important session for an ultra." : "Builds the endurance that carries you to the finish.",
                    km, PaceZone.LongRun, Steps: Steps(At(PaceZone.LongRun, km: km)), RunWalk: ratio);
        }
    }

    /// <summary>A long run in the format the coach chose for the week, at the distance the plan already has.</summary>
    public PlannedSession Long(DateOnly date, LongRunFormat format, double km)
    {
        switch (format)
        {
            case LongRunFormat.Progression:
                // Part-way from long-run pace to goal pace: quicker than easy, never as hard as the race.
                var (easy, race) = (paces[PaceZone.LongRun], paces[PaceZone.Race]);
                var gap = easy.Fastest.SecondsPerKilometre - race.Slowest.SecondsPerKilometre;
                var steady = gap <= 0 ? new PaceRange(easy.Fastest, easy.Midpoint)
                    : new PaceRange(Pace.FromSecondsPerKilometre(race.Slowest.SecondsPerKilometre + gap * 0.4), easy.Fastest);
                var quick = Clamp(Round(km * 0.25), 2, 6);
                return new(date, SessionType.LongRunFastFinish, "Progression long run",
                    $"Run relaxed, then let the last {Km(quick)} get steadily quicker, still short of {GoalPaceLabel}. If the first part felt hard, stay easy to the end.{RunWalkWithGoalPace()}",
                    "Teaches you to finish stronger than you started, without the cost of goal pace.",
                    km, PaceZone.LongRun,
                    Steps: Steps(At(PaceZone.LongRun, km: km - quick), new SessionStep(StepKind.Run, quick, Zone: PaceZone.LongRun, Pace: steady, Effort: "Steady, a little quicker")),
                    RunWalk: ratio);
            case LongRunFormat.MarathonPaceBlocks:
                var reps = km >= 26 ? 3 : 2;
                var block = km switch { >= 30 => 4, >= 26 => 3, >= 22 => 4, >= 18 => 3, _ => 2 };
                const double WarmUp = 2, Between = 1;
                return new(date, SessionType.LongRunRacePace, "Long run with goal-pace blocks",
                    $"{Km(WarmUp)} easy, then {reps} × {Km(block)} at {GoalPaceLabel} with {Km(Between)} easy after each. Easy to finish.{RunWalkWithGoalPace()}",
                    BlocksPurpose,
                    km, PaceZone.LongRun, SessionStructure.Reps(reps, block * 1000, PaceZone.Race),
                    Steps: Steps(At(PaceZone.LongRun, km: WarmUp), Repeat(reps, At(PaceZone.Race, km: block), At(PaceZone.LongRun, km: Between)),
                        At(PaceZone.LongRun, km: km - WarmUp - reps * (block + Between))),
                    RunWalk: ratio);
            default:
                return Long(date, LongRunChoice.TypeOf(format), km);
        }
    }

    /// <summary>
    /// A long run with the plan's own race-pace blocks (generator v4), in the middle of the run: easy running first, some
    /// after each block, and easy to finish.
    /// </summary>
    /// <param name="isRehearsal">The last one before race day, so it's also the day to test the race kit.</param>
    public PlannedSession Long(DateOnly date, RacePaceBlocks blocks, double km, bool isRehearsal)
    {
        const double Between = 1;
        var (reps, block) = (blocks.Reps, blocks.Km);
        var start = Round((km - reps * (block + Between)) / 2);
        var rehearsal = isRehearsal ? " Use your race-day food, drink and kit." : "";
        return new(date, SessionType.LongRunRacePace, "Long run with goal-pace blocks",
            $"{Km(start)} easy, then {reps} × {Km(block)} at {GoalPaceLabel} with {Km(Between)} easy after each. Easy to finish.{rehearsal}{RunWalkWithGoalPace()}",
            BlocksPurpose,
            km, PaceZone.LongRun, SessionStructure.Reps(reps, block * 1000, PaceZone.Race),
            Steps: Steps(At(PaceZone.LongRun, km: start), Repeat(reps, At(PaceZone.Race, km: block), At(PaceZone.LongRun, km: Between)),
                At(PaceZone.LongRun, km: km - start - reps * (block + Between))),
            RunWalk: ratio);
    }

    public PlannedSession MediumLong(DateOnly date, double km) => new(date, SessionType.MediumLongRun,
        "Back-to-back: medium-long run",
        $"Steady running the day before your long run, so tomorrow starts on tired legs. Keep it truly easy.{(ratio is null ? "" : RunWalkFromTheStart())}",
        "Builds the fatigue resistance an ultra needs without one enormous run.",
        km, PaceZone.LongRun, Steps: Steps(At(PaceZone.LongRun, km: km)), RunWalk: ratio);

    public static PlannedSession Strength(DateOnly date, TrainingPhase phase, bool isCutback)
    {
        // The detail is the short intro; the exercises themselves travel as a list, in the order to do them.
        var exercises = StrengthRoutine.For(phase, isCutback);
        return (phase, isCutback) switch
        {
            (TrainingPhase.Taper, _) or (_, true) => new(date, SessionType.Strength, "Mobility + light strength",
                "About 20 min. Start with hip, hamstring and ankle mobility, then work down the list. Keep it light.",
                "Keeps you supple and strong without adding fatigue in an easier week.",
                0, null, Exercises: exercises),
            (TrainingPhase.Base, _) => new(date, SessionType.Strength, "Strength & mobility",
                "About 30 min. Work down the list in order, resting about a minute between sets, then finish with 5 min of mobility.",
                "Stronger legs and hips hold your form late in a race and help keep injuries away.",
                0, null, Exercises: exercises),
            _ => new(date, SessionType.Strength, "Strength & mobility",
                "About 35 min. Work down the list in order, resting a minute between sets. Hold a weight once the last reps stop feeling hard.",
                "Single-leg strength and a little spring: running is a series of one-legged hops.",
                0, null, Exercises: exercises),
        };
    }

    public PlannedSession Shakeout(DateOnly date, double km) => new(date, SessionType.Shakeout, "Shakeout + strides",
        "A short, easy jog with 4 × 20 s strides. Lay out your kit afterwards.",
        "Loosens the legs and settles the nerves before race day.",
        Clamp(km, 3, 5), PaceZone.Easy, Steps: Steps(At(PaceZone.Easy, km: Clamp(km, 3, 5)), Strides(4)));

    public PlannedSession Sharpener(DateOnly date) => new(date, SessionType.RacePace, "Race-pace sharpener",
        $"Short warm-up, then 3 × 1 km at {GoalPaceLabel} with 2 min jog between. It should feel easy; stop there.",
        "Reminds your legs what race pace feels like without tiring them.",
        Round(2.5 + 3 * 1.25), PaceZone.Race, SessionStructure.Reps(3, 1000, PaceZone.Race),
        Steps: Steps(
            new SessionStep(StepKind.WarmUp, 1.5, Zone: PaceZone.Easy, Pace: paces[PaceZone.Easy]),
            Repeat(3, At(PaceZone.Race, km: 1), Jog(TimeSpan.FromMinutes(2))),
            new SessionStep(StepKind.CoolDown, 1, Zone: PaceZone.Easy, Pace: paces[PaceZone.Easy])));

    public PlannedSession RaceDay(DateOnly date) => new(date, SessionType.Race, "Race day",
        (IsUltra
            ? $"{Km(raceDistance.Kilometres)}. Start slower than feels right, walk the climbs early, and eat before you're hungry."
            : $"{Km(raceDistance.Kilometres)}. Start at {GoalPaceLabel}, not faster, and save something for the second half.")
        + RaceDayWalkBreaks(),
        "This is what every run in the plan was for. Enjoy it.",
        Math.Round(raceDistance.Kilometres, 1), PaceZone.Race, Steps: Steps(At(PaceZone.Race, km: Math.Round(raceDistance.Kilometres, 1))),
        RunWalk: ratio);

    /// <summary>The run/walk sentence for an easy-paced long run. Only called when the plan uses run/walk.</summary>
    private string RunWalkFromTheStart() => $" Run/walk from the start: {ratio!.Describe()}.";

    /// <summary>
    /// The run/walk sentence for a long run with a stretch at goal pace: the breaks carry on through it, because the goal
    /// pace of a run/walk runner is an average that includes them.
    /// </summary>
    private string RunWalkWithGoalPace() => ratio is null ? ""
        : $" Run/walk from the start ({ratio.Describe()}), and keep the breaks in the {GoalPaceLabel} part too: your {GoalPaceLabel} includes them.";

    /// <summary>
    /// Race-day pacing for a run/walk runner. Breaks taken from the start keep the legs fresh for the end; breaks put off
    /// until fatigue arrives come too late to help, and the goal pace already allows for them.
    /// </summary>
    private string RaceDayWalkBreaks() => ratio is null ? ""
        : $" Take your walk breaks from the first kilometre, not when you get tired: {ratio.Describe()}. Your {GoalPaceLabel} already includes them.";

    public double KmIn(PaceZone zone, TimeSpan duration) => paces[zone].Midpoint.KilometresIn(duration);

    private PlannedSession Hills(DateOnly date, double progress, int less)
    {
        if (IsUltra)
        {
            var climbs = Fewer(5 + Steps(progress, 3), less);
            return new(date, SessionType.Hills, "Long hill repeats",
                $"Warm up, then {climbs} × 2–3 min uphill at a strong, steady effort. Run back down relaxed and quick-footed: your quads need the downhill practice as much as your lungs need the climb.",
                "Builds climbing strength and the downhill toughness that ultras demand.",
                Round(WarmUpAndCoolDownKm + climbs * 0.8), PaceZone.Interval, SessionStructure.ByEffort,
                Steps: Worked(Repeat(climbs,
                    Uphill(TimeSpan.FromMinutes(2.5), "Uphill at a strong, steady effort"),
                    Jog(TimeSpan.FromMinutes(2.5), "Run back down, relaxed and quick-footed"))));
        }

        var reps = Fewer(6 + Steps(progress, 4), less);
        return new(date, SessionType.Hills, "Hill repeats",
            $"Warm up, then {reps} × 60 s uphill at a hard but controlled effort. Jog back down to recover.",
            "Builds strength and running form before the faster work starts.",
            Round(WarmUpAndCoolDownKm + reps * 0.35), PaceZone.Interval, SessionStructure.ByEffort,
            Steps: Worked(Repeat(reps,
                Uphill(TimeSpan.FromSeconds(60), "Uphill, hard but controlled"),
                Jog(TimeSpan.FromSeconds(90), "Jog back down"))));
    }

    private PlannedSession Fartlek(DateOnly date, TrainingPhase phase, double progress, int less)
    {
        const string purpose = "Speed play: practise changing gears by feel, without the pressure of a track or a watch.";

        if (phase == TrainingPhase.Base || IsUltra)
        {
            var reps = Fewer(6 + Steps(progress, 4), less);
            var on = IsUltra ? 2 : 1;
            return new(date, SessionType.Fartlek, "Fartlek",
                $"Warm up, then {reps} × {on} min brisk / 1 min easy. Brisk means quicker than tempo, not a sprint.",
                purpose, Round(WarmUpAndCoolDownKm + KmIn(PaceZone.Tempo, TimeSpan.FromMinutes(reps * (on + 1)))), PaceZone.Interval, SessionStructure.ByEffort,
                Steps: Worked(Repeat(reps, ByFeel(TimeSpan.FromMinutes(on), "Brisk: quicker than tempo, not a sprint"), Jog(TimeSpan.FromMinutes(1), "Easy"))));
        }

        var sets = Fewer(2 + Steps(progress, 2), less);
        return new(date, SessionType.Fartlek, "Mixed fartlek",
            $"Warm up, then {sets} sets of 2 min hard, 1 min easy, 1 min hard, 1 min easy, 30 s fast, 90 s easy.",
            purpose, Round(WarmUpAndCoolDownKm + KmIn(PaceZone.Tempo, TimeSpan.FromMinutes(sets * 7))), PaceZone.Interval, SessionStructure.ByEffort,
            Steps: Worked(Repeat(sets,
                ByFeel(TimeSpan.FromMinutes(2), "Hard"), Jog(TimeSpan.FromMinutes(1), "Easy"),
                ByFeel(TimeSpan.FromMinutes(1), "Hard"), Jog(TimeSpan.FromMinutes(1), "Easy"),
                ByFeel(TimeSpan.FromSeconds(30), "Fast") with { Pace = QuickEnd }, Jog(TimeSpan.FromSeconds(90), "Easy"))));
    }

    private PlannedSession Intervals(DateOnly date, TrainingPhase phase, double progress, int less)
    {
        const string purpose = "Raises your top-end fitness so that race pace feels easier.";
        var peak = phase == TrainingPhase.Peak;

        var (reps, metres, recovery, recoverySeconds, title) = category switch
        {
            DistanceCategory.FiveK when peak => (8 + Steps(progress, 4), 400, "60 s", 60, "Speed intervals"),
            DistanceCategory.FiveK => (5 + Steps(progress, 3), 800, "90 s", 90, "Intervals"),
            DistanceCategory.TenK when peak => (5 + Steps(progress, 3), 1000, "90 s", 90, "10K intervals"),
            DistanceCategory.TenK => (4 + Steps(progress, 2), 1000, "2 min", 120, "Intervals"),
            DistanceCategory.HalfMarathon => (4 + Steps(progress, 2), 1000, "2 min", 120, "Intervals"),
            _ => (4 + Steps(progress, 2), 1200, "2 min", 120, "Intervals"),
        };
        reps = Fewer(reps, less);
        var where = peak && metres == 400 ? "the quick end of interval pace" : "interval pace";
        return new(date, SessionType.Intervals, title,
            $"Warm up, then {reps} × {metres} m at {where} with {recovery} jog between.",
            purpose, Round(WarmUpAndCoolDownKm + reps * (metres / 1000.0 + 0.3)), PaceZone.Interval, SessionStructure.Reps(reps, metres, PaceZone.Interval),
            Steps: Worked(Repeat(reps, At(PaceZone.Interval, km: metres / 1000.0), Jog(TimeSpan.FromSeconds(recoverySeconds)))));
    }

    private PlannedSession Tempo(DateOnly date, TrainingPhase phase, double progress, int less)
    {
        var minutes = category switch
        {
            DistanceCategory.FiveK or DistanceCategory.TenK => 15 + Steps(progress, 3) * 5,
            _ when phase == TrainingPhase.Peak => 25 + Steps(progress, 3) * 5,
            _ => 20 + Steps(progress, 3) * 5,
        };
        minutes = Shorter(minutes, less, 10);
        return new(date, SessionType.Tempo, "Tempo run",
            $"Warm up, then {minutes} min continuous at tempo pace: comfortably hard, a few words at a time.",
            "Lifts your threshold, the fastest pace you can hold before fatigue builds quickly.",
            Round(WarmUpAndCoolDownKm + KmIn(PaceZone.Tempo, TimeSpan.FromMinutes(minutes))), PaceZone.Tempo,
            SessionStructure.Continuous(KmIn(PaceZone.Tempo, TimeSpan.FromMinutes(minutes)), PaceZone.Tempo),
            Steps: Worked(At(PaceZone.Tempo, time: TimeSpan.FromMinutes(minutes))));
    }

    private PlannedSession CruiseIntervals(DateOnly date, double progress, int less)
    {
        var reps = Fewer(3 + Steps(progress, 2), less);
        var repKm = category is DistanceCategory.HalfMarathon ? 1.6 : 2;
        return new(date, SessionType.CruiseIntervals, "Cruise intervals",
            $"Warm up, then {reps} × {Km(repKm)} at tempo pace with 60 s jog between.",
            "Threshold work in chunks, so you can do more of it at exactly the right pace.",
            Round(WarmUpAndCoolDownKm + reps * (repKm + 0.2)), PaceZone.Tempo, SessionStructure.Reps(reps, repKm * 1000, PaceZone.Tempo),
            Steps: Worked(Repeat(reps, At(PaceZone.Tempo, km: repKm), Jog(TimeSpan.FromSeconds(60)))));
    }

    private PlannedSession ProgressionRun(DateOnly date, double progress, int less)
    {
        var minutes = Shorter((IsUltra ? 50 : 35) + Steps(progress, 3) * 5, less, 25);
        var fastMinutes = minutes / 3;
        var km = KmIn(PaceZone.Easy, TimeSpan.FromMinutes(minutes - fastMinutes)) + KmIn(PaceZone.Tempo, TimeSpan.FromMinutes(fastMinutes));
        return new(date, SessionType.ProgressionRun, "Progression run",
            $"{minutes} min that start at easy pace and get steadily quicker, with the last {fastMinutes} min at tempo pace.",
            "Teaches you to finish strong, and builds threshold fitness more gently than a full tempo run.",
            Round(km), PaceZone.Tempo,
            SessionStructure.Continuous(KmIn(PaceZone.Tempo, TimeSpan.FromMinutes(fastMinutes)), PaceZone.Tempo),
            Steps: Steps(
                At(PaceZone.Easy, time: TimeSpan.FromMinutes(minutes - fastMinutes)) with { Effort = "Start easy and get steadily quicker" },
                At(PaceZone.Tempo, time: TimeSpan.FromMinutes(fastMinutes))));
    }

    /// <summary>Goal-pace reps on a midweek day, building towards the continuous runs of Peak (generator v4).</summary>
    public PlannedSession MarathonPractice(DateOnly date, RacePaceBlocks reps) => RacePace(date, 0, reps);

    private PlannedSession RacePace(DateOnly date, double progress, RacePaceBlocks? practice = null, int less = 0)
    {
        const string purpose = "Rehearses your goal pace until it feels familiar.";
        var (detail, workKm, structure, work) = category switch
        {
            DistanceCategory.FiveK => Reps(Fewer(3 + Steps(progress, 2), less), 1, "2 min", TimeSpan.FromMinutes(2)),
            DistanceCategory.TenK => Reps(Fewer(3 + Steps(progress, 2), less), 2, "2 min", TimeSpan.FromMinutes(2)),
            DistanceCategory.HalfMarathon => Reps(2, Math.Max(2, 3 + Steps(progress, 2) - less), "3 min", TimeSpan.FromMinutes(3)),
            DistanceCategory.Marathon when practice is not null => Reps(practice.Reps, practice.Km, "2 min", TimeSpan.FromMinutes(2)),
            DistanceCategory.Marathon => Continuous(Math.Max(4, 6 + Steps(progress, 6) - less)),
            DistanceCategory.Ultra => Continuous(Math.Max(4, 8 + Steps(progress, 6) - less)),
            _ => Continuous(Math.Max(4, 10 + Steps(progress, 6) - less)),
        };
        return new(date, SessionType.RacePace, $"{Capitalise(GoalPaceLabel)} run",
            $"Warm up, then {detail}.", purpose, Round(WarmUpAndCoolDownKm + workKm), PaceZone.Race, structure, Steps: Worked(work));

        (string, double, SessionStructure, SessionStep) Reps(int count, double km, string recovery, TimeSpan recoveryTime) =>
            ($"{count} × {Km(km)} at {GoalPaceLabel} with {recovery} jog between", count * (km + 0.25), SessionStructure.Reps(count, km * 1000, PaceZone.Race),
                Repeat(count, At(PaceZone.Race, km: km), Jog(recoveryTime)));

        (string, double, SessionStructure, SessionStep) Continuous(double km) =>
            ($"{Km(km)} continuous at {GoalPaceLabel}", km, SessionStructure.Continuous(km, PaceZone.Race), At(PaceZone.Race, km: km));
    }

    /// <summary>
    /// The same hard session at another length (generator v5): only its easy running changes. More goes on the warm-up and the
    /// cool-down, less comes off the cool-down; a progression run, which has neither, gets an easy start.
    /// </summary>
    public PlannedSession WithLength(PlannedSession session, double km)
    {
        var extra = Round(km - session.DistanceKm);
        if (extra == 0 || session.Steps is not { Count: > 0 } steps)
        {
            return session;
        }

        if (steps[0].Kind != StepKind.WarmUp)
        {
            return extra < 0 ? session : session with
            {
                Detail = $"Run {Km(extra)} easy first, then {session.Detail}",
                DistanceKm = session.DistanceKm + extra,
                Steps = Steps([At(PaceZone.Easy, km: extra), .. steps]),
            };
        }

        var before = extra > 0 ? Math.Ceiling(extra) / 2 : 0;
        return session with
        {
            DistanceKm = session.DistanceKm + extra,
            Steps = Steps([steps[0] with { DistanceKm = steps[0].DistanceKm + before }, .. steps.Skip(1).SkipLast(1), steps[^1] with { DistanceKm = steps[^1].DistanceKm + extra - before }]),
        };
    }

    // Fewer reps or minutes, but never so few that it stops being the session it is.
    private static int Fewer(int reps, int less) => less == 0 ? reps : Math.Min(reps, Math.Max(2, reps - less));

    private static int Shorter(int minutes, int less, int least) => less == 0 ? minutes : Math.Max(least, minutes - less * 5);

    /// <summary>A run at a zone's pace, measured by distance or by time.</summary>
    private SessionStep At(PaceZone zone, double? km = null, TimeSpan? time = null) =>
        new(StepKind.Run, km, time, zone, paces[zone]);

    /// <summary>
    /// Hard work with a feel to it (fartlek), still with the pace to aim for, so a runner with a watch can hold it: that
    /// week's interval pace.
    /// </summary>
    private SessionStep ByFeel(TimeSpan time, string effort) =>
        new(StepKind.Run, Duration: time, Zone: PaceZone.Interval, Pace: paces[PaceZone.Interval], Effort: effort);

    /// <summary>
    /// A hill rep: interval pace as the guide, with the effort leading, since a climb slows any pace whatever the
    /// runner's fitness.
    /// </summary>
    private SessionStep Uphill(TimeSpan time, string effort) => ByFeel(time, $"{effort}, slower on the climb is fine");

    /// <summary>The quick end of interval pace, as one pace: strides and the fastest fartlek bursts.</summary>
    private PaceRange QuickEnd => new(paces[PaceZone.Interval].Fastest, paces[PaceZone.Interval].Fastest);

    /// <summary>A recovery jog, timed and at recovery pace, so a watch can count it down.</summary>
    private SessionStep Jog(TimeSpan time, string effort = "Easy jog") =>
        new(StepKind.Recover, Duration: time, Zone: PaceZone.Recovery, Pace: paces[PaceZone.Recovery], Effort: effort);

    private static SessionStep Repeat(int times, params SessionStep[] block) => new(StepKind.Repeat, Times: times, Block: new SessionSteps(block));

    /// <summary>Walking back between strides: about a minute, enough to catch the breath.</summary>
    private static readonly TimeSpan StrideWalk = TimeSpan.FromSeconds(60);

    /// <summary>Strides after an easy run: short, quick and relaxed at the quick end of interval pace, walking back between each.</summary>
    private SessionStep Strides(int count) =>
        Repeat(count,
            new SessionStep(StepKind.Run, Duration: StrideTime, Zone: PaceZone.Interval, Pace: QuickEnd, Effort: "Stride: quick and relaxed"),
            new SessionStep(StepKind.Recover, Duration: StrideWalk, Effort: "Walk back"));

    private static SessionSteps Steps(params SessionStep[] steps) => new(steps);

    /// <summary>The work, between the usual warm-up and cool-down at easy pace.</summary>
    private SessionSteps Worked(SessionStep work) => new([
        new SessionStep(StepKind.WarmUp, WarmUpKm, Zone: PaceZone.Easy, Pace: paces[PaceZone.Easy]),
        work,
        new SessionStep(StepKind.CoolDown, CoolDownKm, Zone: PaceZone.Easy, Pace: paces[PaceZone.Easy]),
    ]);

    private static int Steps(double progress, int maxSteps) => (int)Math.Round(Math.Clamp(progress, 0, 1) * maxSteps);

    internal static double Round(double km) => Math.Round(km * 2, MidpointRounding.AwayFromZero) / 2;

    private static double Clamp(double value, double min, double max) => Math.Min(Math.Max(value, min), max);

    private static string Km(double km) => $"{Math.Round(km, 1).ToString("0.#", CultureInfo.InvariantCulture)} km";

    private static string Capitalise(string text) => string.Concat(text[..1].ToUpperInvariant(), text[1..]);
}
