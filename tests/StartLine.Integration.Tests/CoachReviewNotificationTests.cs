using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Application.Features.Notifications;
using StartLine.Domain.Notifications;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>Weekly review delivery uses today's live plan without copying the private prescription into push.</summary>
[Collection(RemindersInSeries.Name)]
public sealed class CoachReviewNotificationTests
{
    private const string ReviewBody = "See what last week showed and what, if anything, changes this week.";
    private const string EventKey = "2026-10-05";

    private sealed record Owner(HttpClient Client, Guid RunnerId, Guid PlanId, Guid DeviceId, string Endpoint);

    private static DateTimeOffset Local(DateOnly day, int hour, int minute = 0) =>
        new(day.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(2));

    private static async Task<Owner> CreateOwner(RemindersFactory factory, TimeOnly? quietStart = null, TimeOnly? quietEnd = null)
    {
        var client = await factory.SignedUp("Africa/Johannesburg");
        var runnerId = (await client.GetFromJsonAsync<JsonElement>(ReminderClients.Url("/api/v1/me"))).GetProperty("id").GetGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            (await db.Runners.SingleAsync(r => r.Id == runnerId)).SetPrivatePrescriptionsEnabled(true);
            await db.SaveChangesAsync();
        }

        var payload = PrivatePrescriptionTests.Payload();
        foreach (var session in payload["prescription"]!["sessions"]!.AsArray())
        {
            session!["notes"] = "Synthetic confidential workout notes";
            session["title"] = "Synthetic confidential workout title";
        }

        var previewResponse = await client.PostAsJsonAsync(ReminderClients.Url("/api/v1/me/private-prescriptions/preview"), payload);
        previewResponse.EnsureSuccessStatusCode();
        var preview = await ReminderClients.Json(previewResponse);
        var activation = await client.PostAsJsonAsync(
            ReminderClients.Url($"/api/v1/me/private-prescriptions/{preview.GetProperty("importId").GetGuid()}/activate"),
            new { token = preview.GetProperty("token").GetString(), consentToReplace = true });
        activation.EnsureSuccessStatusCode();
        var planId = (await ReminderClients.Json(activation)).GetProperty("planId").GetGuid();

        var endpoint = RemindersFactory.NewEndpoint();
        var subscription = JsonSerializer.SerializeToElement(RemindersFactory.Subscription(endpoint))
            .EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
        subscription["preferences"] = new NotificationPreferencesDto(false, false, false, false, false,
            new TimeOnly(18, 0), quietStart, quietEnd);
        subscription["morningReminders"] = false;
        var registration = await client.PutAsJsonAsync(ReminderClients.Url("/api/v1/me/reminders/devices"), subscription);
        registration.EnsureSuccessStatusCode();
        var deviceId = (await ReminderClients.Json(registration)).GetProperty("id").GetGuid();
        return new(client, runnerId, planId, deviceId, endpoint);
    }

    private static async Task Queue(RemindersFactory factory, Owner owner, Guid? subject = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var device = await db.PushSubscriptions.SingleAsync(d => d.Id == owner.DeviceId);
        var now = factory.Time.GetUtcNow();
        await scope.ServiceProvider.GetRequiredService<NotificationDeliverer>().QueueAsync(device, NotificationKind.CoachReview,
            subject ?? owner.PlanId, EventKey, now, now.AddDays(1), CancellationToken.None);
    }

    private static async Task Flush(RemindersFactory factory, Owner owner)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<NotificationDeliverer>().FlushAsync(CancellationToken.None, owner.DeviceId);
    }

    [Fact]
    public async Task A_deferred_review_uses_the_delivery_local_day_and_current_units_without_duplicate_sends()
    {
        await using var factory = new RemindersFactory();
        var owner = await CreateOwner(factory, new TimeOnly(22, 0), new TimeOnly(0, 30));
        var monday = new DateOnly(2026, 10, 12); // Monday is gym-only; Tuesday has a 6 km easy run.
        factory.Time.SetUtcNow(Local(monday, 22, 15));
        await Queue(factory, owner);
        await Flush(factory, owner);
        factory.Push.To(owner.Endpoint).ShouldBeEmpty();

        // Change preferences after enqueue: the push must use the runner's choice at actual delivery.
        (await owner.Client.PutAsJsonAsync(ReminderClients.Url("/api/v1/me"), new
        {
            displayName = "Synthetic runner",
            timeZone = "Africa/Johannesburg",
            units = "Miles",
            weeklyEmails = false,
            acceptPrivacyNotice = true,
        })).EnsureSuccessStatusCode();

        factory.Time.SetUtcNow(Local(monday.AddDays(1), 0, 29));
        await Flush(factory, owner);
        factory.Push.To(owner.Endpoint).ShouldBeEmpty();
        factory.Time.SetUtcNow(Local(monday.AddDays(1), 0, 30)); // It is still Monday in UTC.
        factory.Time.GetUtcNow().UtcDateTime.DayOfWeek.ShouldBe(DayOfWeek.Monday);
        await Task.WhenAll(Flush(factory, owner), Flush(factory, owner));
        await Queue(factory, owner);
        await Flush(factory, owner);

        var message = factory.Push.To(owner.Endpoint).ShouldHaveSingleItem();
        message.Title.ShouldBe("Your coach's week is ready");
        message.Body.ShouldBe($"Today: Easy run · 3.7 mi. {ReviewBody}");
        message.Url.ShouldBe("/?view=home");
        message.Body.ShouldNotContain("Synthetic");
        message.Body.ShouldNotContain("Strength");
        message.Body.ShouldNotContain("/km");
        message.Body.ShouldNotContain("/mi");
        await using var checkScope = factory.Services.CreateAsyncScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var delivery = await checkDb.NotificationDeliveries.Where(d => d.DeviceId == owner.DeviceId && d.Kind == NotificationKind.CoachReview)
            .SingleAsync();
        delivery.ClaimedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task Sunday_evenings_review_arrives_that_evening_even_during_quiet_hours()
    {
        await using var factory = new RemindersFactory();
        var owner = await CreateOwner(factory, new TimeOnly(22, 0), new TimeOnly(6, 0));
        factory.Time.SetUtcNow(Local(new DateOnly(2026, 10, 11), 22, 11));
        await Queue(factory, owner);
        await Flush(factory, owner);
        factory.Push.To(owner.Endpoint).ShouldHaveSingleItem().Title.ShouldBe("Your coach's week is ready");
    }

    [Theory]
    [InlineData("2026-10-12", "Today: Strength")]
    [InlineData("2026-10-13", "Today: Easy run · 6 km")]
    [InlineData("2026-10-14", "Recovery day")]
    public async Task The_review_identifies_run_gym_and_rest_days_without_disclosing_private_instructions(string date, string summary)
    {
        await using var factory = new RemindersFactory();
        var owner = await CreateOwner(factory);
        factory.Time.SetUtcNow(Local(DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture), 7));
        await Queue(factory, owner);
        await Flush(factory, owner);

        var message = factory.Push.To(owner.Endpoint).ShouldHaveSingleItem();
        message.Title.ShouldBe("Your coach's week is ready");
        message.Body.ShouldBe($"{summary}. {ReviewBody}");
        message.Body.ShouldNotContain("Synthetic");
        message.Body.ShouldNotContain("confidential");
        message.Body.ShouldNotContain("/km");
        message.Body.ShouldNotContain("RPE");
    }

    [Fact]
    public async Task A_review_delivered_after_the_plan_ends_does_not_invent_a_current_workout()
    {
        await using var factory = new RemindersFactory();
        var owner = await CreateOwner(factory);
        factory.Time.SetUtcNow(Local(new DateOnly(2026, 11, 9), 7));
        await Queue(factory, owner);
        await Flush(factory, owner);

        var message = factory.Push.To(owner.Endpoint).ShouldHaveSingleItem();
        message.Title.ShouldBe("Your coach's week is ready");
        message.Body.ShouldBe(ReviewBody);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_archived_or_other_runners_plan_cannot_supply_a_review_notification(bool otherRunner)
    {
        await using var factory = new RemindersFactory();
        var owner = await CreateOwner(factory);
        var other = await CreateOwner(factory);
        factory.Time.SetUtcNow(Local(new DateOnly(2026, 10, 13), 7));
        await Queue(factory, owner, otherRunner ? other.PlanId : owner.PlanId);
        if (!otherRunner)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            (await db.SavedPlans.SingleAsync(p => p.Id == owner.PlanId)).Archive();
            await db.SaveChangesAsync();
        }

        await Flush(factory, owner);
        factory.Push.To(owner.Endpoint).ShouldBeEmpty();
        factory.Push.To(other.Endpoint).ShouldBeEmpty();
    }
}
