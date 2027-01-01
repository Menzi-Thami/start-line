using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Notifications;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;
using StartLine.Domain.Sync;

namespace StartLine.Infrastructure.Persistence;

internal sealed class RunnerConfiguration : IEntityTypeConfiguration<Runner>
{
    public void Configure(EntityTypeBuilder<Runner> builder)
    {
        builder.ToTable("Runners");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.IdentitySubject).HasMaxLength(128).IsRequired();
        builder.HasIndex(r => r.IdentitySubject).IsUnique();
        builder.Property(r => r.Email).HasMaxLength(Runner.MaxEmailLength);
        builder.Property(r => r.DisplayName).HasMaxLength(Runner.MaxNameLength).IsRequired();
        builder.Property(r => r.TimeZone).HasMaxLength(Runner.MaxTimeZoneLength).IsRequired();
        builder.Property(r => r.BeginnerProgressJson).HasColumnType("nvarchar(max)");
        builder.Property(r => r.Units).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.PrivacyNoticeVersion).HasMaxLength(32).IsRequired();
        // The calendar feed finds its runner by this secret alone. A concurrency token too, so two first requests at
        // once can't each hand out a link when only the last one saved would work.
        builder.Property(r => r.CalendarToken).HasMaxLength(Runner.MaxCalendarTokenLength).IsUnicode(false).IsConcurrencyToken();
        builder.HasIndex(r => r.CalendarToken).IsUnique().HasFilter("[CalendarToken] IS NOT NULL");
        builder.HasMany<SavedPlan>().WithOne().HasForeignKey(p => p.RunnerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany<Activity>().WithOne().HasForeignKey(a => a.RunnerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany<ProviderConnection>().WithOne().HasForeignKey(c => c.RunnerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany<SyncJob>().WithOne().HasForeignKey(j => j.RunnerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany<PushSubscription>().WithOne().HasForeignKey(s => s.RunnerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany<StartLine.Domain.AiCoach.AiUsageDay>().WithOne().HasForeignKey(u => u.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>Counts only: one row per runner per UTC day of AI coach use, gone with the account.</summary>
internal sealed class AiUsageDayConfiguration : IEntityTypeConfiguration<StartLine.Domain.AiCoach.AiUsageDay>
{
    public void Configure(EntityTypeBuilder<StartLine.Domain.AiCoach.AiUsageDay> builder)
    {
        builder.ToTable("AiUsageDays");
        builder.HasKey(u => new { u.RunnerId, u.Day });
        builder.HasIndex(u => u.Day);
    }
}

internal sealed class SavedPlanConfiguration : IEntityTypeConfiguration<SavedPlan>
{
    // Days are stored as a 7-bit mask: compact, and one column instead of a child table.
    private static readonly ValueConverter<IReadOnlyList<DayOfWeek>, int> DaysAsMask = new(
        days => days.Aggregate(0, (mask, day) => mask | (1 << (int)day)),
        mask => Enumerable.Range(0, 7).Where(bit => (mask & (1 << bit)) != 0).Select(bit => (DayOfWeek)bit).ToList());

    private static readonly ValueComparer<IReadOnlyList<DayOfWeek>> DaysComparer = new(
        (a, b) => a != null && b != null && a.SequenceEqual(b),
        days => days.Aggregate(0, (hash, day) => HashCode.Combine(hash, day)),
        days => days.ToList());

    public void Configure(EntityTypeBuilder<SavedPlan> builder)
    {
        builder.ToTable("SavedPlans");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Name).HasMaxLength(SavedPlan.MaxNameLength).IsRequired();
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.Version).IsRowVersion();
        PastTrainingJson.Property(builder.Property(p => p.Past));
        PastTrainingJson.Property(builder.Property(p => p.RanElsewhere).HasDefaultValueSql("N'[]'"));
        PrivatePlanJson.Property(builder.Property(p => p.Breaks).HasDefaultValueSql("N'[]'"));
        builder.Property(p => p.RaceAim).HasColumnName("RaceAimSeconds")
            .HasConversion(t => t.HasValue ? (long?)t.Value.TotalSeconds : null, s => s.HasValue ? TimeSpan.FromSeconds(s.Value) : null);
        builder.Property(p => p.DeclinedGoal).HasColumnName("DeclinedGoalSeconds")
            .HasConversion(t => t.HasValue ? (long?)t.Value.TotalSeconds : null, s => s.HasValue ? TimeSpan.FromSeconds(s.Value) : null);
        PrivatePlanJson.Property(builder.Property(p => p.Prescription));
        builder.Ignore(p => p.PrescriptionAsRun);
        PrivatePlanJson.Property(builder.Property(p => p.GymCompletions).HasDefaultValueSql("N'[]'"));
        PrivatePlanJson.Property(builder.Property(p => p.GymMoves).HasDefaultValueSql("N'[]'"));
        PrivatePlanJson.Property(builder.Property(p => p.PrescriptionChanges).HasDefaultValueSql("N'[]'"));
        PrivatePlanJson.Property(builder.Property(p => p.PilotConsent).HasDefaultValueSql("N'{\"AssistantAccess\":false,\"AutoEase\":false}'"));
        PrivatePlanJson.Property(builder.Property(p => p.PilotRecordingFeedback).HasDefaultValueSql("N'[]'"));
        PrivatePlanJson.Property(builder.Property(p => p.PilotBenchmarks).HasDefaultValueSql("N'[]'"));
        PrivatePlanJson.Property(builder.Property(p => p.PilotRevisions).HasDefaultValueSql("N'[]'"));
        PrivatePlanJson.Property(builder.Property(p => p.PilotWrittenPrescription));
        PrivatePlanJson.Property(builder.Property(p => p.GoalTraining));
        builder.Property(p => p.Adjustments).HasConversion(
            changes => JsonSerializer.Serialize(changes, (JsonSerializerOptions?)null),
            json => JsonSerializer.Deserialize<IReadOnlyList<SessionRevision>>(json, (JsonSerializerOptions?)null)!)
            .HasDefaultValueSql("N'[]'").Metadata.SetValueComparer(new ValueComparer<IReadOnlyList<SessionRevision>>(
                (a, b) => a != null && b != null && a.SequenceEqual(b),
                changes => changes.Aggregate(0, (hash, change) => HashCode.Combine(hash, change)), changes => changes.ToList()));
        builder.HasIndex(p => new { p.RunnerId, p.Status, p.UpdatedAt });
        // One current plan per runner, whatever the application does.
        builder.HasIndex(p => p.RunnerId).IsUnique().HasFilter("[Status] = 'Active'").HasDatabaseName("IX_SavedPlans_OneActivePerRunner");

        builder.ComplexProperty(p => p.Inputs, inputs =>
        {
            inputs.Property(i => i.RaceSlug).HasColumnName("RaceSlug").HasMaxLength(100);
            inputs.Property(i => i.RaceName).HasColumnName("RaceName").HasMaxLength(120);
            inputs.Property(i => i.DistanceKm).HasColumnName("DistanceKm");
            inputs.Property(i => i.RaceDate).HasColumnName("RaceDate");
            inputs.Ignore(i => i.HasRaceSnapshot);
            // SQL `time` stops at 24 hours; ultra goals don't, so goals are stored as seconds.
            inputs.Property(i => i.GoalTime).HasColumnName("GoalSeconds")
                .HasConversion(t => (long)t.TotalSeconds, s => TimeSpan.FromSeconds(s));
            inputs.Property(i => i.RunDays).HasColumnName("RunDays").HasConversion(DaysAsMask, DaysComparer);
            inputs.Property(i => i.LongRunDay).HasColumnName("LongRunDay").HasConversion<string>().HasMaxLength(16);
            inputs.Property(i => i.CurrentWeeklyKm).HasColumnName("CurrentWeeklyKm");
            inputs.Property(i => i.Experience).HasColumnName("Experience").HasConversion<string>().HasMaxLength(16);
            inputs.Property(i => i.StrengthDays).HasColumnName("StrengthDays").HasConversion(DaysAsMask, DaysComparer);
            inputs.Property(i => i.PlanFrom).HasColumnName("PlanFrom");
            inputs.Property(i => i.ReplanFrom).HasColumnName("ReplanFrom");
            inputs.Property(i => i.Setback).HasColumnName("Setback").HasConversion<string>().HasMaxLength(16);
            inputs.Property(i => i.RecentWeeklyKm).HasColumnName("RecentWeeklyKm");
            // Rows saved before the version stamp are version 1: they keep the shape they were built with.
            inputs.Property(i => i.GeneratorVersion).HasColumnName("GeneratorVersion").HasDefaultValue(TrainingPlanGenerator.OriginalVersion);
            inputs.Property(i => i.StartOn).HasColumnName("StartOn");
            // Null is Auto: every plan saved before run/walk, and every plan that left it to the goal.
            inputs.Property(i => i.RunWalk).HasColumnName("RunWalk").HasConversion<string>().HasMaxLength(8);
            inputs.Property(i => i.RecentResultKm).HasColumnName("RecentResultKm");
            inputs.Property(i => i.RecentResultTime).HasColumnName("RecentResultSeconds")
                .HasConversion(t => t.HasValue ? (long?)t.Value.TotalSeconds : null, s => s.HasValue ? TimeSpan.FromSeconds(s.Value) : null);
            inputs.Property(i => i.RecentResultDate).HasColumnName("RecentResultDate");
            inputs.Property(i => i.ReplanGoal).HasColumnName("ReplanGoalSeconds")
                .HasConversion(t => t.HasValue ? (long?)t.Value.TotalSeconds : null, s => s.HasValue ? TimeSpan.FromSeconds(s.Value) : null);
            // Null for every plan before version 5, which has no level.
            inputs.Property(i => i.Level).HasColumnName("Level").HasConversion<string>().HasMaxLength(8);
            inputs.Property(i => i.Workouts).HasColumnName("Workouts").HasConversion<string>().HasMaxLength(8);
            inputs.Property(i => i.LevelFrom).HasColumnName("LevelFrom");
            inputs.Property(i => i.LevelFromKm).HasColumnName("LevelFromKm");
            inputs.Property(i => i.LevelFromLongKm).HasColumnName("LevelFromLongKm");
        });
    }
}

internal sealed class ActivityConfiguration : IEntityTypeConfiguration<Activity>
{
    // SQL `time` stops at 24 hours and multi-day ultras don't, so durations are stored as seconds.
    private static readonly ValueConverter<TimeSpan, double> Seconds = new(t => t.TotalSeconds, s => TimeSpan.FromSeconds(s));

    public void Configure(EntityTypeBuilder<Activity> builder)
    {
        builder.ToTable("Activities");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        // One record per run: the same start time from the same runner is the same run, uploaded or synced.
        builder.HasIndex(a => new { a.RunnerId, a.StartedAt }).IsUnique();
        builder.Property(a => a.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(a => a.Source).HasConversion<string>().HasMaxLength(16).HasDefaultValue(ActivitySource.Upload).HasSentinel(ActivitySource.Upload);
        builder.Property(a => a.ExternalId).HasMaxLength(ActivityOrigin.MaxExternalIdLength);
        builder.Property(a => a.Format).HasConversion<string>().HasMaxLength(8);
        builder.Property(a => a.FileName).HasMaxLength(ActivityOrigin.MaxFileNameLength);
        builder.Ignore(a => a.FetchedAt);
        builder.HasIndex(a => new { a.RunnerId, a.Source, a.ExternalId });
        // The sync worker looks for lapsed copies on every pass.
        builder.HasIndex(a => a.CachedUntil).HasFilter("[CachedUntil] IS NOT NULL");
        builder.Property(a => a.MovingTime).HasColumnName("MovingSeconds").HasConversion(Seconds);
        builder.Property(a => a.ElapsedTime).HasColumnName("ElapsedSeconds").HasConversion(Seconds);

        builder.ComplexProperty(a => a.Halves, halves =>
        {
            halves.Property(h => h.HalfMetres).HasColumnName("HalfMetres");
            halves.Property(h => h.FirstHalf).HasColumnName("FirstHalfSeconds").HasConversion(Seconds);
            halves.Property(h => h.SecondHalf).HasColumnName("SecondHalfSeconds").HasConversion(Seconds);
        });

        builder.Property(a => a.WorkoutExecution).HasColumnName("WorkoutExecution")
            .HasConversion(
                value => value == null ? null : JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
                value => value == null ? null : JsonSerializer.Deserialize<WorkoutExecution>(value, (JsonSerializerOptions?)null));

        builder.Property(a => a.PaceBlocks).HasColumnName("PaceBlocks")
            .HasConversion(
                value => value == null ? null : JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
                value => value == null ? null : JsonSerializer.Deserialize<List<PaceBlock>>(value, (JsonSerializerOptions?)null),
                new ValueComparer<IReadOnlyList<PaceBlock>?>(
                    (a, b) => a == null ? b == null : b != null && a.SequenceEqual(b),
                    blocks => blocks == null ? 0 : blocks.Aggregate(0, (hash, b) => HashCode.Combine(hash, b)),
                    blocks => blocks == null ? null : blocks.ToList()));

        builder.ComplexProperty(a => a.PlannedSession, planned =>
        {
            planned.Ignore(p => p.Steps);
            planned.Property(p => p.PlanName).HasColumnName("PlannedPlanName").HasMaxLength(PlannedSessionMatch.MaxPlanNameLength);
            planned.Property(p => p.SessionType).HasColumnName("PlannedSessionType").HasConversion<string>().HasMaxLength(32);
            planned.Property(p => p.Title).HasColumnName("PlannedTitle").HasMaxLength(PlannedSessionMatch.MaxTitleLength);
            planned.Property(p => p.DistanceKm).HasColumnName("PlannedDistanceKm");
            planned.Property(p => p.FastestPaceSecondsPerKm).HasColumnName("PlannedFastestPace");
            planned.Property(p => p.SlowestPaceSecondsPerKm).HasColumnName("PlannedSlowestPace");
            planned.Property(p => p.Zone).HasColumnName("PlannedZone").HasConversion<string>().HasMaxLength(16);
            planned.Property(p => p.Shape).HasColumnName("PlannedShape").HasConversion<string>().HasMaxLength(16);
            planned.Property(p => p.WorkKm).HasColumnName("PlannedWorkKm");
            planned.Property(p => p.WorkZone).HasColumnName("PlannedWorkZone").HasConversion<string>().HasMaxLength(16);
            planned.Property(p => p.WorkFastestPaceSecondsPerKm).HasColumnName("PlannedWorkFastestPace");
            planned.Property(p => p.WorkSlowestPaceSecondsPerKm).HasColumnName("PlannedWorkSlowestPace");
            planned.Property(p => p.RepMetres).HasColumnName("PlannedRepMetres");
            planned.Property(p => p.EasyFastestPaceSecondsPerKm).HasColumnName("PlannedEasyFastestPace");
            planned.Property(p => p.EasySlowestPaceSecondsPerKm).HasColumnName("PlannedEasySlowestPace");
            planned.Property(p => p.GoalPaceSecondsPerKm).HasColumnName("PlannedGoalPace");
            planned.Property(p => p.NextTitle).HasColumnName("PlannedNextTitle").HasMaxLength(PlannedSessionMatch.MaxTitleLength);
            planned.Property(p => p.NextDate).HasColumnName("PlannedNextDate");
        });

        builder.ComplexProperty(a => a.Work, work =>
        {
            work.Property(w => w.StartMetres).HasColumnName("WorkStartMetres");
            work.Property(w => w.Metres).HasColumnName("WorkMetres");
            work.Property(w => w.Elapsed).HasColumnName("WorkSeconds").HasConversion(Seconds);
        });

        builder.Property(a => a.HeartRateTime).HasColumnName("HeartRateSeconds")
            .HasConversion(HeartRateTimeColumn.Converter, HeartRateTimeColumn.Comparer);

        builder.OwnsMany(a => a.Splits, split =>
        {
            split.ToTable("ActivitySplits");
            split.WithOwner().HasForeignKey("ActivityId");
            split.HasKey("ActivityId", nameof(Split.Number));
            split.Property(s => s.Number).ValueGeneratedNever();
            split.Property(s => s.MovingTime).HasColumnName("MovingSeconds").HasConversion(Seconds);
        });

        builder.OwnsMany(a => a.BestEfforts, effort =>
        {
            effort.ToTable("ActivityBestEfforts");
            effort.WithOwner().HasForeignKey("ActivityId");
            effort.HasKey("ActivityId", nameof(BestEffort.DistanceMetres));
            effort.Property(e => e.Elapsed).HasColumnName("ElapsedSeconds").HasConversion(Seconds);
        });
    }
}

/// <summary>Time at each heart rate as one compact column ("142:31.5;143:40"): read whole with its run, never queried.</summary>
internal static class HeartRateTimeColumn
{
    public static readonly ValueConverter<IReadOnlyList<HeartRateTime>, string> Converter = new(
        times => Format(times),
        text => Parse(text));

    public static readonly ValueComparer<IReadOnlyList<HeartRateTime>> Comparer = new(
        (a, b) => a != null && b != null && a.SequenceEqual(b),
        times => times.Aggregate(0, (hash, t) => HashCode.Combine(hash, t)),
        times => times.ToList());

    private static string Format(IReadOnlyList<HeartRateTime> times) =>
        string.Join(';', times.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.Bpm}:{t.Seconds}")));

    private static List<HeartRateTime> Parse(string text) =>
        [.. text.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(pair =>
        {
            var parts = pair.Split(':');
            return new HeartRateTime(int.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[1], CultureInfo.InvariantCulture));
        })];
}

internal sealed class ProviderConnectionConfiguration : IEntityTypeConfiguration<ProviderConnection>
{
    public void Configure(EntityTypeBuilder<ProviderConnection> builder)
    {
        builder.ToTable("ProviderConnections");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Provider).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.Scopes).HasMaxLength(ProviderConnection.MaxScopesLength).IsRequired();
        // Encrypted with Data Protection before they get here; never stored or logged in the clear.
        builder.Property(c => c.AccessToken).HasMaxLength(ProviderConnection.MaxTokenLength).IsRequired();
        builder.Property(c => c.RefreshToken).HasMaxLength(ProviderConnection.MaxTokenLength).IsRequired();
        builder.Property(c => c.Version).IsRowVersion();
        builder.HasIndex(c => new { c.RunnerId, c.Provider }).IsUnique();
        // One Taperday account per Strava account.
        builder.HasIndex(c => new { c.Provider, c.ExternalAthleteId }).IsUnique();
        builder.Ignore(c => c.IncludesPrivateRuns);
    }
}

internal sealed class SyncJobConfiguration : IEntityTypeConfiguration<SyncJob>
{
    public void Configure(EntityTypeBuilder<SyncJob> builder)
    {
        builder.ToTable("SyncJobs");
        builder.HasKey(j => j.Id);
        builder.Property(j => j.Id).ValueGeneratedNever();
        builder.Property(j => j.Provider).HasConversion<string>().HasMaxLength(16);
        builder.Property(j => j.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(j => j.LastError).HasMaxLength(SyncJob.MaxErrorLength);
        builder.Property(j => j.Skipped).HasDefaultValue(false);
        builder.HasIndex(j => new { j.Failed, j.NotBefore, j.Priority });
        builder.HasIndex(j => new { j.RunnerId, j.Kind, j.ObjectId });
    }
}

internal sealed class ShoeConfiguration : IEntityTypeConfiguration<StartLine.Domain.Shoes.Shoe>
{
    public void Configure(EntityTypeBuilder<StartLine.Domain.Shoes.Shoe> builder)
    {
        builder.ToTable("Shoes");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Name).HasMaxLength(StartLine.Domain.Shoes.Shoe.MaxNameLength).IsRequired();
        builder.Ignore(s => s.IsRetired);
        builder.HasIndex(s => s.RunnerId);
        // One default pair per runner: the one new runs are put on.
        builder.HasIndex(s => s.RunnerId).IsUnique().HasFilter("[IsDefault] = 1").HasDatabaseName("IX_Shoes_RunnerId_Default");
        builder.HasOne<StartLine.Domain.Runners.Runner>().WithMany().HasForeignKey(s => s.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ShoeAssignmentConfiguration : IEntityTypeConfiguration<StartLine.Domain.Shoes.ShoeAssignment>
{
    public void Configure(EntityTypeBuilder<StartLine.Domain.Shoes.ShoeAssignment> builder)
    {
        builder.ToTable("ShoeAssignments");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        // A run is worn in one pair. No foreign keys to runs or check-ins: they're deleted on many paths (a lapsed
        // Strava copy, a bulk delete), and an assignment whose run is gone simply stops counting.
        builder.HasIndex(a => a.ActivityId).IsUnique().HasFilter("[ActivityId] IS NOT NULL");
        builder.HasIndex(a => a.CheckInId).IsUnique().HasFilter("[CheckInId] IS NOT NULL");
        builder.HasIndex(a => new { a.RunnerId, a.ShoeId });
        builder.HasOne<StartLine.Domain.Shoes.Shoe>().WithMany().HasForeignKey(a => a.ShoeId).OnDelete(DeleteBehavior.Cascade);
    }
}


internal sealed class SessionCheckInConfiguration : IEntityTypeConfiguration<SessionCheckIn>
{
    public void Configure(EntityTypeBuilder<SessionCheckIn> builder)
    {
        builder.Property(c => c.Version).IsRowVersion();
        builder.ToTable("SessionCheckIns");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.SessionType).HasConversion<string>().HasMaxLength(24);
        builder.Property(c => c.ActualSessionType).HasConversion<string>().HasMaxLength(24);
        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.Pain).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.PainArea).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.Soreness).HasConversion<string>().HasMaxLength(16).HasDefaultValueSql("N'None'").HasSentinel(LegSoreness.None);
        // SQL `time` stops at 24 hours; an ultra doesn't, so durations are stored as seconds.
        builder.Property(c => c.Duration).HasConversion(t => t.HasValue ? (long?)t.Value.TotalSeconds : null, s => s.HasValue ? TimeSpan.FromSeconds(s.Value) : null);
        builder.Property(c => c.Note).HasMaxLength(SessionCheckIn.MaxNoteLength);

        // One check-in per session. Through the plan to the runner, so deleting either deletes these too.
        builder.HasIndex(c => new { c.SavedPlanId, c.Date, c.SessionType }).IsUnique().HasFilter("[IsAdditional] = 0");
        builder.HasIndex(c => new { c.SavedPlanId, c.ActivityId }).IsUnique().HasFilter("[ActivityId] IS NOT NULL");
        builder.HasOne<SavedPlan>().WithMany().HasForeignKey(c => c.SavedPlanId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CoachWeekConfiguration : IEntityTypeConfiguration<CoachWeek>
{
    public void Configure(EntityTypeBuilder<CoachWeek> builder)
    {
        builder.ToTable("CoachWeeks");
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).ValueGeneratedNever();
        builder.Property(w => w.Verdict).HasConversion<string>().HasMaxLength(16);
        builder.Property(w => w.Reasons).HasMaxLength(400).IsRequired();
        // Calls made before paces followed fitness had no nudge.
        builder.Property(w => w.PaceFactor).HasDefaultValue(1.0);
        builder.Property(w => w.LongRun).HasConversion<string>().HasMaxLength(24);
        builder.Property(w => w.Durability).HasConversion<string>().HasMaxLength(16);

        // One call per week of a plan; the plan going takes its calls with it.
        builder.HasIndex(w => new { w.SavedPlanId, w.WeekStart }).IsUnique();
        builder.HasOne<SavedPlan>().WithMany().HasForeignKey(w => w.SavedPlanId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CoachingDecisionLogConfiguration : IEntityTypeConfiguration<CoachingDecisionLog>
{
    public void Configure(EntityTypeBuilder<CoachingDecisionLog> builder)
    {
        builder.ToTable("CoachingDecisions");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Outcome).HasConversion<string>().HasMaxLength(16);
        builder.Property(d => d.Verdict).HasConversion<string>().HasMaxLength(16);
        builder.Property(d => d.Recovery).HasConversion<string>().HasMaxLength(16);
        builder.Property(d => d.Reasons).HasMaxLength(400).IsRequired();
        builder.Ignore(d => d.ReasonList);

        // Every answer is kept, newest read first; the plan going takes its history with it.
        builder.HasIndex(d => new { d.SavedPlanId, d.DecidedAt });
        builder.HasOne<SavedPlan>().WithMany().HasForeignKey(d => d.SavedPlanId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PushSubscriptionConfiguration : IEntityTypeConfiguration<PushSubscription>
{
    public void Configure(EntityTypeBuilder<PushSubscription> builder)
    {
        builder.ToTable("PushSubscriptions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.DeviceKey).HasMaxLength(PushSubscription.DeviceKeyLength).IsFixedLength().IsUnicode(false).IsRequired();
        // Encrypted with Data Protection before they get here; never stored or logged in the clear.
        builder.Property(s => s.Endpoint).HasMaxLength(PushSubscription.MaxProtectedLength).IsRequired();
        builder.Property(s => s.P256dh).HasMaxLength(PushSubscription.MaxProtectedLength).IsRequired();
        builder.Property(s => s.Auth).HasMaxLength(PushSubscription.MaxProtectedLength).IsRequired();
        builder.Property(s => s.Version).IsRowVersion();
        builder.Property(s => s.RunCongratulations).HasDefaultValue(true).HasSentinel(true);
        builder.Property(s => s.MorningReminders).HasDefaultValue(true).HasSentinel(true);
        builder.Property(s => s.PreparationAt).HasDefaultValue(new TimeOnly(18, 0)).HasSentinel(new TimeOnly(18, 0));
        // One entry per endpoint; an existing registration never transfers between accounts.
        builder.HasIndex(s => s.DeviceKey).IsUnique();
        builder.HasIndex(s => s.RunnerId);
    }
}

internal sealed class NotificationDeliveryConfiguration : IEntityTypeConfiguration<NotificationDelivery>
{
    public void Configure(EntityTypeBuilder<NotificationDelivery> builder)
    {
        builder.ToTable("NotificationDeliveries");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Kind).HasConversion<string>().HasMaxLength(32);
        builder.Property(d => d.EventKey).HasMaxLength(160).IsRequired();
        builder.Property(d => d.Version).IsRowVersion();
        builder.HasIndex(d => new { d.DeviceId, d.Kind, d.EventKey }).IsUnique();
        builder.HasIndex(d => new { d.ClaimedAt, d.NotBefore });
        builder.HasOne<PushSubscription>().WithMany().HasForeignKey(d => d.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>The runner's own picture, one at most, going with the runner.</summary>
/// <summary>Notes runners sent from the app, newest first on the insights page, going with the runner.</summary>
internal sealed class FeedbackConfiguration : IEntityTypeConfiguration<Feedback>
{
    public void Configure(EntityTypeBuilder<Feedback> builder)
    {
        builder.ToTable("Feedback");
        builder.HasKey(f => f.Id);
        builder.Property(f => f.Id).ValueGeneratedNever();
        builder.Property(f => f.Message).HasMaxLength(Feedback.MaxMessageLength);
        builder.Property(f => f.Page).HasMaxLength(Feedback.MaxPageLength);
        builder.HasIndex(f => f.CreatedAt);
        builder.HasOne<Runner>().WithMany().HasForeignKey(f => f.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RunnerPhotoConfiguration : IEntityTypeConfiguration<RunnerPhoto>
{
    public void Configure(EntityTypeBuilder<RunnerPhoto> builder)
    {
        builder.ToTable("RunnerPhotos");
        builder.HasKey(p => p.RunnerId);
        builder.Property(p => p.RunnerId).ValueGeneratedNever();
        builder.Property(p => p.ContentType).HasMaxLength(16).IsUnicode(false);
        builder.Property(p => p.Data).HasMaxLength(RunnerPhoto.MaxBytes);
        builder.HasOne<Runner>().WithOne().HasForeignKey<RunnerPhoto>(p => p.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TickPromptConfiguration : IEntityTypeConfiguration<TickPrompt>
{
    public void Configure(EntityTypeBuilder<TickPrompt> builder)
    {
        builder.ToTable("TickPrompts");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.SessionType).HasConversion<string>().HasMaxLength(24);

        // Asked once per session, at most: two sync passes at once can't both ask. The plan going takes these with it.
        builder.HasIndex(p => new { p.SavedPlanId, p.Date, p.SessionType }).IsUnique();
        builder.HasIndex(p => p.Date);
        builder.HasOne<SavedPlan>().WithMany().HasForeignKey(p => p.SavedPlanId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PersonalCoachWeekConfiguration : IEntityTypeConfiguration<PersonalCoachWeek>
{
    public void Configure(EntityTypeBuilder<PersonalCoachWeek> builder)
    {
        builder.ToTable("PersonalCoachWeeks");
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).ValueGeneratedNever();
        builder.Property(w => w.Status).HasConversion<string>().HasMaxLength(16);
        // The attempt number fences writes from workers whose claims expired.
        builder.Property(w => w.Attempts).IsConcurrencyToken();
        PrivatePlanJson.Property(builder.Property(w => w.Review));

        // The claim: one review per runner per week, whichever instance gets there first. The runner going takes theirs.
        builder.HasIndex(w => new { w.RunnerId, w.WeekStart }).IsUnique();
        builder.HasOne<Runner>().WithMany().HasForeignKey(w => w.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class WatchExportConfiguration : IEntityTypeConfiguration<WatchExport>
{
    public void Configure(EntityTypeBuilder<WatchExport> builder)
    {
        builder.ToTable("WatchExports");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Fingerprint).HasMaxLength(64);
        // One row per downloaded session; the plan going takes its downloads with it.
        builder.HasIndex(e => new { e.SavedPlanId, e.SessionId }).IsUnique();
        builder.HasOne<SavedPlan>().WithMany().HasForeignKey(e => e.SavedPlanId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class WeeklyRecapDeliveryConfiguration : IEntityTypeConfiguration<WeeklyRecapDelivery>
{
    public void Configure(EntityTypeBuilder<WeeklyRecapDelivery> builder)
    {
        builder.ToTable("WeeklyRecapDeliveries");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Status).HasConversion<string>().HasMaxLength(16);
        builder.Ignore(d => d.CanRetry);

        // The claim: one recap per runner per week, whichever instance gets there first. The runner going takes theirs.
        builder.HasIndex(d => new { d.RunnerId, d.WeekStart }).IsUnique();
        builder.HasOne<Runner>().WithMany().HasForeignKey(d => d.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class OnboardingDeliveryConfiguration : IEntityTypeConfiguration<OnboardingDelivery>
{
    public void Configure(EntityTypeBuilder<OnboardingDelivery> builder)
    {
        builder.ToTable("OnboardingDeliveries");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Campaign).HasConversion<string>().HasMaxLength(24);
        builder.Property(d => d.Episode).HasMaxLength(OnboardingDelivery.MaxEpisodeLength);
        builder.Property(d => d.TipKey).HasMaxLength(OnboardingDelivery.MaxTipKeyLength).IsUnicode(false);
        builder.Property(d => d.Status).HasConversion<string>().HasMaxLength(16);
        builder.Ignore(d => d.CanRetry);
        builder.Ignore(d => d.MayHaveGone);

        // The claim: one email per runner, campaign and episode, whichever instance gets there first. The runner going takes theirs.
        builder.HasIndex(d => new { d.RunnerId, d.Campaign, d.Episode }).IsUnique();
        builder.HasOne<Runner>().WithMany().HasForeignKey(d => d.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AnnouncementDeliveryConfiguration : IEntityTypeConfiguration<AnnouncementDelivery>
{
    public void Configure(EntityTypeBuilder<AnnouncementDelivery> builder)
    {
        builder.ToTable("AnnouncementDeliveries");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Campaign).HasMaxLength(AnnouncementDelivery.MaxCampaignLength);
        builder.Property(d => d.Status).HasConversion<string>().HasMaxLength(16);
        builder.Ignore(d => d.CanRetry);

        // The claim: one announcement per runner and campaign, whichever instance gets there first. The runner going takes theirs.
        builder.HasIndex(d => new { d.RunnerId, d.Campaign }).IsUnique();
        builder.HasOne<Runner>().WithMany().HasForeignKey(d => d.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DailyReadinessConfiguration : IEntityTypeConfiguration<DailyReadiness>
{
    public void Configure(EntityTypeBuilder<DailyReadiness> builder)
    {
        builder.ToTable("Readiness");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Feeling).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Sleep).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Soreness).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Note).HasMaxLength(DailyReadiness.MaxNoteLength);

        // One check-in per runner per day; the runner going takes theirs with them.
        builder.HasIndex(r => new { r.RunnerId, r.Date }).IsUnique();
        builder.HasOne<Runner>().WithMany().HasForeignKey(r => r.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>Weekdays as a 7-bit mask, as on saved plans: one column instead of a child table.</summary>
internal static class DayMask
{
    public static readonly ValueConverter<IReadOnlyList<DayOfWeek>, int> Converter = new(
        days => days.Aggregate(0, (mask, day) => mask | (1 << (int)day)),
        mask => Enumerable.Range(0, 7).Where(bit => (mask & (1 << bit)) != 0).Select(bit => (DayOfWeek)bit).ToList());

    public static readonly ValueComparer<IReadOnlyList<DayOfWeek>> Comparer = new(
        (a, b) => a != null && b != null && a.SequenceEqual(b),
        days => days.Aggregate(0, (hash, day) => HashCode.Combine(hash, day)),
        days => days.ToList());
}

/// <summary>A small list kept whole in one JSON column, enums by name so reordering an enum never changes stored data.</summary>
internal static class JsonList<T>
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public static readonly ValueConverter<IReadOnlyList<T>, string> Converter = new(
        items => JsonSerializer.Serialize(items, Options),
        json => JsonSerializer.Deserialize<List<T>>(json, Options) ?? new List<T>());

    public static readonly ValueComparer<IReadOnlyList<T>> Comparer = new(
        (a, b) => a != null && b != null && a.SequenceEqual(b),
        items => items.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
        items => items.ToList());
}

internal sealed class RaceResultConfiguration : IEntityTypeConfiguration<StartLine.Domain.Journey.RaceResult>
{
    public void Configure(EntityTypeBuilder<StartLine.Domain.Journey.RaceResult> builder)
    {
        builder.ToTable("RaceResults");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Outcome).HasConversion<string>().HasMaxLength(16);
        // SQL `time` stops at 24 hours; an ultra doesn't, so finish times are stored as seconds.
        builder.Property(r => r.FinishTime).HasColumnName("FinishSeconds")
            .HasConversion(t => t.HasValue ? (long?)t.Value.TotalSeconds : null, s => s.HasValue ? TimeSpan.FromSeconds(s.Value) : null);
        builder.Property(r => r.Note).HasMaxLength(StartLine.Domain.Journey.RaceResult.MaxNoteLength);
        builder.Property(r => r.EventName).HasMaxLength(StartLine.Domain.Journey.RaceResult.MaxEventNameLength).HasDefaultValue("");
        builder.Property(r => r.Major).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.TimeKind).HasConversion<string>().HasMaxLength(24).HasDefaultValue(StartLine.Domain.Journey.RaceTimeKind.Unspecified);
        builder.Property(r => r.RaceKey).HasMaxLength(180);
        builder.Property(r => r.Version).IsRowVersion();
        // At most one result per associated plan. Independent results have no plan; only the activity's id is kept.
        builder.HasIndex(r => r.SavedPlanId).IsUnique();
        builder.HasIndex(r => r.RunnerId);
        builder.HasIndex(r => new { r.RunnerId, r.RaceKey }).IsUnique().HasFilter("[RaceKey] IS NOT NULL");
        builder.HasIndex(r => new { r.RunnerId, r.ActivityId }).IsUnique().HasFilter("[ActivityId] IS NOT NULL AND [RaceKey] IS NOT NULL");
        // Direct runner ownership also covers results without a plan. NO ACTION avoids two cascade paths through a plan.
        builder.HasOne<Runner>().WithMany().HasForeignKey(r => r.RunnerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SavedPlan>().WithMany().HasForeignKey(r => r.SavedPlanId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class AchievementConfiguration : IEntityTypeConfiguration<StartLine.Domain.Journey.Achievement>
{
    public void Configure(EntityTypeBuilder<StartLine.Domain.Journey.Achievement> builder)
    {
        builder.ToTable("Achievements");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Kind).HasConversion<string>().HasMaxLength(24);
        // One of each badge per plan, whichever request awards it first. The plan going takes its badges with it.
        builder.HasIndex(a => new { a.RunnerId, a.SavedPlanId, a.Kind }).IsUnique();
        builder.HasOne<SavedPlan>().WithMany().HasForeignKey(a => a.SavedPlanId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RecoveryPlanConfiguration : IEntityTypeConfiguration<StartLine.Domain.Journey.RecoveryPlan>
{
    public void Configure(EntityTypeBuilder<StartLine.Domain.Journey.RecoveryPlan> builder)
    {
        builder.ToTable("RecoveryPlans");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.EventName).HasMaxLength(StartLine.Domain.Journey.RecoveryPlan.MaxEventNameLength).IsRequired();
        builder.Property(r => r.Effort).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Preference).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.RunDays).HasConversion(DayMask.Converter, DayMask.Comparer);
        builder.Property(r => r.Pauses).HasColumnType("nvarchar(max)")
            .HasConversion(JsonList<StartLine.Domain.Journey.RecoveryPause>.Converter, JsonList<StartLine.Domain.Journey.RecoveryPause>.Comparer);
        builder.Property(r => r.CheckIns).HasColumnType("nvarchar(max)")
            .HasConversion(JsonList<StartLine.Domain.Journey.RecoveryCheckIn>.Converter, JsonList<StartLine.Domain.Journey.RecoveryCheckIn>.Comparer);
        builder.Property(r => r.Version).IsRowVersion();
        builder.Ignore(r => r.IsOpen);
        // One recovery going at a time, and one per plan's race, whatever the application does.
        builder.HasIndex(r => r.RunnerId).IsUnique().HasFilter("[Status] IN ('Active', 'Paused')").HasDatabaseName("IX_RecoveryPlans_OneOpenPerRunner");
        builder.HasIndex(r => new { r.RunnerId, r.SavedPlanId }).IsUnique().HasFilter("[SavedPlanId] IS NOT NULL").HasDatabaseName("IX_RecoveryPlans_OnePerPlan");
        // No foreign key to the plan: a plan with a recovery is archived, never deleted, and the runner going takes both.
        builder.HasOne<Runner>().WithMany().HasForeignKey(r => r.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MaintenancePlanConfiguration : IEntityTypeConfiguration<StartLine.Domain.Journey.MaintenancePlan>
{
    public void Configure(EntityTypeBuilder<StartLine.Domain.Journey.MaintenancePlan> builder)
    {
        builder.ToTable("MaintenancePlans");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.RunDays).HasConversion(DayMask.Converter, DayMask.Comparer);
        builder.Property(m => m.Version).IsRowVersion();
        // One easy-running plan going at a time; the runner going takes theirs.
        builder.HasIndex(m => m.RunnerId).IsUnique().HasFilter("[Status] = 'Active'").HasDatabaseName("IX_MaintenancePlans_OneActivePerRunner");
        builder.HasOne<Runner>().WithMany().HasForeignKey(m => m.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal static class PrivatePlanJson
{
    public static void Property<T>(PropertyBuilder<T> property) => property.HasColumnType("nvarchar(max)").HasConversion(
        value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
        json => JsonSerializer.Deserialize<T>(json, (JsonSerializerOptions?)null)!)
        .Metadata.SetValueComparer(new ValueComparer<T>(
            (a, b) => JsonSerializer.Serialize(a, (JsonSerializerOptions?)null) == JsonSerializer.Serialize(b, (JsonSerializerOptions?)null),
            value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null).GetHashCode(),
            value => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, (JsonSerializerOptions?)null), (JsonSerializerOptions?)null)!));
}

internal sealed class PreparedPlanConfiguration : IEntityTypeConfiguration<PreparedPlan>
{
    public void Configure(EntityTypeBuilder<PreparedPlan> builder)
    {
        builder.ToTable("PreparedPlans");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Ignore(p => p.PlanVersion);
        builder.HasIndex(p => p.RunnerId).IsUnique();
        builder.HasOne<Runner>().WithOne().HasForeignKey<PreparedPlan>(p => p.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PrivatePlanImportConfiguration : IEntityTypeConfiguration<PrivatePlanImport>
{
    public void Configure(EntityTypeBuilder<PrivatePlanImport> builder)
    {
        builder.ToTable("PrivatePlanImports");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Name).HasMaxLength(SavedPlan.MaxNameLength);
        builder.Property(p => p.TokenHash).HasMaxLength(64).IsUnicode(false);
        builder.Property(p => p.ExpectedActiveVersion).HasMaxLength(64).IsUnicode(false);
        builder.Property(p => p.PreparedPlanVersion).HasMaxLength(64).IsUnicode(false);
        PrivatePlanJson.Property(builder.Property(p => p.Inputs));
        PrivatePlanJson.Property(builder.Property(p => p.Prescription));
        builder.HasIndex(p => new { p.RunnerId, p.ExpiresAt });
        builder.HasOne<Runner>().WithMany().HasForeignKey(p => p.RunnerId).OnDelete(DeleteBehavior.Cascade);
    }
}
