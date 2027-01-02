using StartLine.Domain.Common;

namespace StartLine.Domain.Coaching;

public enum PersonalCoachWeekStatus
{
    /// <summary>Claimed by one app instance and being worked on.</summary>
    Reviewing,

    Done,

    /// <summary>Failed (Garmin down, say); retried later the same morning, up to <see cref="PersonalCoachWeek.MaxAttempts"/>.</summary>
    Failed,
}

/// <summary>
/// One week's personal coach review. The row is claimed before the work (unique per runner and week), so a week is
/// reviewed once however many app instances run the worker, and the review is kept to show on Home.
/// </summary>
public sealed class PersonalCoachWeek
{
    public const int MaxAttempts = 4;
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(30);

    private PersonalCoachWeek()
    {
    }

    public Guid Id { get; private set; }

    public Guid RunnerId { get; private set; }

    public DateOnly WeekStart { get; private set; }

    public PersonalCoachWeekStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public Guid? SavedPlanId { get; private set; }

    public PersonalWeekReview? Review { get; private set; }

    public DateTimeOffset ClaimedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public bool CanRetryAt(DateTimeOffset now) => Attempts < MaxAttempts
        && (Status == PersonalCoachWeekStatus.Failed || (Status == PersonalCoachWeekStatus.Reviewing && ClaimedAt <= now - ClaimLease));

    public static PersonalCoachWeek Claim(Guid runnerId, DateOnly weekStart, DateTimeOffset now)
    {
        if (runnerId == Guid.Empty) throw new DomainException("A coach week belongs to a runner.");
        if (weekStart.DayOfWeek != DayOfWeek.Monday) throw new DomainException("A coach week starts on a Monday.");
        return new PersonalCoachWeek
        {
            Id = Guid.NewGuid(),
            RunnerId = runnerId,
            WeekStart = weekStart,
            Status = PersonalCoachWeekStatus.Reviewing,
            Attempts = 1,
            ClaimedAt = now,
        };
    }

    public void Complete(Guid savedPlanId, PersonalWeekReview review, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(review);
        SavedPlanId = savedPlanId;
        Review = review;
        Status = PersonalCoachWeekStatus.Done;
        CompletedAt = now;
    }

    public void Failed() => Status = PersonalCoachWeekStatus.Failed;

    /// <summary>
    /// The plan changed only in days before the week this suggestion is for (a run put on the day it was done), so it still
    /// stands for the plan as it is now.
    /// </summary>
    public bool StillStands(string before, string after, DateOnly lastDay)
    {
        if (Review is not { Suggestion: CoachSuggestionStatus.Pending } review || review.Change.PlanStamp != before || lastDay >= review.TargetWeek) return false;
        Review = review with { Change = review.Change with { PlanStamp = after } };
        return true;
    }

    /// <summary>The runner's answer to the review's suggestion. Answered once; changing the plan is the caller's job.</summary>
    /// <param name="applied">What of a weekly recommendation was really applied, when its day had come for some of it.</param>
    public void Answer(bool accept, DateTimeOffset now, WeeklyProposal? applied = null, string? summary = null)
    {
        if (Status != PersonalCoachWeekStatus.Done || Review is not { Suggestion: CoachSuggestionStatus.Pending } review)
            throw new DomainException("There is no open suggestion for this week.");
        Review = review with { Suggestion = accept ? CoachSuggestionStatus.Accepted : CoachSuggestionStatus.Declined, SuggestionAnsweredAt = now };
        if (accept && applied is not null)
            Review = Review with { Proposal = applied, Change = Review.Change with { Summary = summary ?? review.Change.Summary } };
    }
}
