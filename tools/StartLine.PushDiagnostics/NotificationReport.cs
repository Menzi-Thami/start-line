using Microsoft.EntityFrameworkCore;
using StartLine.Domain.Activities;
using StartLine.Infrastructure.Persistence;

namespace StartLine.PushDiagnostics;

/// <summary>Aggregate operational evidence only. Never materializes runner identities, run metrics or push addresses.</summary>
public static class NotificationReport
{
    public static async Task<NotificationReportDto> ReadAsync(StartLineDbContext db, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var since = now.AddDays(-2);
        var devices = await db.PushSubscriptions.AsNoTracking()
            .GroupBy(d => new { d.RunCongratulations, d.MorningReminders, QuietHours = d.QuietStart != null })
            .Select(g => new DeviceCount(g.Key.RunCongratulations, g.Key.MorningReminders, g.Key.QuietHours, g.Count()))
            .ToListAsync(cancellationToken);
        var runs = await db.Activities.AsNoTracking().Where(a => a.Source == ActivitySource.Strava
                && a.StartedAt >= since && a.StartedAt <= now)
            .GroupBy(a => new { a.Celebrated, Expired = a.CachedUntil <= now })
            .Select(g => new RunCount(g.Key.Celebrated, g.Key.Expired, g.Count())).ToListAsync(cancellationToken);
        var connections = await db.ProviderConnections.AsNoTracking()
            .GroupBy(c => new { c.Status, SyncedRecently = c.LastSyncedAt >= since })
            .Select(g => new { g.Key.Status, g.Key.SyncedRecently, Count = g.Count() }).ToListAsync(cancellationToken);
        var jobs = await db.SyncJobs.AsNoTracking().Where(j => j.CreatedAt >= since || !j.Failed)
            .GroupBy(j => new { j.Kind, j.Failed, j.Skipped, Due = j.NotBefore <= now })
            .Select(g => new { g.Key.Kind, g.Key.Failed, g.Key.Skipped, g.Key.Due, Count = g.Count() }).ToListAsync(cancellationToken);
        // Deliveries have no created-at field. This is their delivery-window horizon, not a count of new events.
        var deliveries = await db.NotificationDeliveries.AsNoTracking().Where(d => d.ExpiresAt >= since)
            .GroupBy(d => new { d.Kind, Claimed = d.ClaimedAt != null, Due = d.NotBefore <= now, Expired = d.ExpiresAt <= now })
            .Select(g => new { g.Key.Kind, g.Key.Claimed, g.Key.Due, g.Key.Expired, Count = g.Count() }).ToListAsync(cancellationToken);
        return new(now, since, devices, runs,
            connections.Select(c => new ConnectionCount(c.Status.ToString(), c.SyncedRecently, c.Count)).ToList(),
            jobs.Select(j => new SyncCount(j.Kind.ToString(), j.Failed, j.Skipped, j.Due, j.Count)).ToList(),
            deliveries.Select(d => new DeliveryCount(d.Kind.ToString(), d.Claimed, d.Due, d.Expired, d.Count)).ToList());
    }
}

public sealed record NotificationReportDto(DateTimeOffset GeneratedAtUtc, DateTimeOffset SinceUtc,
    IReadOnlyList<DeviceCount> Devices, IReadOnlyList<RunCount> StravaRunsStartedInWindow,
    IReadOnlyList<ConnectionCount> Connections, IReadOnlyList<SyncCount> RecentOrPendingSyncJobs,
    IReadOnlyList<DeliveryCount> DeliveryWindowsEndingSince);

public sealed record DeviceCount(bool RunCongratulations, bool MorningReminders, bool QuietHours, int Count);
public sealed record RunCount(bool Celebrated, bool Expired, int Count);
public sealed record ConnectionCount(string Status, bool SyncedRecently, int Count);
public sealed record SyncCount(string Kind, bool Failed, bool Skipped, bool Due, int Count);
public sealed record DeliveryCount(string Kind, bool Claimed, bool Due, bool Expired, int Count);
