using StartLine.Domain.Coaching;

namespace StartLine.Application.Features.Coaching;

public sealed record CoachFocusDto(string Tip, bool Assisted);

public interface ICoachFocus
{
    /// <summary>Whether a tip may be chosen by the managed provider. Without its key every tip is Taperday's own and nothing leaves the server.</summary>
    bool UsesProvider { get; }

    Task<CoachFocusDto> ExplainAsync(CoachingProposalDto proposal, CancellationToken cancellationToken);
}

/// <summary>Only these reviewed sentences can be shown. The provider may rank them, never write a workout.</summary>
public static class WeeklyFocus
{
    public static string[] Options(CoachingProposalDto proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (!proposal.CanApply || proposal.UnsupportedReason is not null || proposal.Review is not { } week ||
            proposal.Proposed.Coaching?.LastOrDefault(c => c.WeekStart == week.TargetWeek) is not { } call)
            return [];
        if (call.Verdict == CoachVerdict.Hurting || week.Recovery == RecoveryReadiness.Unwell)
            return ["Give recovery priority. Leave missed sessions behind and reassess before returning to training."];
        if (week.MissingCheckIns > 0 || week.UnknownDistances > 0 || call.Verdict == CoachVerdict.NotEnoughToGoOn)
            return ["Fill in missing runs and distances so the coach can judge your workload."];
        if (call.Verdict == CoachVerdict.Struggling || week.Recovery == RecoveryReadiness.Tired || call.Reasons.Contains(CoachReason.Niggles))
            return ["Leave missed kilometres behind. Check how you feel before your next demanding session."];
        if (call.Reasons.Contains(CoachReason.RecoveryWeek))
            return ["Keep the easier week intact so you can absorb the work you’ve done."];
        List<string> tips = ["Keep easy runs within their prescribed range so you have energy for the key sessions."];
        if (week.Skipped > 0) tips.Add("Resume with the next scheduled session. Catching up can bunch hard days together.");
        if (week.Substitutions > 0) tips.Add("Log what you actually ran. A changed session can explain why this week felt different.");
        if (call.DoseStep > 0) tips.Add("The workout already adds work. Stick to the prescribed pace through the final repeat.");
        if (call.Reasons.Contains(CoachReason.BuildingConsistency)) tips.Add("Keep logging your distances and recovery. Progression needs three strong weeks in a row.");
        if (call.Reasons.Contains(CoachReason.OneDemandAtATime)) tips.Add("Let one part of training get harder at a time. Keep the rest steady.");
        if (call.Verdict == CoachVerdict.Thriving) tips.Add("Check how evenly you finish your longer runs before considering a faster race goal.");
        return [.. tips];
    }
}
