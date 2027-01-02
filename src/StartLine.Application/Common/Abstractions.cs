using Microsoft.EntityFrameworkCore;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Notifications;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;
using StartLine.Domain.Sync;

namespace StartLine.Application.Common;

/// <summary>The signed-in caller, from the validated token only. Never from the request body.</summary>
public interface ICurrentUser
{
    /// <summary>The identity provider's stable id for the user, or null when anonymous.</summary>
    string? Subject { get; }

    string? Email { get; }
}

public interface IApplicationDbContext
{
    DbSet<Runner> Runners { get; }

    DbSet<StartLine.Domain.AiCoach.AiUsageDay> AiUsage { get; }

    DbSet<SavedPlan> SavedPlans { get; }

    DbSet<PrivatePlanImport> PrivatePlanImports { get; }

    DbSet<PreparedPlan> PreparedPlans { get; }

    DbSet<Activity> Activities { get; }

    DbSet<ProviderConnection> ProviderConnections { get; }

    DbSet<SyncJob> SyncJobs { get; }

    DbSet<StartLine.Domain.Shoes.Shoe> Shoes { get; }

    DbSet<StartLine.Domain.Shoes.ShoeAssignment> ShoeAssignments { get; }

    DbSet<SessionCheckIn> SessionCheckIns { get; }

    DbSet<CoachWeek> CoachWeeks { get; }

    DbSet<WeeklyRecapDelivery> WeeklyRecapDeliveries { get; }

    DbSet<PersonalCoachWeek> PersonalCoachWeeks { get; }

    DbSet<WatchExport> WatchExports { get; }

    DbSet<OnboardingDelivery> OnboardingDeliveries { get; }

    DbSet<AnnouncementDelivery> AnnouncementDeliveries { get; }

    DbSet<CoachingDecisionLog> CoachingDecisions { get; }

    DbSet<DailyReadiness> Readiness { get; }

    DbSet<PushSubscription> PushSubscriptions { get; }

    DbSet<NotificationDelivery> NotificationDeliveries { get; }

    DbSet<TickPrompt> TickPrompts { get; }

    DbSet<RunnerPhoto> RunnerPhotos { get; }

    DbSet<Feedback> Feedback { get; }

    DbSet<StartLine.Domain.Journey.RaceResult> RaceResults { get; }

    DbSet<StartLine.Domain.Journey.Achievement> Achievements { get; }

    DbSet<StartLine.Domain.Journey.RecoveryPlan> RecoveryPlans { get; }

    DbSet<StartLine.Domain.Journey.MaintenancePlan> MaintenancePlans { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}

public static class ActivityQueries
{
    /// <summary>
    /// Runs that may be shown: every upload, and synced runs whose cache hasn't lapsed. The sync worker deletes lapsed
    /// copies, but the app can sleep past that moment; this makes sure nothing older than the cache allows is ever read.
    /// </summary>
    public static IQueryable<Activity> Visible(this IQueryable<Activity> activities, DateTimeOffset now) =>
        activities.Where(a => a.CachedUntil == null || a.CachedUntil > now);
}
