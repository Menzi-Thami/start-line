namespace StartLine.Domain.Coaching;

/// <summary>
/// Strong weeks in a row, which is what a step up or a faster goal has to be earned with. A planned lighter week run as
/// planned neither counts nor breaks the row: most plans have one every third or fourth week, and it holds nothing hard to
/// be strong at. A week nobody reviewed always breaks it.
/// </summary>
public static class StrongWeeks
{
    public const int Needed = 3;

    public static bool Enough(IEnumerable<CoachDecision> calls) => InARow(calls) >= Needed;

    /// <summary>How many strong weeks lead up to the latest call. None when the latest call isn't a strong one.</summary>
    public static int InARow(IEnumerable<CoachDecision> calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        var strong = 0;
        DateOnly? next = null;
        foreach (var call in calls.OrderByDescending(c => c.WeekStart))
        {
            if (next is { } expected && call.WeekStart != expected) break;
            if (call.Verdict == CoachVerdict.Thriving) strong++;
            else if (strong == 0 || !IsLighterWeek(call)) break;
            next = call.WeekStart.AddDays(-7);
        }

        return strong;
    }

    public static bool IsLighterWeek(CoachDecision call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call.Verdict == CoachVerdict.OnTrack && call.Reasons.Contains(CoachReason.LighterWeekDone);
    }
}
