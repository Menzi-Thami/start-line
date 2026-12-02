using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Application.Features.Notifications;
using StartLine.Domain.Notifications;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

[Collection(RemindersInSeries.Name)]
public sealed class NotificationRecoveryTests
{
    private static TurnOnRemindersCommand Address(string endpoint) =>
        JsonSerializer.SerializeToElement(RemindersFactory.Subscription(endpoint, "23:00:00")).Deserialize<TurnOnRemindersCommand>(JsonSerializerOptions.Web)!;

    private static async Task<ReminderDeviceDto> Register(HttpClient client, TurnOnRemindersCommand command)
    {
        var response = await client.PutAsJsonAsync(ReminderClients.Url("/api/v1/me/reminders/devices"), command);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ReminderDeviceDto>())!;
    }

    private static Task<HttpResponseMessage> Test(HttpClient client, ReminderDeviceDto device, string? key = null) =>
        client.PostAsJsonAsync(ReminderClients.Url($"/api/v1/me/reminders/devices/{device.Id}/test"), new { deviceKey = key ?? device.DeviceKey });

    [Fact]
    public async Task Anonymous_tests_are_rejected_and_old_clients_preserve_the_morning_opt_out()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var endpoint = RemindersFactory.NewEndpoint();
        var device = await Register(client, Address(endpoint) with { MorningReminders = false });
        (await Test(factory.CreateClient(), device)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Register(client, Address(endpoint))).MorningReminders.ShouldBeFalse();
        factory.Push.To(endpoint).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_unreadable_stored_address_returns_actionable_repair_status_and_can_be_repaired()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var endpoint = RemindersFactory.NewEndpoint();
        var device = await Register(client, Address(endpoint));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            var row = await db.PushSubscriptions.SingleAsync(d => d.Id == device.Id);
            row.Reconnect(device.DeviceKey, new("unreadable", "unreadable", "unreadable"));
            await db.SaveChangesAsync();
        }
        using var broken = await Test(client, device);
        broken.EnsureSuccessStatusCode();
        (await ReminderClients.Json(broken)).GetProperty("status").GetString().ShouldBe("ConnectionBroken");
        await Register(client, Address(endpoint) with { RepairDeviceId = device.Id });
        factory.Time.Advance(TimeSpan.FromMinutes(1));
        using var repaired = await Test(client, device);
        (await ReminderClients.Json(repaired)).GetProperty("status").GetString().ShouldBe("Accepted");
    }

    [Fact]
    public async Task Replacing_an_address_preserves_preferences_claims_and_pending_deliveries()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var original = await Register(client, Address(RemindersFactory.NewEndpoint()) with
        {
            RemindAt = new(15, 45),
            Daily = true,
            WeekAhead = true,
            MorningReminders = false,
            Preferences = new(false, false, false, true, true, new(17, 30), new(21, 0), new(7, 0))
        });
        var claimed = new DateOnly(2026, 10, 8);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            var device = await db.PushSubscriptions.SingleAsync(d => d.Id == original.Id);
            device.MarkReminded(claimed);
            device.MarkTestPush(factory.Time.GetUtcNow());
            device.TryClaimManualTest(factory.Time.GetUtcNow()).ShouldBeTrue();
            db.NotificationDeliveries.Add(NotificationDelivery.Create(device.Id, Guid.NewGuid(), NotificationKind.RunCongratulations,
                "synthetic-run", factory.Time.GetUtcNow().AddHours(1), factory.Time.GetUtcNow().AddHours(2)));
            await db.SaveChangesAsync();
        }
        var endpoint = RemindersFactory.NewEndpoint();
        var repaired = await Register(client, Address(endpoint) with { RepairDeviceId = original.Id });
        repaired.ShouldBe(original with { DeviceKey = ReminderClients.KeyOf(endpoint) });
        using var check = factory.Services.CreateScope();
        var stored = check.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var row = await stored.PushSubscriptions.SingleAsync(d => d.Id == original.Id);
        row.LastRemindedOn.ShouldBe(claimed);
        row.LastManualTestPushAt.ShouldBe(factory.Time.GetUtcNow());
        row.LastTestPushAt.ShouldBe(factory.Time.GetUtcNow());
        (await stored.NotificationDeliveries.CountAsync(d => d.DeviceId == original.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task A_repair_cannot_restore_an_opted_out_device_or_reassign_another_accounts_endpoint()
    {
        await using var factory = new RemindersFactory();
        var owner = await factory.SignedUp();
        var other = await factory.SignedUp();
        var device = await Register(owner, Address(RemindersFactory.NewEndpoint()));
        var otherEndpoint = RemindersFactory.NewEndpoint();
        var otherDevice = await Register(other, Address(otherEndpoint));
        var repairOther = await other.PutAsJsonAsync(ReminderClients.Url("/api/v1/me/reminders/devices"),
            Address(RemindersFactory.NewEndpoint()) with { RepairDeviceId = device.Id });
        repairOther.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var steal = await owner.PutAsJsonAsync(ReminderClients.Url("/api/v1/me/reminders/devices"), Address(otherEndpoint) with { RepairDeviceId = device.Id });
        steal.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await owner.DeleteAsync(ReminderClients.Url($"/api/v1/me/reminders/devices/{device.Id}"))).EnsureSuccessStatusCode();
        var restore = await owner.PutAsJsonAsync(ReminderClients.Url("/api/v1/me/reminders/devices"),
            Address(RemindersFactory.NewEndpoint()) with { RepairDeviceId = device.Id });
        restore.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await owner.Reminders()).GetProperty("devices").GetArrayLength().ShouldBe(0);
        (await other.Reminders()).GetProperty("devices")[0].GetProperty("id").GetGuid().ShouldBe(otherDevice.Id);
    }

    [Fact]
    public async Task Test_needs_no_plan_bypasses_quiet_hours_and_does_not_claim_a_daily_or_scheduled_test()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var endpoint = RemindersFactory.NewEndpoint();
        var device = await Register(client, Address(endpoint) with { Preferences = new(false, false, false, false, false, new(18, 0), new(0, 0), new(23, 59)) });
        var otherEndpoint = RemindersFactory.NewEndpoint();
        await Register(client, Address(otherEndpoint));
        using var response = await Test(client, device);
        response.EnsureSuccessStatusCode();
        (await ReminderClients.Json(response)).GetProperty("status").GetString().ShouldBe("Accepted");
        factory.Push.To(endpoint).ShouldHaveSingleItem().Url.ShouldBe("/?view=account&settings=notifications");
        factory.Push.To(otherEndpoint).ShouldBeEmpty();
        using var scope = factory.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().PushSubscriptions.SingleAsync(d => d.Id == device.Id);
        row.LastRemindedOn.ShouldBeNull();
        row.LastTestPushAt.ShouldBeNull();
        row.LastManualTestPushAt.ShouldBe(factory.Time.GetUtcNow());
    }

    [Fact]
    public async Task Concurrent_tests_are_claimed_once_and_cooldown_is_kept_in_the_database()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var endpoint = RemindersFactory.NewEndpoint();
        var device = await Register(client, Address(endpoint));
        var responses = await Task.WhenAll(Test(client, device), Test(client, device));
        responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(1);
        factory.Push.To(endpoint).Count.ShouldBe(1);
        using var third = await Test(client, device);
        third.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var fourth = await Test(client, device);
        fourth.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Test_cannot_target_another_runner_or_a_stale_browser_key_or_an_opted_out_device()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var other = await factory.SignedUp();
        var endpoint = RemindersFactory.NewEndpoint();
        var device = await Register(client, Address(endpoint));
        (await Test(other, device)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Test(client, device, new string('f', 64))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.DeleteAsync(ReminderClients.Url($"/api/v1/me/reminders/devices/{device.Id}"))).EnsureSuccessStatusCode();
        (await Test(client, device)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        factory.Push.To(endpoint).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Expired_and_temporarily_unavailable_pushes_have_distinct_results(bool gone)
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var endpoint = RemindersFactory.NewEndpoint();
        var device = await Register(client, Address(endpoint));
        if (gone) factory.Push.Gone[endpoint] = true;
        else factory.Push.Unavailable[endpoint] = true;
        using var response = await Test(client, device);
        response.EnsureSuccessStatusCode();
        (await ReminderClients.Json(response)).GetProperty("status").GetString().ShouldBe(gone ? "SubscriptionExpired" : "PushUnavailable");
        (await client.Reminders()).GetProperty("devices").GetArrayLength().ShouldBe(gone ? 0 : 1);
        factory.Push.To(endpoint).ShouldBeEmpty();
        if (!gone)
        {
            factory.Push.Unavailable.Clear();
            factory.Time.Advance(TimeSpan.FromMinutes(1));
            (await Test(client, device)).EnsureSuccessStatusCode();
            factory.Push.To(endpoint).Count.ShouldBe(1);
        }
    }

    [Fact]
    public async Task Disabling_morning_reminders_keeps_the_device_available_for_congratulations_and_tests()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var plan = await ReminderSendingTests.SavePlan(client);
        var endpoint = RemindersFactory.NewEndpoint();
        var device = await Register(client, Address(endpoint) with { MorningReminders = false });
        factory.Time.SetUtcNow(new(plan.Runs[0].Date.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero));
        await ReminderSendingTests.RunDue(factory);
        factory.Push.To(endpoint).ShouldBeEmpty();
        (await Test(client, device)).EnsureSuccessStatusCode();
        factory.Push.To(endpoint).ShouldHaveSingleItem().Title.ShouldBe("Taperday test notification");
        (await client.Reminders()).GetProperty("devices")[0].GetProperty("preferences").GetProperty("runCongratulations").GetBoolean().ShouldBeTrue();
    }
}
