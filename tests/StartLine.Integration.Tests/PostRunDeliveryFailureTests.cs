using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Application.Features.Notifications;
using StartLine.Domain.Activities;
using StartLine.Domain.Notifications;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

[Collection(RemindersInSeries.Name)]
public sealed class PostRunDeliveryFailureTests
{
    private static Activity Recording(Guid runner, DateTimeOffset now) => Activity.Record(runner,
        new ActivityRecording(now.AddMinutes(-30), ActivityKind.Run,
            [new(TimeSpan.Zero, 0), new(TimeSpan.FromMinutes(25), 5000)], DeviceTotals.None),
        DateOnly.FromDateTime(now.UtcDateTime), [], ActivityOrigin.Strava(123456, now, false));

    private static async Task Offer(RemindersFactory factory, Guid id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var run = await db.Activities.SingleAsync(a => a.Id == id);
        await scope.ServiceProvider.GetRequiredService<RunCelebrator>().OfferAsync(run, CancellationToken.None);
    }

    [Fact]
    public async Task An_unreadable_device_does_not_stop_another_devices_post_run_notification()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var runner = (await client.GetFromJsonAsync<JsonElement>(ReminderClients.Url("/api/v1/me"))).GetProperty("id").GetGuid();
        var first = RemindersFactory.NewEndpoint();
        var second = RemindersFactory.NewEndpoint();
        await client.TurnOn(first);
        await client.TurnOn(second);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        try
        {
            var devices = await db.PushSubscriptions.Where(d => d.RunnerId == runner && d.RunCongratulations).ToListAsync();
            var expected = devices[0].DeviceKey == ReminderClients.KeyOf(first) ? second : first;
            devices[0].Reconnect(devices[0].DeviceKey, new("unreadable", "unreadable", "unreadable"));
            var run = Recording(runner, factory.Time.GetUtcNow());
            db.Activities.Add(run);
            await db.SaveChangesAsync();

            await Offer(factory, run.Id);
            factory.Push.To(expected).ShouldHaveSingleItem().Url.ShouldContain(run.Id.ToString());
            (await db.NotificationDeliveries.CountAsync(d => d.SubjectId == run.Id)).ShouldBe(2);
            (await db.PushSubscriptions.CountAsync(d => d.RunnerId == runner)).ShouldBe(2); // Retain the explicit repair path.
            await Offer(factory, run.Id);
            factory.Push.To(expected).Count.ShouldBe(1);
        }
        finally { await db.Runners.Where(r => r.Id == runner).ExecuteDeleteAsync(); }
    }

    [Fact]
    public async Task A_failed_queue_write_keeps_the_run_available_for_a_later_offer_without_duplicate_pushes()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var runner = (await client.GetFromJsonAsync<JsonElement>(ReminderClients.Url("/api/v1/me"))).GetProperty("id").GetGuid();
        var endpoint = RemindersFactory.NewEndpoint();
        await client.TurnOn(endpoint);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var run = Recording(runner, factory.Time.GetUtcNow());
        db.Activities.Add(run);
        await db.SaveChangesAsync();
        var constraint = $"CK_PostRunQueueTest_{Guid.NewGuid():N}";
        // Test-only DDL on guarded loopback SQL: reject this synthetic event before it can be sent.
        var add = $"ALTER TABLE [NotificationDeliveries] ADD CONSTRAINT [{constraint}] CHECK ([SubjectId] <> '{run.Id:D}')";
        var drop = $"ALTER TABLE [NotificationDeliveries] DROP CONSTRAINT [{constraint}]";
        var installed = false;
        try
        {
            await db.Database.ExecuteSqlRawAsync(add);
            installed = true;
            await Should.ThrowAsync<DbUpdateException>(() => Offer(factory, run.Id));
            factory.Push.Sent.ShouldBeEmpty();
            (await db.NotificationDeliveries.CountAsync(d => d.SubjectId == run.Id)).ShouldBe(0);
            var celebrated = await db.Activities.AsNoTracking().Where(a => a.Id == run.Id).Select(a => a.Celebrated).SingleAsync();
            await db.Database.ExecuteSqlRawAsync(drop);
            installed = false;
            celebrated.ShouldBeFalse();

            await Offer(factory, run.Id);
            await Offer(factory, run.Id);
            factory.Push.To(endpoint).ShouldHaveSingleItem();
            (await db.NotificationDeliveries.CountAsync(d => d.SubjectId == run.Id)).ShouldBe(1);
        }
        finally
        {
            if (installed) await db.Database.ExecuteSqlRawAsync(drop);
            await db.Runners.Where(r => r.Id == runner).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Concurrent_offers_share_one_device_event_and_one_send()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var runner = (await client.GetFromJsonAsync<JsonElement>(ReminderClients.Url("/api/v1/me"))).GetProperty("id").GetGuid();
        var endpoint = RemindersFactory.NewEndpoint();
        await client.TurnOn(endpoint);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        try
        {
            var run = Recording(runner, factory.Time.GetUtcNow());
            db.Activities.Add(run);
            await db.SaveChangesAsync();
            using var first = factory.Services.CreateScope();
            using var second = factory.Services.CreateScope();
            var one = await first.ServiceProvider.GetRequiredService<StartLineDbContext>().Activities.SingleAsync(a => a.Id == run.Id);
            var two = await second.ServiceProvider.GetRequiredService<StartLineDbContext>().Activities.SingleAsync(a => a.Id == run.Id);
            await Task.WhenAll(
                first.ServiceProvider.GetRequiredService<RunCelebrator>().OfferAsync(one, CancellationToken.None),
                second.ServiceProvider.GetRequiredService<RunCelebrator>().OfferAsync(two, CancellationToken.None));
            factory.Push.To(endpoint).ShouldHaveSingleItem();
            (await db.NotificationDeliveries.CountAsync(d => d.SubjectId == run.Id)).ShouldBe(1);
        }
        finally { await db.Runners.Where(r => r.Id == runner).ExecuteDeleteAsync(); }
    }

    [Fact]
    public async Task Finishing_a_partial_queue_does_not_replay_a_device_event_already_sent()
    {
        await using var factory = new RemindersFactory();
        var client = await factory.SignedUp();
        var runner = (await client.GetFromJsonAsync<JsonElement>(ReminderClients.Url("/api/v1/me"))).GetProperty("id").GetGuid();
        var firstEndpoint = RemindersFactory.NewEndpoint();
        var secondEndpoint = RemindersFactory.NewEndpoint();
        await client.TurnOn(firstEndpoint);
        await client.TurnOn(secondEndpoint);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var run = Recording(runner, factory.Time.GetUtcNow());
        db.Activities.Add(run);
        await db.SaveChangesAsync();
        var devices = await db.PushSubscriptions.Where(d => d.RunnerId == runner).ToListAsync();
        var constraint = $"CK_PartialRunQueueTest_{Guid.NewGuid():N}";
        var add = $"ALTER TABLE [NotificationDeliveries] ADD CONSTRAINT [{constraint}] CHECK ([DeviceId] <> '{devices[1].Id:D}')";
        var drop = $"ALTER TABLE [NotificationDeliveries] DROP CONSTRAINT [{constraint}]";
        var installed = false;
        try
        {
            // An independent queue worker may already have sent one device before a producer resumes.
            var deliverer = scope.ServiceProvider.GetRequiredService<NotificationDeliverer>();
            await deliverer.QueueAsync(devices[0], NotificationKind.RunCongratulations, run.Id, run.Id.ToString("N"),
                factory.Time.GetUtcNow(), factory.Time.GetUtcNow().AddDays(1), CancellationToken.None);
            await deliverer.FlushAsync(CancellationToken.None, devices[0].Id);
            factory.Push.Sent.Count.ShouldBe(1);
            await db.Database.ExecuteSqlRawAsync(add);
            installed = true;
            await Should.ThrowAsync<DbUpdateException>(() => Offer(factory, run.Id));
            (await db.Activities.AsNoTracking().Where(a => a.Id == run.Id).Select(a => a.Celebrated).SingleAsync()).ShouldBeFalse();
            factory.Push.Sent.Count.ShouldBe(1);
            await db.Database.ExecuteSqlRawAsync(drop);
            installed = false;

            await Offer(factory, run.Id);
            await Offer(factory, run.Id);
            factory.Push.To(firstEndpoint).ShouldHaveSingleItem();
            factory.Push.To(secondEndpoint).ShouldHaveSingleItem();
            (await db.NotificationDeliveries.CountAsync(d => d.SubjectId == run.Id)).ShouldBe(2);
        }
        finally
        {
            if (installed) await db.Database.ExecuteSqlRawAsync(drop);
            await db.Runners.Where(r => r.Id == runner).ExecuteDeleteAsync();
        }
    }
}
