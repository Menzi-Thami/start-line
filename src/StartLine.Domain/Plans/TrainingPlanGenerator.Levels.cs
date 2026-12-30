using System.Globalization;
using StartLine.Domain.Coaching;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

/// <summary>
/// Version 5: the runner chooses how much the plan asks of them. <see cref="PlanParameters.Level"/> sets how far the week,
/// the everyday runs and the long run grow; <see cref="PlanParameters.Workouts"/> sets how many hard sessions there are and
/// how big they get, and follows the level unless the runner says otherwise. The long run grows on its own track instead of
/// as a share of the week, and a daily runner's everyday runs start where theirs already are. A level never changes a pace,
/// and never beats the 10% limit, the half-week rule, the cutbacks or the taper: see docs/training-levels.md.
/// </summary>
public static partial class TrainingPlanGenerator
{
    /// <param name="PeakShare">The biggest week, as a share of what the race usually needs from a regular runner.</param>
    /// <param name="NewRunnerPeakShare">The same for a new runner, who gets less of the range.</param>
    private sealed record DistanceRules(double PeakShare, double NewRunnerPeakShare, double RecoveryMaxKm, double EasyMaxKm);

    /// <param name="HardDays">The most hard days a week, a long run with race pace in it included.</param>
    /// <param name="ThresholdMaxKm">The longest tempo, cruise, progression or race-pace session, warm-up and cool-down included.</param>
    /// <param name="SpeedMaxKm">The longest interval, fartlek or hill session, warm-up and cool-down included.</param>
    /// <param name="ExtraEasyKm">Easy running added around a hard session when the week has room.</param>
    private sealed record WorkoutRules(int HardDays, double ThresholdMaxKm, double SpeedMaxKm, double ExtraEasyKm);

    private static bool HasLevels(PlanParameters p) => p.GeneratorVersion >= LevelsVersion;

    private static DistanceRules DistanceRulesFor(TrainingLevel level) => level switch
    {
        TrainingLevel.Easy => new(0.80, 0.80, 6, 8),
        TrainingLevel.Hard => new(1.15, 1.00, 10, 16),
        _ => new(1.00, 0.90, 8, 12),
    };

    private static WorkoutRules WorkoutRulesFor(TrainingLevel workouts) => workouts switch
    {
        TrainingLevel.Easy => new(1, 9, 8, 0),
        TrainingLevel.Hard => new(2, 16, 14, 2),
        _ => new(2, 12, 11, 0),
    };

    private static TrainingLevel WorkoutLevel(PlanParameters p) => p.Workouts ?? p.Level;

    /// <summary>The longest run each level builds to, before the runner's pace and week have their say.</summary>
    private static double LongestRunKm(PlanProfile profile, double raceKm, TrainingLevel level)
    {
        double Of(double easy, double medium, double hard) => level switch { TrainingLevel.Easy => easy, TrainingLevel.Hard => hard, _ => medium };
        return profile.Category switch
        {
            DistanceCategory.FiveK => Of(8, 10, 12),
            DistanceCategory.TenK => Of(11, 14, 17),
            DistanceCategory.HalfMarathon => Of(17, 20, 23),
            DistanceCategory.Marathon => Of(26, 31, 34),
            // Set for the 56 km of Two Oceans; a shorter ultra needs a little less.
            DistanceCategory.Ultra => WorkoutBuilder.Round(Of(32, 37, 40) * Math.Min(1, raceKm / 56)),
            _ => Of(36, 40, 45),
        };
    }

    /// <summary>The longest a long run may take. Slower runners meet this before the distance, so a level can give them less.</summary>
    private static TimeSpan LongRunLimit(PlanProfile profile, TrainingLevel level) => TimeSpan.FromMinutes((profile.Category, level) switch
    {
        (DistanceCategory.FiveK, _) => 90,
        (DistanceCategory.TenK, TrainingLevel.Hard) => 120,
        (DistanceCategory.TenK, _) => 105,
        (DistanceCategory.HalfMarathon, TrainingLevel.Hard) => 165,
        (DistanceCategory.HalfMarathon, _) => 150,
        (DistanceCategory.Marathon, TrainingLevel.Easy) => 195,
        (DistanceCategory.Marathon, _) => 210,
        (DistanceCategory.Ultra, _) => 270,
        _ => 300,
    });

    /// <summary>The biggest week the level builds to.</summary>
    private static double LevelPeakKm(PlanProfile profile, int runsPerWeek, Experience experience, TrainingLevel level)
    {
        var rules = DistanceRulesFor(level);
        return profile.PeakKmAtFiveRuns * PlanProfile.RunsFactor(runsPerWeek) * (experience == Experience.New ? rules.NewRunnerPeakShare : rules.PeakShare);
    }

    private static double LevelPeakKm(PlanParameters p, PlanProfile profile) => LevelPeakKm(profile, p.RunsPerWeek, p.Experience, p.Level);

    /// <summary>The most a week of this plan is meant to grow to: its level's (version 5), or what the race usually needs.</summary>
    public static double MostWeekKm(PlanParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        return MostWeekKm(parameters, PlanProfile.For(parameters.RaceDistance));
    }

    private static double MostWeekKm(PlanParameters p, PlanProfile profile) => HasLevels(p) ? LevelPeakKm(p, profile) : UsualPeakKm(p, profile);

    /// <summary>Whether the level the runner chose, not the time they have, keeps the plan under what the race usually needs.</summary>
    private static bool StaysLow(PlanParameters p, PlanProfile profile, double startKm) =>
        p.Level == TrainingLevel.Easy && HasLevels(p) && Math.Max(startKm, LevelPeakKm(p, profile)) < UsualPeakKm(p, profile) * LowVolumeShare;

    // Someone running this many days a week has a usual run, and the plan starts from it. On fewer days the days differ too
    // much for an average to say anything.
    private const int DailyRunDays = 6;

    // An easy run stops here whatever the level, so a slower runner's easy days don't turn into long ones.
    private static readonly TimeSpan EasyRunLimit = TimeSpan.FromMinutes(90);

    /// <summary>The run a daily runner does on most days now, or null for everyone else.</summary>
    private static double? UsualRunKm(PlanParameters p) =>
        HasLevels(p) && p.RunsPerWeek >= DailyRunDays && p.CurrentWeeklyKm is > 0 and var weekKm ? Math.Clamp(weekKm / p.RunsPerWeek, MinRunKm, MaxEasyRunKm) : null;

    private static double? EverydayKm(PlanParameters p) => UsualRunKm(p) is { } km ? RoundDown(km) : null;

    private static double RoundDown(double km) => Math.Floor(km * 2 + 1e-9) / 2;

    private static double LevelLongRunCapKm(PlanParameters p, PlanProfile profile, WorkoutBuilder workouts) =>
        Math.Max(Math.Max(MinLongRunKm, EverydayKm(p) ?? 0), RoundDown(Math.Min(
            LongestRunKm(profile, p.RaceDistance.Kilometres, p.Level), workouts.KmIn(PaceZone.LongRun, LongRunLimit(profile, p.Level)))));

    // A long run grows by at most this much over the longest so far: 2 km, or a tenth of a run already over 20 km.
    private const double LongRunMostStepKm = 2;
    private const double LongRunMostStepShare = 0.1;

    // A daily runner's first long run is at most half as long again as their usual run.
    private const double FirstLongRunOverUsual = 1.5;

    private static double LongestNextKm(double longestKm) => longestKm + Math.Max(LongRunMostStepKm, longestKm * LongRunMostStepShare);

    /// <summary>
    /// Version 5's long run: from where the first week puts it (or <paramref name="startKm"/>, in a rebuild), a little longer
    /// every full week, arriving at the level's longest just before the taper. Cutbacks ease it by a fifth.
    /// </summary>
    private static double[] LevelLongRunTrack(PlanParameters p, PlanProfile profile, WorkoutBuilder workouts, double[] volumes, Func<int, bool> isCutback, double? startKm = null)
    {
        if (volumes.Length == 0)
        {
            return [];
        }

        var capKm = LevelLongRunCapKm(p, profile, workouts);
        var firstKm = startKm ?? LongRunKm(p, profile, workouts, volumes[0]);
        if (startKm is null && UsualRunKm(p) is { } usual)
        {
            firstKm = Math.Min(firstKm, usual * FirstLongRunOverUsual);
        }

        var current = Math.Clamp(firstKm, MinLongRunKm, capKm);
        var stepsLeft = Enumerable.Range(0, volumes.Length).Count(i => !isCutback(i)) - 1;
        var track = new double[volumes.Length];
        var isFirst = true;
        for (var i = 0; i < volumes.Length; i++)
        {
            if (isCutback(i))
            {
                track[i] = Fitted(current * CutbackFactor, i);
                continue;
            }

            if (!isFirst)
            {
                current = Math.Min(capKm, Math.Min(current + (capKm - current) / Math.Max(1, stepsLeft), LongestNextKm(current)));
                stepsLeft--;
            }

            isFirst = false;
            track[i] = Fitted(current, i);
        }

        return track;

        double Fitted(double km, int week) => WorkoutBuilder.Round(Math.Max(MinLongRunKm, Math.Min(km, volumes[week] * LongRunMaxShareOfWeek)));
    }

    /// <summary>
    /// Builds version 5's weeks one after the other, remembering what the next one may grow from. Every week, fresh, rebuilt,
    /// coached or switched, is held to 10% over the last full one on its real distance: first the everyday runs give way, then
    /// the second hard session, then the first, and in the smallest weeks the long run.
    /// </summary>
    /// <param name="longestKm">The longest run the next one grows from. Null in a fresh plan's first week, which sets it.</param>
    /// <param name="longestBeforeKm">The longest run already in the plan, which the taper's come down from.</param>
    private sealed class LevelWeeks(
        PlanParameters p, PlanProfile profile, Func<DateOnly, WorkoutBuilder> workoutsFor, WeekLayout layout, double lastFullWeekKm, double? longestKm = null, double longestBeforeKm = 0)
    {
        private readonly CoachedMileage mileage = new(LevelPeakKm(p, profile));
        private double lastFullKm = lastFullWeekKm;
        private double? longest = longestKm;
        private double longestEver = longestBeforeKm;
        private (TrainingPhase Phase, int Count) turn;
        private double? taperKm;

        public double BiggestWeekKm { get; private set; }

        public double TaperFrom(double writtenPeakKm) =>
            mileage.TaperFrom(BiggestWeekKm > 0 ? Math.Min(writtenPeakKm, BiggestWeekKm) : writtenPeakKm, lastFullKm);

        public (WeekContext Week, List<PlannedSession> Sessions) Build(WeekContext week)
        {
            var call = CallFor(p, week.Start);
            var hold = call?.HoldVolume == true;
            var isTaper = week.Phase == TrainingPhase.Taper;
            var workouts = workoutsFor(week.Start);
            week = mileage.Apply(week, call, ref lastFullKm);
            var easedNow = call?.CutbackNow == true && !week.IsCutback;
            week = Coached(week, call, lastFullKm);
            week = week with { TargetKm = Math.Min(week.TargetKm, lastFullKm * (hold ? 1 : MaxWeeklyIncrease)) };

            var longKm = isTaper ? Math.Min(LongRunKm(p, profile, workouts, week.TargetKm), longestEver * TaperLongRunShare(week.IndexInPhase))
                : (week.LongRunKm ?? LongRunKm(p, profile, workouts, week.TargetKm)) * (easedNow ? CutbackFactor : 1);
            if (longest is { } soFar)
            {
                longKm = Math.Min(longKm, LongestNextKm(soFar));
            }

            var isFull = !week.IsEasier && !isTaper;
            var everyday = isFull && p.CurrentWeeklyKm is { } usualWeek && week.TargetKm >= usualWeek - 0.01 ? EverydayKm(p) : null;
            turn = turn.Phase == week.Phase ? turn : (week.Phase, 0);
            var written = week with { LongRunKm = longKm, FitToVolume = false, KeepsFirstHardSession = true, EverydayKm = everyday, HardTurn = turn.Count };
            var fitted = written with { FitToVolume = true, EverydayKm = null };
            var (built, sessions) = FirstFittedWeek(p, profile, workouts, layout,
                // A taper only comes down: never more than the week before it.
                isTaper ? taperKm ?? lastFullKm : lastFullKm, hold || isTaper,
                written, fitted, fitted with { KeepsFirstHardSession = false }, fitted with { KeepsFirstHardSession = false, LongRunFitsWeek = true });

            if (sessions.Count(s => ExpectedEffort.IsHard(s.Type)) == 1)
            {
                turn.Count++;
            }

            var ranLong = sessions.Where(s => WeeklyAssessments.IsLong(s.Type)).Select(s => s.DistanceKm).DefaultIfEmpty().Max();
            if (isTaper)
            {
                taperKm = Kilometres(sessions);
            }
            else if (!built.IsCutback)
            {
                lastFullKm = Kilometres(sessions);
                BiggestWeekKm = Math.Max(BiggestWeekKm, lastFullKm);
                longest = Math.Max(longest ?? 0, ranLong);
                longestEver = Math.Max(longestEver, ranLong);
            }

            return (built, sessions);
        }

        private static double TaperLongRunShare(int indexInTaper) => indexInTaper == 0 ? 0.6 : 0.4;
    }

    /// <summary>A version 5 week. The long run is never more than half of what the week really adds up to.</summary>
    private static List<PlannedSession> LevelWeek(PlanParameters p, PlanProfile profile, WorkoutBuilder workouts, WeekLayout layout, WeekContext week)
    {
        var longKm = WorkoutBuilder.Round(Math.Clamp(
            week.LongRunKm ?? LongRunKm(p, profile, workouts, week.TargetKm), MinLongRunKm, LevelLongRunCapKm(p, profile, workouts)));
        if (week.LongRunFitsWeek)
        {
            longKm = Math.Min(longKm, Math.Max(MinLongRunKm, RoundDown(week.TargetKm - (p.RunsPerWeek - 1) * MinRunKm)));
        }

        var sessions = LevelWeek(p, profile, workouts, layout, week, longKm);
        while (longKm > MinLongRunKm && longKm > Kilometres(sessions) * LongRunMaxShareOfWeek)
        {
            longKm = Math.Max(MinLongRunKm, longKm - 0.5);
            sessions = LevelWeek(p, profile, workouts, layout, week, longKm);
        }

        return sessions;
    }

    // What every easy day keeps before a second hard session goes in, and before easy running is added around the hard ones.
    private const double EasyDayLeastKm = 5;
    private const double EasyDayRoomyKm = 9;

    // An ultra's medium-long run, the day before the long run, once the long run is worth the name.
    private const double MediumLongShare = 0.55;
    private const double MediumLongFromKm = 15;

    private static List<PlannedSession> LevelWeek(
        PlanParameters p, PlanProfile profile, WorkoutBuilder workouts, WeekLayout layout, WeekContext week, double longKm)
    {
        var distance = DistanceRulesFor(p.Level);
        var hardRules = WorkoutRulesFor(WorkoutLevel(p));
        var everydayKm = week.EverydayKm ?? 0;
        var sessions = new List<PlannedSession>(layout.Days.Count);
        var longDay = layout.Days.Single(d => d.Role == DayRole.Long).DayIndex;
        DateOnly On(int day) => week.Start.AddDays(day);

        // The long run, with race pace or a fast finish in the weeks that have it.
        var blocks = week is { RacePaceStep: { } step, IsEasier: false } ? RacePaceBlocksFor(p, week.Start, step, longKm, week.TargetKm) : null;
        var longType = !HasRacePaceBlocks(p, profile) ? LevelLongRunType(p, profile, week)
            : blocks is null ? SessionType.LongRun : SessionType.LongRunRacePace;
        sessions.Add(week switch
        {
            { LongRun: { } chosen, IsEasier: false } when blocks is null || chosen != LongRunFormat.MarathonPaceBlocks => workouts.Long(On(longDay), chosen, longKm),
            _ when blocks is not null => workouts.Long(On(longDay), blocks, longKm, isRehearsal: p.RaceDate.DayNumber - On(longDay).DayNumber <= LongRunChoice.RehearsalToDays),
            _ => workouts.Long(On(longDay), longType, longKm),
        });

        // An ultra's back-to-back weekend: the run before the long run is a medium-long one.
        int? mediumDay = null;
        if (IsUltra(profile.Category) && !week.IsEasier && week.Phase is TrainingPhase.Build or TrainingPhase.Peak && longKm >= MediumLongFromKm)
        {
            mediumDay = layout.Days.Where(d => d.DayIndex == (longDay + 6) % 7 && d.Role is DayRole.Easy or DayRole.Strides).Select(d => (int?)d.DayIndex).FirstOrDefault();
            if (mediumDay is { } day)
            {
                sessions.Add(workouts.MediumLong(On(day), WorkoutBuilder.Round(Math.Max(everydayKm, longKm * MediumLongShare))));
            }
        }

        var open = layout.Days.Where(d => d.Role != DayRole.Long && d.DayIndex != mediumDay).ToList();
        var hard = HardSessions(p, profile, workouts, layout, week, hardRules, open.Count, week.TargetKm - sessions.Sum(s => s.DistanceKm),
            longRunIsHard: longType != SessionType.LongRun || (week.LongRun is { } format && LongRunChoice.TypeOf(format) != SessionType.LongRun));

        // A hard session shorter than a daily runner's usual run is made up with easy running, and a hard plan adds some
        // around each when its easy days have plenty.
        var easyDays = open.Where(d => hard.All(h => h.Date != On(d.DayIndex))).ToList();
        for (var i = 0; i < hard.Count; i++)
        {
            var mostKm = HardSessionMaxKm(hardRules, hard[i].Type);
            var km = Math.Max(hard[i].DistanceKm, Math.Min(everydayKm, mostKm));
            if (easyDays.Count > 0 && week.Phase != TrainingPhase.Taper)
            {
                var spareKm = week.TargetKm - sessions.Sum(s => s.DistanceKm) - hard.Sum(h => h.DistanceKm) - easyDays.Count * EasyDayRoomyKm;
                km = Math.Max(km, Math.Min(mostKm, hard[i].DistanceKm + RoundDown(Math.Clamp(spareKm, 0, hardRules.ExtraEasyKm))));
            }

            hard[i] = workouts.WithLength(hard[i], km);
        }

        sessions.AddRange(hard);

        // What's left is shared between the easy days. A recovery run has a lower limit, so what it can't take goes to the rest.
        var usualKm = UsualRunKm(p) ?? 0;
        var easyMaxKm = Math.Max(Math.Max(MinRunKm, everydayKm),
            Math.Min(Math.Max(Math.Min(distance.EasyMaxKm, workouts.KmIn(PaceZone.Easy, EasyRunLimit)), usualKm), longKm * 0.75));
        var recoveryMaxKm = Math.Min(easyMaxKm, LevelRecoveryMaxKm(p));
        var typed = easyDays.Select(d => (Date: On(d.DayIndex), Type: d.Role switch
        {
            // A Monday recovery follows the previous week's hard day, which week one doesn't have.
            DayRole.Recovery => week.IsFirstWeek && d.DayIndex == 0 ? SessionType.Easy : SessionType.Recovery,
            DayRole.Easy => SessionType.Easy,
            _ => week.EasyOnly || (d.Role == DayRole.SecondQuality && week.IsCutback) ? SessionType.Easy : SessionType.EasyWithStrides,
        })).ToList();
        var leftKm = week.TargetKm - sessions.Sum(s => s.DistanceKm);
        var recoveries = typed.Count(d => d.Type == SessionType.Recovery);
        var recoveryKm = recoveries == 0 ? 0 : WorkoutBuilder.Round(Math.Clamp(leftKm / typed.Count, Math.Max(MinRunKm, Math.Min(everydayKm, recoveryMaxKm)), Math.Max(MinRunKm, recoveryMaxKm)));
        var easyKm = typed.Count == recoveries ? 0
            : WorkoutBuilder.Round(Math.Clamp((leftKm - recoveries * recoveryKm) / (typed.Count - recoveries), Math.Max(MinRunKm, everydayKm), easyMaxKm));
        sessions.AddRange(typed.Select(d => workouts.Easy(d.Date, d.Type, d.Type == SessionType.Recovery ? recoveryKm : easyKm)));

        sessions.AddRange(StrengthDays(p, longDay).Select(day => WorkoutBuilder.Strength(On(day), week.Phase, week.IsEasier)));
        return [.. sessions.OrderBy(s => s.Date).ThenBy(s => s.Type == SessionType.Strength)];
    }

    // A daily runner may keep recovery runs of up to this, when that's what their usual run is.
    private const double DailyRecoveryMaxKm = 10;

    /// <summary>The longest recovery run: the level's, or a daily runner's usual run when that's longer.</summary>
    private static double LevelRecoveryMaxKm(PlanParameters p) => !HasLevels(p) ? WorkoutBuilder.UsualRecoveryMaxKm
        : Math.Max(DistanceRulesFor(p.Level).RecoveryMaxKm, Math.Min(DailyRecoveryMaxKm, EverydayKm(p) ?? 0));

    /// <summary>
    /// A version 5 long run outside the marathon, which has its own race-pace ladder: a fast finish every other Build week on
    /// five runs or more, and race pace every other Peak week. Never two weeks running, so there's always an easy one between.
    /// </summary>
    private static SessionType LevelLongRunType(PlanParameters p, PlanProfile profile, WeekContext week) => week switch
    {
        { IsEasier: true } => SessionType.LongRun,
        { Phase: TrainingPhase.Build } when p.RunsPerWeek >= 5 && week.IndexInPhase % 2 == 1 => SessionType.LongRunFastFinish,
        { Phase: TrainingPhase.Peak } when week.IndexInPhase % 2 == 0 =>
            profile.Category is DistanceCategory.FiveK or DistanceCategory.TenK ? SessionType.LongRunFastFinish : SessionType.LongRunRacePace,
        _ => SessionType.LongRun,
    };

    /// <summary>The week's midweek hard sessions, sized to the level and to what the week has room for.</summary>
    /// <param name="openDays">The days that aren't the long run or an ultra's medium-long run.</param>
    /// <param name="openKm">What the week has for those days.</param>
    private static List<PlannedSession> HardSessions(
        PlanParameters p, PlanProfile profile, WorkoutBuilder workouts, WeekLayout layout, WeekContext week, WorkoutRules rules, int openDays, double openKm, bool longRunIsHard)
    {
        var easyStart = p.Experience == Experience.New && week.Phase == TrainingPhase.Base && week.IndexInPhase < NewRunnerEasyWeeks;
        var most = Math.Min(rules.HardDays - (longRunIsHard ? 1 : 0), week.DoseStep < 0 ? 1 : 2);
        if (week.IsEasier || easyStart || most <= 0)
        {
            return [];
        }

        // A long tempo is easier to hold as reps with short jogs, as from version 3.
        var asReps = p.Experience != Experience.Experienced && week.Phase == TrainingPhase.Peak && profile.Category is not (DistanceCategory.FiveK or DistanceCategory.TenK);
        SessionType? Held(SessionType? type) => asReps && type == SessionType.Tempo ? SessionType.CruiseIntervals : type;
        (SessionType First, SessionType? Second) InWeek(int index) => Rotation(week.Phase, profile.Category, index) is var (one, two) ? (Held(one)!.Value, Held(two)) : default;
        var (first, second) = InWeek(week.IndexInPhase);

        var firstDay = week.Start.AddDays(layout.Days.Single(d => d.Role == DayRole.Quality).DayIndex);
        var sooner = WorkoutLevel(p) == TrainingLevel.Hard && week.Phase != TrainingPhase.Taper ? DoseStepProgress : 0;
        var progress = Math.Clamp(week.Progress + sooner + week.DoseStep * DoseStepProgress, 0, 1);

        var secondDay = layout.Days.Where(d => d.Role == DayRole.SecondQuality).Select(d => (int?)d.DayIndex).FirstOrDefault();
        if (most > 1 && second is { } other && secondDay is { } day)
        {
            var one = LevelSession(p, workouts, firstDay, first, week, rules, progress, openKm - (openDays - 1) * MinRunKm);
            var roomKm = openKm - one.DistanceKm - (openDays - 2) * EasyDayLeastKm;
            var two = PracticeFor(p, profile, week, other) is { } practice && workouts.MarathonPractice(week.Start.AddDays(day), practice) is var rehearsed
                    && rehearsed.DistanceKm <= Math.Min(roomKm, rules.ThresholdMaxKm)
                ? rehearsed
                : LevelSession(p, workouts, week.Start.AddDays(day), other, week, rules, progress, roomKm, mostStepsLess: 1);
            if (two.DistanceKm <= roomKm)
            {
                return [one, two];
            }
        }

        // One hard session: the phase's kinds take turns, whichever weeks turn out to have just the one, so none drops out for
        // good. Intervals go first: a short Build may only have the one turn. Never race pace midweek when the long run has it.
        var (even, odd) = (InWeek(0), InWeek(1));
        var kinds = new[] { even.First, odd.First, even.Second, odd.Second }.OfType<SessionType>().Distinct()
            .Where(type => !(longRunIsHard && type == SessionType.RacePace)).OrderByDescending(type => type == SessionType.Intervals).ToList();
        var availableKm = openKm - (openDays - 1) * MinRunKm;
        var only = LevelSession(p, workouts, firstDay, kinds[week.HardTurn % kinds.Count], week, rules, progress, availableKm);
        return week.KeepsFirstHardSession || only.DistanceKm <= availableKm ? [only] : [];
    }

    // Hard running a week can carry, as coaches have it: about a tenth of it at interval pace, a little more at threshold.
    private const double ThresholdShareOfWeek = 0.12;
    private const double IntervalShareOfWeek = 0.10;

    // A session this little over its level's longest gives up some cool-down instead of a rep.
    private const double CoolDownTrimKm = 0.5;

    // How far under the phase's lightest session a small week or an easy level can go. A second session never shrinks that
    // far: the day is better spent on easy running and strides.
    private const int MostStepsLess = 4;

    private static double HardSessionMaxKm(WorkoutRules rules, SessionType type) =>
        type is SessionType.Intervals or SessionType.Fartlek or SessionType.Hills ? rules.SpeedMaxKm : rules.ThresholdMaxKm;

    /// <summary>
    /// The biggest version of a hard session up to this week's dose that its level, the week and the room left allow. The
    /// phase's lightest is always allowed its share of the week; only the level's longest and the room left go under that.
    /// </summary>
    private static PlannedSession LevelSession(
        PlanParameters p, WorkoutBuilder workouts, DateOnly date, SessionType type, WeekContext week, WorkoutRules rules, double progress, double roomKm, int mostStepsLess = MostStepsLess)
    {
        var levelKm = HardSessionMaxKm(rules, type);
        var mostKm = Math.Min(levelKm + CoolDownTrimKm, roomKm);
        var shareKm = week.TargetKm * (type == SessionType.RacePace ? RacePaceShareOfWeek : QualityShareOfWeek);
        bool Suits(PlannedSession s) => s.DistanceKm <= Math.Min(mostKm, shareKm) && s.Shape.WorkZone switch
        {
            PaceZone.Tempo => s.Shape.WorkKm <= week.TargetKm * ThresholdShareOfWeek,
            PaceZone.Interval => s.Shape.WorkKm <= week.TargetKm * IntervalShareOfWeek,
            _ => true,
        };

        var session = workouts.Quality(date, type, week.Phase, progress);
        for (var dose = progress - 0.25; !Suits(session) && dose > -0.25; dose -= 0.25)
        {
            session = workouts.Quality(date, type, week.Phase, Math.Max(0, dose));
        }

        for (var less = 1; less <= mostStepsLess && session.DistanceKm > mostKm; less++)
        {
            session = workouts.Quality(date, type, week.Phase, 0, less);
        }

        return session.DistanceKm > levelKm && session.DistanceKm <= levelKm + CoolDownTrimKm ? workouts.WithLength(session, levelKm) : session;
    }

    // The level's longest or biggest is worth explaining when the plan falls this far short of it.
    private const double NearlyThereShare = 0.9;
    private const double NearlyThereKm = 1;
    private const int MostLevelWarnings = 2;

    /// <summary>What keeps this runner's plan under their level's usual numbers, in plain words. At most two.</summary>
    private static IEnumerable<PlanWarning> LevelWarnings(PlanParameters p, PlanProfile profile, WorkoutBuilder workouts, IReadOnlyList<PlanWeek> weeks, bool saidLowVolume)
    {
        if (!HasLevels(p))
        {
            return [];
        }

        var building = weeks.Where(w => w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak).ToList();
        if (building.Count == 0)
        {
            return [];
        }

        var warnings = new List<PlanWarning>();
        var biggest = building.Max(w => w.PlannedKm);
        var (longestWeek, longest) = building.Select(w => (Week: w, Km: LongestIn(w))).MaxBy(w => w.Km);
        if (p.CurrentWeeklyKm is not > 0)
        {
            warnings.Add(new("start-guessed",
                $"You didn’t say how far you run now, so this starts at about {Whole(building[0].PlannedKm)} km a week. Add your weekly distance for a better fit."));
        }

        var levelKm = LevelPeakKm(p, profile);
        if (!saidLowVolume && biggest < levelKm * NearlyThereShare)
        {
            warnings.Add(new("level-not-reached",
                $"{WithArticleCapital(p.Level)} plan for this race builds to about {Whole(levelKm)} km a week. Adding no more than 10% a week from " +
                $"{Whole(building[0].PlannedKm)} km, yours reaches about {Whole(biggest)} km, with a longest run of {Exact(longest)}."));
        }

        var limit = LongRunLimit(profile, p.Level);
        var inTimeKm = workouts.KmIn(PaceZone.LongRun, limit);
        var levelLongKm = LongestRunKm(profile, p.RaceDistance.Kilometres, p.Level);
        if (inTimeKm < levelLongKm - NearlyThereKm && longest >= RoundDown(inTimeKm) - NearlyThereKm)
        {
            warnings.Add(new("long-run-time-limit",
                $"At your pace, long runs stop at {HoursAndMinutes(limit)}, which is about {Exact(longest)}. Longer than that takes more out of you than it gives back."));
        }
        else if (p.RunsPerWeek < MaxRunsPerWeek && longest < levelLongKm - NearlyThereKm && longest >= longestWeek.PlannedKm * LongRunMaxShareOfWeek - NearlyThereKm)
        {
            warnings.Add(new("long-run-share",
                $"Your longest run stops at {Exact(longest)} so it isn’t more than half your week. Another run day would make room for more."));
        }

        return warnings.Take(MostLevelWarnings);
    }

    private static double LongestIn(PlanWeek week) => week.Sessions.Where(s => WeeklyAssessments.IsLong(s.Type)).Select(s => s.DistanceKm).DefaultIfEmpty().Max();

    private static string Exact(double km) => $"{km.ToString("0.#", CultureInfo.InvariantCulture)} km";

    private static string Whole(double km) => Math.Round(km).ToString("0", CultureInfo.InvariantCulture);

    private static string WithArticleCapital(TrainingLevel level) => level == TrainingLevel.Easy ? "An Easy" : $"A {level}";

    private static string HoursAndMinutes(TimeSpan time) => time.Minutes == 0 ? $"{(int)time.TotalHours} h" : $"{(int)time.TotalHours} h {time.Minutes:00}";
}
