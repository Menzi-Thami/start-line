using StartLine.Domain.Coaching;
using StartLine.Domain.Common;

namespace StartLine.Domain.Plans;

/// <summary>The days a runner wants to run on, picked when they open a private plan that lets them.</summary>
public sealed record PrivateDays(IReadOnlyList<DayOfWeek> RunDays, DayOfWeek LongRunDay);

/// <summary>
/// Puts a private plan's runs on the runner's own days. Only dates change, and a run never leaves its week. Weeks with a race
/// or an event, and the week after an event, keep their dates: they are written around it. Gym stays where it is.
/// </summary>
public static class PrivateDayChoice
{
    // Out of order is better than a hard run next to the long one, and the nearest day is better than one further away.
    private const int BesideTheLongRun = 20;
    private const int OutOfOrder = 5;

    /// <param name="from">The first day of the plan. A week it starts part-way through keeps its dates.</param>
    public static PrivatePrescription Apply(PrivatePrescription prescription, PrivateDays days, DateOnly from)
    {
        ArgumentNullException.ThrowIfNull(prescription);
        ArgumentNullException.ThrowIfNull(days);
        var runDays = (days.RunDays ?? []).Where(Enum.IsDefined).Distinct().ToList();
        if (!runDays.Contains(days.LongRunDay)) throw new DomainException("Choose your long run day as one of your running days.");

        var weeks = prescription.Sessions.Where(s => s.Type != SessionType.Strength).GroupBy(s => MondayOf(s.Date)).OrderBy(w => w.Key)
            .Select(w => (Monday: w.Key, Runs: w.OrderBy(s => s.Date).ToList())).ToList();
        var events = weeks.Where(w => w.Runs.Any(s => s.Event == true)).Select(w => w.Monday).ToHashSet();
        bool Kept((DateOnly Monday, List<PrivateSession> Runs) week) => week.Monday < from || events.Contains(week.Monday)
            || events.Contains(week.Monday.AddDays(-7)) || week.Runs.Any(s => s.Type == SessionType.Race);

        var most = weeks.Where(w => !Kept(w)).Select(w => w.Runs.Count).DefaultIfEmpty().Max();
        if (runDays.Count < most) throw new DomainException($"This plan has up to {most} runs a week. Choose at least {most} running days.");

        var placed = new Dictionary<Guid, DateOnly>();
        DateOnly? lastHard = null;
        foreach (var (week, index) in weeks.Select((w, i) => (w, i)))
        {
            if (!Kept(week))
            {
                var nextHard = index + 1 < weeks.Count && Kept(weeks[index + 1]) ? weeks[index + 1].Runs.Where(PrivatePrescription.IsHard).Select(s => (DateOnly?)s.Date).FirstOrDefault() : null;
                var dates = Best(week.Runs, [.. runDays.Select(d => week.Monday.AddDays(((int)d + 6) % 7)).Order()], days.LongRunDay, lastHard, nextHard)
                    ?? throw new DomainException("Those days would put two hard runs next to each other. Spread your running days out a little more.");
                foreach (var (run, date) in week.Runs.Zip(dates)) placed[run.Id] = date;
            }

            lastHard = week.Runs.Where(PrivatePrescription.IsHard).Select(s => (DateOnly?)placed.GetValueOrDefault(s.Id, s.Date)).Max() ?? lastHard;
        }

        return prescription with { Sessions = [.. prescription.Sessions.Select(s => placed.TryGetValue(s.Id, out var date) ? s with { Date = date } : s)] };
    }

    /// <summary>The best date for each run, in the order the runs are given, or null when no arrangement is safe.</summary>
    private static DateOnly[]? Best(List<PrivateSession> runs, List<DateOnly> free, DayOfWeek longRunDay, DateOnly? hardBefore, DateOnly? hardAfter)
    {
        var longest = runs.Where(s => WeeklyAssessments.IsLong(s.Type)).MaxBy(s => s.DistanceKm);
        var at = new DateOnly[runs.Count];
        DateOnly[]? best = null;
        var least = int.MaxValue;
        Place(0);
        return best;

        void Place(int i)
        {
            if (i == runs.Count)
            {
                if (Cost() is { } cost && cost < least) (best, least) = ([.. at], cost);
                return;
            }

            foreach (var date in free)
            {
                if (at.AsSpan(0, i).Contains(date) || runs[i] == longest != (longest is not null && date.DayOfWeek == longRunDay)) continue;
                at[i] = date;
                Place(i + 1);
            }
        }

        int? Cost()
        {
            var cost = 0;
            for (var i = 0; i < runs.Count; i++)
            {
                cost += Math.Abs(at[i].DayNumber - runs[i].Date.DayNumber);
                var hard = PrivatePrescription.IsHard(runs[i]);
                if (hard && (NextTo(at[i], hardBefore) || NextTo(at[i], hardAfter))) return null;
                for (var j = i + 1; j < runs.Count; j++)
                {
                    if (at[j] < at[i]) cost += OutOfOrder;
                    if (!NextTo(at[i], at[j])) continue;
                    var other = PrivatePrescription.IsHard(runs[j]);
                    if (hard && other) return null;
                    if (hard && runs[j] == longest || other && runs[i] == longest) cost += BesideTheLongRun;
                }
            }

            return cost;
        }
    }

    private static bool NextTo(DateOnly a, DateOnly? b) => b is { } other && Math.Abs(a.DayNumber - other.DayNumber) == 1;

    private static DateOnly MondayOf(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
}
