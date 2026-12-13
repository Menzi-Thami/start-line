using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Domain.Activities;
using StartLine.Domain.Notifications;
using StartLine.Domain.Sync;
using StartLine.Infrastructure.Persistence;
using StartLine.PushDiagnostics;

namespace StartLine.Integration.Tests;

[Collection(RemindersInSeries.Name)]
public sealed class NotificationReportTests
{
    [Fact]
    public async Task Repeated_reports_have_no_side_effects_and_keep_the_requested_clock_window()
    {
        await using var factory = new RemindersFactory();
        _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var now = factory.Time.GetUtcNow();
        var report = await NotificationReport.ReadAsync(db, now);
        var again = await NotificationReport.ReadAsync(db, now);
        report.GeneratedAtUtc.ShouldBe(now);
        report.SinceUtc.ShouldBe(now.AddDays(-2));
        again.Devices.ShouldBe(report.Devices, ignoreOrder: true);
        again.StravaRunsStartedInWindow.ShouldBe(report.StravaRunsStartedInWindow, ignoreOrder: true);
        again.Connections.ShouldBe(report.Connections, ignoreOrder: true);
        again.RecentOrPendingSyncJobs.ShouldBe(report.RecentOrPendingSyncJobs, ignoreOrder: true);
        again.DeliveryWindowsEndingSince.ShouldBe(report.DeliveryWindowsEndingSince, ignoreOrder: true);
        db.ChangeTracker.Entries().ShouldBeEmpty();
        factory.Push.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task Operational_counts_distinguish_backlogs_and_opt_outs_without_disclosing_or_changing_private_rows()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var runner = (await client.GetFromJsonAsync<JsonElement>(ReminderClients.Url("/api/v1/me"))).GetProperty("id").GetGuid();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var now = factory.Time.GetUtcNow();
        try
        {
            var before = await NotificationReport.ReadAsync(db, now);
            var device = PushSubscription.Start(runner, new string('a', 64), new("private-endpoint", "private-p256dh", "private-auth"),
                new(7, 0), false, now.UtcDateTime);
            device.SetNotificationPreferences(false, false, false, false, false, new(18, 0), new(22, 0), new(6, 0));
            db.PushSubscriptions.Add(device);
            var recording = new ActivityRecording(now.AddMinutes(-30), ActivityKind.Run,
                [new(TimeSpan.Zero, 0), new(TimeSpan.FromMinutes(25), 5000)], DeviceTotals.None);
            var run = Activity.Record(runner, recording, DateOnly.FromDateTime(now.UtcDateTime), [], ActivityOrigin.Strava(12345, now, false));
            db.Activities.Add(run);
            var connection = ProviderConnection.Connect(runner, SyncProvider.Strava, 56789, "activity:read_all",
                new("private-access-token", "private-refresh-token", now.AddHours(1)), now);
            connection.RequireReconnect();
            db.ProviderConnections.Add(connection);
            db.SyncJobs.Add(SyncJob.Create(runner, SyncProvider.Strava, SyncJobKind.FetchActivity, 12345, SyncPriority.Live, now));
            db.SyncJobs.Add(SyncJob.Create(runner, SyncProvider.Strava, SyncJobKind.Refresh, null, SyncPriority.Refresh, now, now.AddHours(1)));
            var claimed = NotificationDelivery.Create(device.Id, run.Id, NotificationKind.RunCongratulations, "private-event-key", now.AddHours(-1), now.AddDays(1));
            claimed.Claim(now);
            db.NotificationDeliveries.Add(claimed);
            db.NotificationDeliveries.Add(NotificationDelivery.Create(device.Id, run.Id, NotificationKind.RunCongratulations,
                "private-deferred-key", now.AddHours(1), now.AddDays(1)));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var report = await NotificationReport.ReadAsync(db, now);
            report.Devices.ShouldContain(new DeviceCount(false, true, true,
                before.Devices.Where(d => !d.RunCongratulations && d.MorningReminders && d.QuietHours).Sum(d => d.Count) + 1));
            report.StravaRunsStartedInWindow.ShouldContain(new RunCount(false, false,
                before.StravaRunsStartedInWindow.Where(r => !r.Celebrated && !r.Expired).Sum(r => r.Count) + 1));
            report.Connections.ShouldContain(new ConnectionCount("NeedsReconnect", false,
                before.Connections.Where(c => c.Status == "NeedsReconnect" && !c.SyncedRecently).Sum(c => c.Count) + 1));
            report.RecentOrPendingSyncJobs.ShouldContain(new SyncCount("FetchActivity", false, false, true,
                before.RecentOrPendingSyncJobs.Where(j => j.Kind == "FetchActivity" && !j.Failed && !j.Skipped && j.Due).Sum(j => j.Count) + 1));
            report.RecentOrPendingSyncJobs.ShouldContain(new SyncCount("Refresh", false, false, false,
                before.RecentOrPendingSyncJobs.Where(j => j.Kind == "Refresh" && !j.Failed && !j.Skipped && !j.Due).Sum(j => j.Count) + 1));
            report.DeliveryWindowsEndingSince.ShouldContain(new DeliveryCount("RunCongratulations", true, true, false,
                before.DeliveryWindowsEndingSince.Where(d => d.Kind == "RunCongratulations" && d.Claimed && d.Due && !d.Expired).Sum(d => d.Count) + 1));
            report.DeliveryWindowsEndingSince.ShouldContain(new DeliveryCount("RunCongratulations", false, false, false,
                before.DeliveryWindowsEndingSince.Where(d => d.Kind == "RunCongratulations" && !d.Claimed && !d.Due && !d.Expired).Sum(d => d.Count) + 1));
            var json = JsonSerializer.Serialize(report);
            json.ShouldNotContain("private-");
            json.ShouldNotContain(runner.ToString());
            json.ShouldNotContain(device.Id.ToString());
            json.ShouldNotContain(run.Id.ToString());
            json.ShouldNotContain("12345");
            json.ShouldNotContain("56789");
            db.ChangeTracker.Entries().ShouldBeEmpty();
            (await db.Activities.AsNoTracking().SingleAsync(a => a.Id == run.Id)).Celebrated.ShouldBeFalse();
            (await db.PushSubscriptions.AsNoTracking().SingleAsync(d => d.Id == device.Id)).RunCongratulations.ShouldBeFalse();
            (await db.NotificationDeliveries.AsNoTracking().SingleAsync(d => d.DeviceId == device.Id && d.Id != claimed.Id)).ClaimedAt.ShouldBeNull();
            (await db.ProviderConnections.AsNoTracking().SingleAsync(c => c.Id == connection.Id)).Status.ShouldBe(ConnectionStatus.NeedsReconnect);
            (await db.SyncJobs.CountAsync(j => j.RunnerId == runner)).ShouldBe(2);
            factory.Push.Sent.ShouldBeEmpty();
        }
        finally
        {
            await db.Runners.Where(r => r.Id == runner).ExecuteDeleteAsync();
        }
    }
}
