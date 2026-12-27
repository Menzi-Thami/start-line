using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>
/// A runner with no watch and nothing to upload, week by week through the API: ticks and ratings alone move the training,
/// and one timed run is enough to be offered a faster goal.
/// </summary>
public sealed class AdaptiveRunnerTests
{
    private static Uri Url(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue($"{response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    private static async Task<(HttpClient Client, Guid Plan)> Runner(AutomaticTotalsFactory factory)
    {
        factory.Time.SetUtcNow(new(2026, 10, 8, 10, 0, 0, TimeSpan.Zero));
        var client = factory.CreateClient().As(Guid.NewGuid().ToString());
        await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "No watch QA", timeZone = "Africa/Johannesburg", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }));
        var saved = await Json(await client.PostAsJsonAsync(Url("/api/v1/me/plans"), new
        {
            plan = new
            {
                raceName = "Adaptive Half",
                distanceKm = 21.0975,
                raceDate = "2027-02-07",
                goalTime = "02:00:00",
                runDays = new[] { "Tuesday", "Thursday", "Saturday", "Sunday" },
                longRunDay = "Sunday",
                currentWeeklyKm = 40,
                planFrom = "2026-10-08",
                version = 3,
            },
        }));
        return (client, saved.GetProperty("id").GetGuid());
    }

    private static bool Hard(string type) => type is "Hills" or "Fartlek" or "Intervals" or "Tempo" or "CruiseIntervals" or "ProgressionRun" or "RacePace";

    /// <summary>Runs one whole week as planned with the hard sessions feeling easy, then takes the Monday review.</summary>
    private static async Task<JsonElement> StrongWeek(AutomaticTotalsFactory factory, HttpClient client, Guid plan, JsonElement week, bool timeTrial = false)
    {
        var monday = DateOnly.Parse(week.GetProperty("startDate").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        factory.Time.SetUtcNow(new(monday.AddDays(6).ToDateTime(new TimeOnly(16, 0)), TimeSpan.Zero));
        var saved = (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}")))).GetProperty("plan");
        var trialled = false;
        foreach (var run in saved.GetProperty("weeks").EnumerateArray().Single(w => w.GetProperty("startDate").GetString() == monday.ToString("O", System.Globalization.CultureInfo.InvariantCulture))
            .GetProperty("sessions").EnumerateArray().Where(s => s.GetProperty("type").GetString() is not "Strength"))
        {
            var (date, type) = (run.GetProperty("date").GetString(), run.GetProperty("type").GetString()!);
            var replaced = timeTrial && !trialled && Hard(type);
            await Json(await client.PutAsJsonAsync(Url($"/api/v1/me/plans/{plan}/check-ins/{date}/{type}"), new { status = replaced ? "Skipped" : "Done", effort = replaced ? (int?)null : 3 }));
            if (!replaced) continue;
            trialled = true;
            await Json(await client.PutAsJsonAsync(Url($"/api/v1/me/plans/{plan}/check-ins/additional/{Guid.NewGuid()}/{date}/Tempo"),
                new { status = "Done", effort = 9, distanceKm = 10, duration = "00:51:30" }));
        }

        trialled.ShouldBe(timeTrial);
        factory.Time.SetUtcNow(new(monday.AddDays(7).ToDateTime(new TimeOnly(5, 0)), TimeSpan.Zero));
        var preview = await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}/coach/proposal?recovery=Ready")));
        var applied = await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/coach/apply"), new { token = preview.GetProperty("token").GetString(), recovery = "Ready" }));
        return applied.GetProperty("proposed").GetProperty("coaching").EnumerateArray().Last();
    }

    private static async Task<JsonElement> Offer(HttpClient client, Guid plan) => await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}/goal/proposal")));

    [Fact]
    public async Task Ratings_step_the_training_up_and_a_time_trial_earns_a_faster_goal()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, plan) = await Runner(factory);
        // Three full weeks, the lighter one the plan always follows them with, then the week with the time trial.
        var weeks = (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}")))).GetProperty("plan").GetProperty("weeks").EnumerateArray().ToList();
        var lighter = weeks.FindIndex(4, w => w.GetProperty("isCutback").GetBoolean());
        weeks.Skip(lighter - 3).Take(3).ShouldAllBe(w => !w.GetProperty("isCutback").GetBoolean());
        await StrongWeek(factory, client, plan, weeks[lighter - 3]);
        await StrongWeek(factory, client, plan, weeks[lighter - 2]);
        var third = await StrongWeek(factory, client, plan, weeks[lighter - 1]);

        third.GetProperty("verdict").GetString().ShouldBe("Thriving");
        // How it felt can change the training, never the goal: that needs a time.
        (await Offer(client, plan)).GetProperty("suggestedGoal").ValueKind.ShouldBe(JsonValueKind.Null);

        (await StrongWeek(factory, client, plan, weeks[lighter])).GetProperty("verdict").GetString().ShouldBe("OnTrack");
        var tried = await StrongWeek(factory, client, plan, weeks[lighter + 1], timeTrial: true);
        tried.GetProperty("verdict").GetString().ShouldBe("Thriving");
        tried.GetProperty("fitness").ValueKind.ShouldBe(JsonValueKind.String);

        var offer = await Offer(client, plan);
        var goal = TimeSpan.Parse(offer.GetProperty("suggestedGoal").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        goal.ShouldBeInRange(TimeSpan.FromMinutes(113), TimeSpan.FromMinutes(118));
        // A no is kept with the plan, not the device, until the evidence moves or the goal does.
        (await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/goal/decline"), new { token = offer.GetProperty("token").GetString() }))).GetProperty("currentGoal").GetString().ShouldBe("02:00:00");
        (await Offer(client, plan)).GetProperty("suggestedGoal").ValueKind.ShouldBe(JsonValueKind.Null);
        (await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/goal/apply"), new { token = offer.GetProperty("token").GetString() })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using (var forget = factory.Services.CreateScope())
        {
            await forget.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.Where(p => p.Id == plan).ExecuteUpdateAsync(p => p.SetProperty(x => x.DeclinedGoal, (TimeSpan?)null));
        }

        offer = await Offer(client, plan);
        (await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/goal/apply"), new { token = offer.GetProperty("token").GetString() })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Offer(client, plan)).GetProperty("suggestedGoal").ValueKind.ShouldBe(JsonValueKind.Null);

        // What the coach decided is kept with the call, so the plan reads the same tomorrow.
        using var scope = factory.Services.CreateScope();
        var calls = await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().CoachWeeks.AsNoTracking().Where(w => w.SavedPlanId == plan).ToListAsync();
        calls.Count.ShouldBe(5);
        calls.ShouldAllBe(c => c.GoalSeconds == 7200 && c.Durability != null);
    }

    [Fact]
    public async Task Agreeing_to_a_slower_goal_after_a_rebuild_is_asked_once()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, plan) = await Runner(factory);
        factory.Time.SetUtcNow(new(2027, 1, 7, 6, 0, 0, TimeSpan.Zero));
        var rebuilt = await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/replan"), new { replanFrom = "2027-01-07", setback = "Injury", recentWeeklyKm = (double?)null }));
        rebuilt.GetProperty("inputs").GetProperty("replanGoal").GetString().ShouldBe("02:00:00");
        var slower = rebuilt.GetProperty("plan").GetProperty("suggestedGoal").GetString().ShouldNotBeNull();

        // Exactly what Plan's button sends: the same answers with the suggested goal.
        var inputs = System.Text.Json.Nodes.JsonNode.Parse(rebuilt.GetProperty("inputs").GetRawText())!.AsObject();
        inputs["goalTime"] = slower;
        await Json(await client.PostAsJsonAsync(Url("/api/v1/me/plans"), new { plan = inputs, replaceCurrent = true }));

        var after = await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}")));
        after.GetProperty("inputs").GetProperty("goalTime").GetString().ShouldBe(slower);
        after.GetProperty("inputs").GetProperty("replanGoal").GetString().ShouldBe("02:00:00");
        after.GetProperty("plan").GetProperty("suggestedGoal").ValueKind.ShouldBe(JsonValueKind.Null);
        (await Offer(client, plan)).GetProperty("suggestedGoal").ValueKind.ShouldBe(JsonValueKind.Null);
    }
}
