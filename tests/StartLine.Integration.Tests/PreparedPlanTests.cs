using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using StartLine.Application.Features.Notifications;
using StartLine.Application.Features.PrivatePlans;
using StartLine.Domain.Notifications;
using StartLine.Domain.Plans;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>A plan made for one runner waits in their account with its walkthrough, and changes nothing until they accept it.</summary>
[Collection(RemindersInSeries.Name)]
public sealed class PreparedPlanTests
{
    private const string Prepared = "/api/v1/me/private-prescriptions/prepared";
    private const string Greeting = "Hey Sam, your new plan is waiting for you 😉";

    private sealed record Owner(HttpClient Client, Guid RunnerId, Guid PreparedId);

    /// <summary>Made-up words for a made-up plan; a real runner's walkthrough never belongs in this repository.</summary>
    public static string Walkthrough(string greeting = Greeting) => JsonSerializer.Serialize(new
    {
        greeting,
        pages = new object[]
        {
            new { scene = "Hello", title = "This is your plan", lines = new[] { "One race, one plan. Tap Next and we’ll show you how it works." } },
            new { scene = "Program", title = "Your weeks", lines = new[] { "Each bar is a week of running. The flag is your race." } },
            new { scene = "Reasons", title = "Why it looks like this", lines = new[] { "It starts from what you already run, and it leaves room to rest." } },
            new { scene = "Easy", title = "Easy runs", lines = new[] { "Run slowly enough to chat." }, facts = new[] { new { label = "Pace", value = "6:00 to 7:00 per km" }, new { label = "Feels like", value = "You can talk" } } },
            new { scene = "LongRun", title = "Long runs", lines = new[] { "Start slowly and stay relaxed." } },
            new { scene = "Strong", title = "Strong runs", lines = new[] { "Run the hard part, jog, then go again." } },
            new { scene = "Goal", title = "Goal pace", lines = new[] { "One even speed, from start to finish." } },
            new { scene = "TimeTrial", title = "Time trial", lines = new[] { "As fast as you can hold." } },
            new { scene = "Hills", title = "Hills", lines = new[] { "Same effort, slower pace." } },
            new { scene = "Rest", title = "Rest", lines = new[] { "You get fitter while you rest." } },
            new { scene = "Race", title = "Race day", lines = new[] { "Start steady. Finish strong." } },
        },
    });

    public static string Plan()
    {
        var plan = PrivatePrescriptionTests.Payload();
        plan["chooseDays"] = true;
        return plan.ToJsonString();
    }

    private static async Task<Owner> Create(RemindersFactory factory, bool entitled = true, string? walkthrough = null, string? plan = null)
    {
        var client = await factory.SignedUp("Africa/Johannesburg");
        var runnerId = (await client.GetFromJsonAsync<JsonElement>(ReminderClients.Url("/api/v1/me"))).GetProperty("id").GetGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        if (entitled) (await db.Runners.SingleAsync(r => r.Id == runnerId)).SetPrivatePrescriptionsEnabled(true);
        var prepared = PreparedPlan.Create(runnerId, plan ?? Plan(), walkthrough ?? Walkthrough(), factory.Time.GetUtcNow());
        db.PreparedPlans.Add(prepared);
        await db.SaveChangesAsync();
        return new(client, runnerId, prepared.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Its_email_goes_once_to_its_runner_and_is_tried_again_only_when_it_was_refused(bool tooSlow)
    {
        await using var factory = new RecapFactory();
        var address = $"{Guid.NewGuid():N}@example.com";
        var client = factory.CreateClient().As(Guid.NewGuid().ToString(), address);
        (await client.PutAsJsonAsync(ReminderClients.Url("/api/v1/me"), new { displayName = "Sam", timeZone = "Africa/Johannesburg", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true })).EnsureSuccessStatusCode();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            var runner = await db.Runners.SingleAsync(r => r.Email == address);
            runner.SetPrivatePrescriptionsEnabled(true);
            var walkthrough = new PlanWalkthrough(Greeting, [new(WalkthroughScene.Hello, "This is your plan", ["Tap Next."])],
                new("Your new plan is ready", [new("Hi Sam, it starts from <your> runs."), new("Any four.", "Pick your days")]));
            db.PreparedPlans.Add(PreparedPlan.Create(runner.Id, Plan(), JsonSerializer.Serialize(walkthrough, PrivatePlanFiles.Strict), factory.Time.GetUtcNow()));
            await db.SaveChangesAsync();
        }

        factory.Mail.FailuresFor[address] = 1;
        factory.Mail.TimesOut = tooSlow;
        for (var i = 0; i < 3; i++)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<WaitingPlanEmails>().SendAsync(CancellationToken.None);
            factory.Mail.To(address).Count.ShouldBe(i == 0 || tooSlow ? 0 : 1);
        }

        if (tooSlow) return;

        var mail = factory.Mail.To(address).Single();
        mail.Subject.ShouldBe("Your new plan is ready");
        mail.Text.ShouldBe("Hi Sam, it starts from <your> runs.\n\nPick your days: Any four.\n\nSee my plan: https://taperday.run/?view=home\n");
        mail.Html.ShouldContain("starts from &lt;your&gt; runs");
    }

    private static async Task<HttpResponseMessage> Preview(HttpClient client, Guid id, object? days = null) =>
        await client.PostAsJsonAsync(ReminderClients.Url($"{Prepared}/{id}/preview"), new { days });

    private static Task<HttpResponseMessage> Accept(HttpClient client, JsonElement preview) => client.PostAsJsonAsync(
        ReminderClients.Url($"/api/v1/me/private-prescriptions/{preview.GetProperty("importId").GetGuid()}/activate"),
        new { token = preview.GetProperty("token").GetString(), consentToReplace = true });

    [Fact]
    public async Task It_waits_with_its_walkthrough_and_becomes_current_on_their_own_days_only_when_they_accept()
    {
        await using var factory = new RemindersFactory();
        var owner = await Create(factory);
        (await owner.Client.GetFromJsonAsync<JsonElement>(ReminderClients.Url("/api/v1/me"))).GetProperty("privatePlans").GetBoolean().ShouldBeTrue();

        var waiting = await owner.Client.GetFromJsonAsync<JsonElement>(ReminderClients.Url(Prepared));
        waiting.GetProperty("greeting").GetString().ShouldBe(Greeting);
        waiting.GetProperty("accepted").GetBoolean().ShouldBeFalse();
        waiting.GetProperty("weeks").EnumerateArray().Last().GetProperty("raceKm").GetDouble().ShouldBe(10);
        waiting.GetProperty("pages").EnumerateArray().Select(p => p.GetProperty("scene").GetString()).ShouldContain("LongRun");

        var response = await Preview(owner.Client, owner.PreparedId, new { runDays = new[] { "Monday", "Wednesday", "Saturday" }, longRunDay = "Saturday" });
        response.EnsureSuccessStatusCode();
        var preview = await ReminderClients.Json(response);
        preview.GetProperty("days").GetProperty("longRunDay").GetString().ShouldBe("Saturday");
        (await owner.Client.GetFromJsonAsync<JsonElement>(ReminderClients.Url("/api/v1/me/plans"))).GetArrayLength().ShouldBe(0);

        var accepted = await Accept(owner.Client, preview);
        accepted.EnsureSuccessStatusCode();
        var planId = (await ReminderClients.Json(accepted)).GetProperty("planId").GetGuid();

        // Still there to watch again, but not to accept twice.
        (await owner.Client.GetFromJsonAsync<JsonElement>(ReminderClients.Url(Prepared))).GetProperty("accepted").GetBoolean().ShouldBeTrue();
        (await Preview(owner.Client, owner.PreparedId)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var export = await owner.Client.GetFromJsonAsync<JsonElement>(ReminderClients.Url("/api/v1/me/export"));
        export.GetProperty("preparedPlan").GetProperty("acceptedPlanId").GetGuid().ShouldBe(planId);

        // It goes with the account.
        (await owner.Client.DeleteAsync(ReminderClients.Url("/api/v1/me"))).IsSuccessStatusCode.ShouldBeTrue();
        await using var scope = factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().PreparedPlans.AnyAsync(p => p.Id == owner.PreparedId)).ShouldBeFalse();
    }

    [Fact]
    public async Task Only_its_own_runner_with_private_plans_switched_on_can_see_or_open_it()
    {
        await using var factory = new RemindersFactory();
        var owner = await Create(factory);
        var other = await Create(factory);
        var off = await Create(factory, entitled: false);

        (await Preview(other.Client, owner.PreparedId)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await off.Client.GetAsync(ReminderClients.Url(Prepared))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Preview(off.Client, off.PreparedId)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_plan_taken_back_or_corrected_while_it_was_open_is_not_accepted(bool takenBack)
    {
        await using var factory = new RemindersFactory();
        var owner = await Create(factory);
        var preview = await ReminderClients.Json(await Preview(owner.Client, owner.PreparedId));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var row = scope.ServiceProvider.GetRequiredService<StartLineDbContext>().PreparedPlans.Where(p => p.Id == owner.PreparedId);
            if (takenBack) await row.ExecuteDeleteAsync();
            else await row.ExecuteUpdateAsync(p => p.SetProperty(x => x.Plan, x => x.Plan + " "));
        }

        (await Accept(owner.Client, preview)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await owner.Client.GetFromJsonAsync<JsonElement>(ReminderClients.Url("/api/v1/me/plans"))).GetArrayLength().ShouldBe(0);
        if (!takenBack) (await Accept(owner.Client, await ReminderClients.Json(await Preview(owner.Client, owner.PreparedId)))).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task It_can_be_opened_days_after_it_was_made_even_when_its_days_are_fixed()
    {
        await using var factory = new RemindersFactory();
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 10, 9, 0, 0, TimeSpan.Zero));
        var owner = await Create(factory, plan: PrivatePrescriptionTests.Payload().ToJsonString());
        var response = await Preview(owner.Client, owner.PreparedId);
        response.EnsureSuccessStatusCode();
        (await ReminderClients.Json(response)).GetProperty("plan").GetProperty("startDate").GetString().ShouldBe("2026-10-10");
    }

    [Theory]
    [InlineData("{\"greeting\":\"Hi\",\"pages\":[]}")]
    [InlineData("{\"greeting\":\"Hi\",\"pages\":[{\"scene\":\"Unknown\",\"title\":\"A\",\"lines\":[\"B\"]}]}")]
    [InlineData("{\"greeting\":\"Hi\",\"greeting\":\"Hey\",\"pages\":[{\"scene\":\"Rest\",\"title\":\"A\",\"lines\":[\"B\"]}]}")]
    [InlineData("not json")]
    public async Task A_walkthrough_that_cannot_be_read_is_left_out_instead_of_breaking_Home(string walkthrough)
    {
        await using var factory = new RemindersFactory();
        var owner = await Create(factory, walkthrough: walkthrough);
        (await owner.Client.GetAsync(ReminderClients.Url(Prepared))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_plan_that_cannot_be_read_says_so_and_changes_nothing()
    {
        await using var factory = new RemindersFactory();
        var owner = await Create(factory, plan: "{\"surprise\":1}");
        (await Preview(owner.Client, owner.PreparedId)).IsSuccessStatusCode.ShouldBeFalse();
        (await owner.Client.GetAsync(ReminderClients.Url(Prepared))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_phone_that_allows_notifications_hears_about_it_once_with_only_the_greeting()
    {
        await using var factory = new RemindersFactory();
        // Added in the evening: it goes out at once, and only once.
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 8, 20, 0, 0, TimeSpan.Zero));
        var owner = await Create(factory);
        var endpoint = RemindersFactory.NewEndpoint();
        var subscription = JsonSerializer.SerializeToElement(RemindersFactory.Subscription(endpoint)).EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
        subscription["preferences"] = new NotificationPreferencesDto(false, false, false, false, false, new TimeOnly(18, 0), null, null);
        subscription["morningReminders"] = false;
        (await owner.Client.PutAsJsonAsync(ReminderClients.Url("/api/v1/me/reminders/devices"), subscription)).EnsureSuccessStatusCode();

        for (var i = 0; i < 3; i++)
        {
            if (i == 1) factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 9, 6, 1, 0, TimeSpan.Zero));
            await using var scope = factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IReminderRunner>().RunDueAsync(CancellationToken.None);
        }

        await using var check = factory.Services.CreateAsyncScope();
        var delivery = await check.ServiceProvider.GetRequiredService<StartLineDbContext>().NotificationDeliveries
            .SingleAsync(d => d.SubjectId == owner.PreparedId && d.Kind == NotificationKind.PlanWaiting);
        delivery.ClaimedAt.ShouldNotBeNull();
        var message = factory.Push.To(endpoint).ShouldHaveSingleItem();
        message.Title.ShouldBe(Greeting);
        message.Body.ShouldBe("Tap to see what’s in it and how to run it.");
        message.Url.ShouldBe("/?view=home");
    }
}
