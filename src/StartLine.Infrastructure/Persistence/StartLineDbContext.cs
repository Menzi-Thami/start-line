using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Notifications;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;
using StartLine.Domain.Sync;

namespace StartLine.Infrastructure.Persistence;

public sealed class StartLineDbContext(DbContextOptions<StartLineDbContext> options) : DbContext(options), IApplicationDbContext, IDataProtectionKeyContext
{
    public DbSet<Runner> Runners => Set<Runner>();

    public DbSet<StartLine.Domain.AiCoach.AiUsageDay> AiUsage => Set<StartLine.Domain.AiCoach.AiUsageDay>();

    public DbSet<SavedPlan> SavedPlans => Set<SavedPlan>();

    public DbSet<PrivatePlanImport> PrivatePlanImports => Set<PrivatePlanImport>();

    public DbSet<PreparedPlan> PreparedPlans => Set<PreparedPlan>();

    public DbSet<Activity> Activities => Set<Activity>();

    public DbSet<ProviderConnection> ProviderConnections => Set<ProviderConnection>();

    public DbSet<SyncJob> SyncJobs => Set<SyncJob>();

    public DbSet<StartLine.Domain.Shoes.Shoe> Shoes => Set<StartLine.Domain.Shoes.Shoe>();

    public DbSet<StartLine.Domain.Shoes.ShoeAssignment> ShoeAssignments => Set<StartLine.Domain.Shoes.ShoeAssignment>();

    public DbSet<SessionCheckIn> SessionCheckIns => Set<SessionCheckIn>();

    public DbSet<CoachWeek> CoachWeeks => Set<CoachWeek>();

    public DbSet<WeeklyRecapDelivery> WeeklyRecapDeliveries => Set<WeeklyRecapDelivery>();

    public DbSet<PersonalCoachWeek> PersonalCoachWeeks => Set<PersonalCoachWeek>();

    public DbSet<WatchExport> WatchExports => Set<WatchExport>();

    public DbSet<OnboardingDelivery> OnboardingDeliveries => Set<OnboardingDelivery>();

    public DbSet<AnnouncementDelivery> AnnouncementDeliveries => Set<AnnouncementDelivery>();

    public DbSet<CoachingDecisionLog> CoachingDecisions => Set<CoachingDecisionLog>();

    public DbSet<DailyReadiness> Readiness => Set<DailyReadiness>();

    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();

    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();

    public DbSet<TickPrompt> TickPrompts => Set<TickPrompt>();

    public DbSet<RunnerPhoto> RunnerPhotos => Set<RunnerPhoto>();

    public DbSet<Feedback> Feedback => Set<Feedback>();

    public DbSet<StartLine.Domain.Journey.RaceResult> RaceResults => Set<StartLine.Domain.Journey.RaceResult>();

    public DbSet<StartLine.Domain.Journey.Achievement> Achievements => Set<StartLine.Domain.Journey.Achievement>();

    public DbSet<StartLine.Domain.Journey.RecoveryPlan> RecoveryPlans => Set<StartLine.Domain.Journey.RecoveryPlan>();

    public DbSet<StartLine.Domain.Journey.MaintenancePlan> MaintenancePlans => Set<StartLine.Domain.Journey.MaintenancePlan>();

    /// <summary>The searchable race catalogue (read by the race sync only).</summary>
    public DbSet<Races.CatalogueRace> CatalogueRaces => Set<Races.CatalogueRace>();

    /// <summary>The Data Protection key ring that encrypts Strava tokens. Wrapped by Key Vault in Azure.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(StartLineDbContext).Assembly);
    }
}
