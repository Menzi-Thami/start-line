using System.Globalization;
using StartLine.Domain.Plans;

namespace StartLine.Domain.Coaching;

/// <summary>
/// Next week in the block it belongs to: the four weeks the runner really ran and the four the plan has written. It only
/// ever asks for less next week. What the plan writes after that stays as it is and is looked at again each Sunday.
/// </summary>
public static class TrainingBlock
{
    public const int Weeks = 4;

    /// <summary>A written week may be this much above the biggest of the last four before it's a jump.</summary>
    public const double JumpFrom = 1.20;

    private const double Growth = 1.10;

    // A week whose easy and long runs were cut by 15% comes out about 10% shorter, and that has to count as a lighter one.
    private const double StillBuilding = 0.93;
    private const double WrittenLighter = 0.85;

    /// <summary>Recorded running in each of the last four weeks, oldest first. Null when a week has none: missing is unknown, not rest.</summary>
    public static IReadOnlyList<double>? Recent(WeeklyEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        var runs = WeeklyAssessments.Deduplicate(evidence.Runs);
        var weeks = Enumerable.Range(1, Weeks).Reverse().Select(k => evidence.ForWeek.AddDays(-7 * k))
            .Select(monday => Math.Round(runs.Where(r => r.Date >= monday && r.Date < monday.AddDays(7)).Sum(r => r.Kilometres), 1)).ToList();
        return weeks.All(km => km > 0) ? weeks : null;
    }

    /// <summary>
    /// How much of next week's easy and long running to keep when the plan has run ahead of the runner. Null when it hasn't,
    /// in a written lighter week, or close to the race, where the plan is already coming down.
    /// </summary>
    public static double? JumpFactor(WeeklyEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (evidence.PlannedCutback || evidence.HasEvent(evidence.ForWeek) || Tapers(evidence, evidence.ForWeek) || Recent(evidence) is not { } recent) return null;
        var (written, most) = (WeeklyPlanner.WeekKm(evidence.Plan, evidence.ForWeek), recent.Max() * JumpFrom);
        return written > most + 0.5 ? Math.Clamp(Math.Floor(most / written * 100) / 100, PersonalCoach.LightestWeek, 0.99) : null;
    }

    /// <summary>
    /// Three building weeks behind the runner, none of them lighter, and none written for next week or the one after. It goes
    /// by what was run, so a plan whose own lighter week was missed or moved still gets one.
    /// </summary>
    public static bool LighterWeekDue(WeeklyEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (evidence.AsWritten || Tapers(evidence, evidence.ForWeek.AddDays(7)) || Recent(evidence) is not { } recent) return false;
        if (evidence.Reviews.Any(r => r is { Suggestion: CoachSuggestionStatus.Accepted, Proposal: { } eased } && eased.WeekKmAfter < eased.WeekKmBefore * StillBuilding
            && r.TargetWeek >= evidence.ForWeek.AddDays(-7 * (Weeks - 1)) && r.TargetWeek < evidence.ForWeek)) return false;
        var (next, after) = (WeeklyPlanner.WeekKm(evidence.Plan, evidence.ForWeek), WeeklyPlanner.WeekKm(evidence.Plan, evidence.ForWeek.AddDays(7)));
        return Enumerable.Range(1, Weeks - 1).All(i => recent[i] >= recent.Take(i).Max() * StillBuilding) && recent.Skip(1).Max() >= recent[0] * Growth
            && next >= recent[^1] * 0.9 && after >= next * WrittenLighter;
    }

    /// <summary>One line when a later week is out of reach of 10% a week from here, so it isn't a surprise when it comes. Null otherwise.</summary>
    public static string? Outlook(WeeklyEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (Recent(evidence) is not { } recent) return null;
        var reach = recent.Max() * Growth;
        for (var week = 1; week < Weeks; week++)
        {
            var monday = evidence.ForWeek.AddDays(7 * week);
            if (Tapers(evidence, monday)) return null;
            reach *= Growth;
            var written = WeeklyPlanner.WeekKm(evidence.Plan, monday);
            if (written > reach * 1.05 && !evidence.HasEvent(monday))
                return string.Create(CultureInfo.InvariantCulture,
                    $"Further ahead, the plan asks for {written:0} km in the week of {monday:d MMM}. Adding 10% a week from your {recent.Max():0} km gets you to about {reach:0} km by then, so expect lighter suggestions unless your weeks catch up.");
        }

        return null;
    }

    private static bool Tapers(WeeklyEvidence evidence, DateOnly monday) => evidence.Race.Date.DayNumber - monday.DayNumber < WeeklyProposalRules.TaperDays;
}
