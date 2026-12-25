using System.Globalization;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <summary>What the runner said about one run, and what an upload of it measured (never a Strava copy).</summary>
public sealed record AfterRunEvidence(CheckInStatus Status, int? Effort, bool Pain, bool Ill, LegSoreness Soreness, bool Cramps,
    double? DistanceKm, TimeSpan? Duration, DateTimeOffset At)
{
    /// <summary>From an uploaded recording linked to the check-in: distance, moving time and second-half heart-rate drift.</summary>
    public (double Km, TimeSpan Moving, double? DriftPercent)? Upload { get; init; }
}

/// <summary>Quick feedback after a run, from what's on hand. Provisional: the Sunday review decides changes to the plan.</summary>
public sealed record PostRunNote(DateOnly Date, string Session, DateTimeOffset At, IReadOnlyList<string> Lines, string NextWeek);

public static class PostRunFeedback
{
    public const double EasyTooQuickSeconds = 15;
    public const double DriftHigh = 5;

    public static PostRunNote For(PrivateSession session, AfterRunEvidence run, IReadOnlyList<PrivatePace> paces)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(paces);
        var lines = new List<string>();
        lines.Add(run.Status switch
        {
            CheckInStatus.Done => $"Done: {session.Title}.",
            CheckInStatus.CutShort => $"Cut short: {session.Title}.",
            CheckInStatus.SwappedForEasy => $"Run easy instead of {session.Title}.",
            _ => $"Skipped: {session.Title}. Missed runs aren't added back to later weeks.",
        });

        var km = run.Upload?.Km ?? run.DistanceKm;
        if (run.Status != CheckInStatus.Skipped && km is { } done && session.DistanceKm > 0)
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{done:0.#} of {session.DistanceKm:0.#} km."));
        if (run.Effort is { } effort)
            lines.Add(effort >= session.TargetRpe + PersonalCoach.EffortMargin
                ? $"Felt {effort}/10 against {session.TargetRpe}/10 planned: harder than it should have."
                : effort <= session.TargetRpe - PersonalCoach.EffortMargin
                    ? $"Felt {effort}/10 against {session.TargetRpe}/10 planned: easier than planned."
                    : $"Felt {effort}/10, on target.");

        if (run.Upload is { Km: > 0 } upload && upload.Moving > TimeSpan.Zero)
        {
            var pace = upload.Moving.TotalSeconds / upload.Km;
            var easy = paces.FirstOrDefault(p => p.Zone == (WeeklyAssessments.IsLong(session.Type) ? PaceZone.LongRun : PaceZone.Easy));
            if (session.Zone is PaceZone.Easy or PaceZone.LongRun or PaceZone.Recovery && easy is not null
                && pace < easy.FastestSecondsPerKm - EasyTooQuickSeconds)
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"Averaged {PersonalCoach.Clock(pace)}/km, quicker than your easy band ({PersonalCoach.Clock(easy.FastestSecondsPerKm)}–{PersonalCoach.Clock(easy.SlowestSecondsPerKm)}/km). Keep easy days easy."));
            if (upload.DriftPercent > DriftHigh && WeeklyAssessments.IsLong(session.Type))
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"Heart rate drifted {upload.DriftPercent:0}% in the second half."));
        }

        if (run.Pain) lines.Add("You reported pain that changed your running.");
        if (run.Ill) lines.Add("You said you were ill.");
        if (run.Soreness != LegSoreness.None) lines.Add(run.Soreness == LegSoreness.Heavy ? "Heavy leg soreness." : "Some leg soreness.");
        if (run.Cramps) lines.Add("You had cramps. They're noted for the long-run review, not treated as a salt problem.");

        var harder = run.Effort is { } e && e >= session.TargetRpe + PersonalCoach.EffortMargin;
        var next = run.Pain || run.Ill
            ? "Increases are paused: next week will hold or ease, and any recommendation that adds training is withdrawn."
            : harder || run.Soreness == LegSoreness.Heavy
                ? "Nothing changes yet. One more run like this before Sunday and the coach holds or eases next week."
                : "Nothing changes yet. Sunday's review looks at the whole week.";
        return new PostRunNote(session.Date, session.Title, run.At, lines, next);
    }
}
