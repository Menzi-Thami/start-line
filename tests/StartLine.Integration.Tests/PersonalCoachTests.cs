using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>
/// The personal coach end to end on a disposable local database: synthetic runners, a synthetic private plan and a fake
/// watch account. Never Garmin, never a real runner.
/// </summary>
public class PersonalCoachTests
{
    private static readonly DateTimeOffset MondayMorning = new(2026, 10, 19, 7, 0, 0, TimeSpan.Zero);
    private static string Url(string path) => "https://localhost" + path;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue(body);
        return JsonDocument.Parse(body).RootElement;
    }

    private static async Task<(HttpClient Client, Guid RunnerId, Guid PlanId)> RunnerWithPrivatePlan(PersonalCoachFactory factory)
    {
        var subject = Guid.NewGuid().ToString();
        var client = factory.CreateClient().As(subject);
        await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "Synthetic runner", timeZone = "Etc/UTC", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }));
        Guid runnerId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            var runner = await db.Runners.SingleAsync(r => r.IdentitySubject == subject);
            runner.SetPrivatePrescriptionsEnabled(true);
            await db.SaveChangesAsync();
            runnerId = runner.Id;
        }

        var preview = await Json(await client.PostAsJsonAsync(Url("/api/v1/me/private-prescriptions/preview"), PrivatePrescriptionTests.Payload()));
        var activated = await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/private-prescriptions/{preview.GetProperty("importId").GetGuid()}/activate"),
            new { token = preview.GetProperty("token").GetString(), consentToReplace = true }));
        return (client, runnerId, activated.GetProperty("planId").GetGuid());
    }

    private static async Task<double> Km(HttpClient client, Guid planId, string date)
    {
        var plan = (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{planId}")))).GetProperty("plan");
        return plan.GetProperty("weeks").EnumerateArray().SelectMany(w => w.GetProperty("sessions").EnumerateArray())
            .Single(s => s.GetProperty("date").GetString() == date && s.GetProperty("type").GetString() != "Strength").GetProperty("distanceKm").GetDouble();
    }

    private static async Task<bool> RunDue(PersonalCoachFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPersonalCoach>().RunDueAsync(factory.Time.GetUtcNow(), CancellationToken.None);
    }

    [Fact]
    public async Task A_hard_week_with_short_sleep_makes_this_week_lighter_in_place_once_and_only_for_the_coached_runner()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        var (other, _, otherPlanId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);

        (await RunDue(factory)).ShouldBeTrue();
        (await RunDue(factory)).ShouldBeFalse();   // claimed: once a week, however often it runs

        (await Km(owner, planId, "2026-10-20")).ShouldBe(5.1, 0.001);
        (await Km(owner, planId, "2026-10-18")).ShouldBe(6);                 // already run: unchanged
        (await Km(other, otherPlanId, "2026-10-20")).ShouldBe(6);            // someone else's plan: untouched
        var coach = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("latest").GetProperty("verdict").GetString().ShouldBe("Ease");
        coach.GetProperty("latest").GetProperty("change").GetProperty("kind").GetString().ShouldBe("LighterWeek");
        coach.GetProperty("changes").GetArrayLength().ShouldBe(1);
        (await other.GetAsync(Url("/api/v1/me/personal-coach"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var export = await Json(await owner.GetAsync(Url("/api/v1/me/export")));
        export.GetProperty("personalCoach").GetArrayLength().ShouldBe(1);
        export.GetProperty("plans").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == planId)
            .GetProperty("prescriptionChanges").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task Off_unless_switched_on_and_outside_monday_morning_it_does_nothing()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;

        factory.Time.SetUtcNow(MondayMorning.AddHours(-3));   // 04:00: too early
        (await RunDue(factory)).ShouldBeFalse();
        factory.Coach.Enabled = false;
        factory.Time.SetUtcNow(MondayMorning);
        (await RunDue(factory)).ShouldBeFalse();
        (await owner.GetAsync(Url("/api/v1/me/personal-coach"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);
    }

    [Fact]
    public async Task When_the_watch_account_is_down_the_week_is_retried_and_the_plan_stays_as_it_was()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        factory.Data.Down = true;

        (await RunDue(factory)).ShouldBeFalse();
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);

        factory.Data.Down = false;
        (await RunDue(factory)).ShouldBeTrue();
        (await Km(owner, planId, "2026-10-20")).ShouldBe(5.1, 0.001);
    }
}

public sealed class FakePersonalCoachSettings : IPersonalCoachSettings
{
    public bool Enabled { get; set; } = true;

    public Guid? RunnerId { get; set; }

    public int? MaxHeartRate { get; set; } = 196;
}

/// <summary>A made-up watch account: four easy weeks, then a week with three times the load and five-hour nights.</summary>
public sealed class FakePersonalTrainingData : IPersonalTrainingData
{
    public bool Down { get; set; }

    public Task<PersonalTrainingData> ReadAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        if (Down) throw new HttpRequestException("Synthetic outage");
        var reviewed = last.AddDays(-6);
        var runs = new List<PersonalRun>();
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            if (day.DayOfWeek is not (DayOfWeek.Tuesday or DayOfWeek.Thursday or DayOfWeek.Sunday)) continue;
            runs.Add(new PersonalRun(day, 6, day >= reviewed ? 300 : 70, Easy(6)));
        }

        var recovery = Enumerable.Range(0, last.DayNumber - first.DayNumber + 1).Select(i => first.AddDays(i))
            .Select(d => new PersonalRecovery(d, 54, true, d >= reviewed ? 5 : 7)).ToList();
        return Task.FromResult(new PersonalTrainingData(runs, recovery));
    }

    private static List<ActivitySample> Easy(double km)
    {
        var samples = new List<ActivitySample>();
        for (var t = 0; t * 1000.0 / 420 <= km * 1000; t += 5) samples.Add(new ActivitySample(TimeSpan.FromSeconds(t), t * 1000.0 / 420, null, 140));
        return samples;
    }
}

public sealed class PersonalCoachFactory : StartLineApiFactory
{
    public FakePersonalCoachSettings Coach { get; } = new();

    public FakePersonalTrainingData Data { get; } = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.RemoveAll<IPersonalCoachSettings>();
        services.AddSingleton<IPersonalCoachSettings>(Coach);
        services.RemoveAll<IPersonalTrainingData>();
        services.AddSingleton<IPersonalTrainingData>(Data);
        // The test drives the runner itself, on the test clock.
        var worker = services.Single(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
            && d.ImplementationType?.Name == "PersonalCoachWorker");
        services.Remove(worker);
    }
}
