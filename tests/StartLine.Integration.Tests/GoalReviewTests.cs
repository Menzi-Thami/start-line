using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Domain.Coaching;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>A suggested goal through the API: offered on evidence, previewed, then taken without losing any history.</summary>
public sealed class GoalReviewTests
{
    // Thursday of week 7: a normal training week, after six weeks a runner could have logged.
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 6, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly ThisWeek = new(2026, 11, 16);
    private static Uri Url(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private static async Task<(HttpClient Client, Guid Plan)> HalfMarathoner(AutomaticTotalsFactory factory)
    {
        factory.Time.SetUtcNow(Now);
        var client = factory.CreateClient().As(Guid.NewGuid().ToString());
        await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "Goal QA", timeZone = "Africa/Johannesburg", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }));
        var saved = await Json(await client.PostAsJsonAsync(Url("/api/v1/me/plans"), new
        {
            plan = new
            {
                raceName = "Goal Half",
                distanceKm = 21.0975,
                raceDate = "2027-02-07",
                goalTime = "02:00:00",
                runDays = new[] { "Tuesday", "Thursday", "Saturday", "Sunday" },
                longRunDay = "Sunday",
                currentWeeklyKm = 32,
                planFrom = "2026-10-01",
                version = 3,
            },
        }));
        return (client, saved.GetProperty("id").GetGuid());
    }

    private static async Task Calls(AutomaticTotalsFactory factory, Guid plan, CoachVerdict verdict, TimeSpan fitness, params int[] weeksAgo)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        foreach (var ago in weeksAgo)
            db.CoachWeeks.Add(CoachWeek.From(plan, CoachDecision.AsPlanned(ThisWeek.AddDays(-7 * ago), verdict, CoachReason.FasterThanPlanned) with { Fitness = fitness }));
        await db.SaveChangesAsync();
    }

    private static Task<HttpResponseMessage> Apply(HttpClient client, Guid plan, string? token) =>
        client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/goal/apply"), new { token });

    private static List<JsonElement> Sessions(JsonElement plan) =>
        [.. plan.GetProperty("weeks").EnumerateArray().SelectMany(w => w.GetProperty("sessions").EnumerateArray())];

    [Fact]
    public async Task Chosen_limit_requires_its_own_preview_and_preserves_past_sessions()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, plan) = await HalfMarathoner(factory);
        var url = Url($"/api/v1/me/plans/{plan}/goal/apply");
        const string chosenAim = "01:55:00";
        var preview = await Json(await client.PostAsJsonAsync(url, new { chosenAim }));
        var token = preview.GetProperty("token").GetString();
        preview.GetProperty("proposed").GetProperty("goalTime").GetString().ShouldBe("01:54:59");
        (await client.PostAsJsonAsync(url, new { chosenAim = "01:45:00", token })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var before = await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}")));
        before.GetProperty("inputs").GetProperty("goalTime").GetString().ShouldBe("02:00:00");
        await Json(await client.PostAsJsonAsync(url, new { chosenAim, token }));
        var after = await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}")));
        after.GetProperty("inputs").GetProperty("goalTime").GetString().ShouldBe("01:54:59");
        static List<JsonElement> Past(JsonElement saved) => Sessions(saved.GetProperty("plan"))
            .Where(s => string.CompareOrdinal(s.GetProperty("date").GetString(), "2026-11-19") < 0).ToList();
        var original = Past(before);
        var kept = Past(after);
        original.ShouldNotBeEmpty();
        kept.Count.ShouldBe(original.Count);
        for (var i = 0; i < original.Count; i++)
        {
            // History freezes the old zone as an explicit target when one was previously implicit.
            var session = JsonNode.Parse(kept[i].GetRawText())!.AsObject();
            if (!original[i].TryGetProperty("targetPace", out _)) session.Remove("targetPace");
            JsonNode.DeepEquals(session, JsonNode.Parse(original[i].GetRawText())).ShouldBeTrue();
        }
    }

    [Theory]
    [InlineData("00:55:00")]
    [InlineData("06:00:00")]
    public async Task A_time_nobody_could_run_or_need_is_refused_like_everywhere_else(string chosenAim)
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, plan) = await HalfMarathoner(factory);
        var response = await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/goal/apply"), new { chosenAim });
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("errors").GetProperty("chosenAim")[0].GetString().ShouldNotBeNull().ShouldContain("faster than the world record");
    }

    [Fact]
    public async Task The_preview_of_a_chosen_time_keeps_the_runners_time_away()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, plan) = await HalfMarathoner(factory);
        var time = new { from = "2026-12-14", back = "2026-12-26", reason = "Holiday", activity = "Rest" };
        var away = await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/breaks/preview"), time));
        (await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/breaks"), new Dictionary<string, object?> { ["break"] = time, ["token"] = away.GetProperty("token").GetString() })).EnsureSuccessStatusCode();
        var url = Url($"/api/v1/me/plans/{plan}/goal/apply");
        const string chosenAim = "01:55:00";
        var preview = await Json(await client.PostAsJsonAsync(url, new { chosenAim }));
        await Json(await client.PostAsJsonAsync(url, new { chosenAim, token = preview.GetProperty("token").GetString() }));
        var after = await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}")));
        static List<(string?, string?, double)> Runs(JsonElement of) =>
            [.. Sessions(of).Select(s => (s.GetProperty("date").GetString(), s.GetProperty("type").GetString(), s.GetProperty("distanceKm").GetDouble()))];
        Runs(preview.GetProperty("proposed")).ShouldBe(Runs(after.GetProperty("plan")));
        Runs(after.GetProperty("plan")).ShouldNotContain(r => string.CompareOrdinal(r.Item1, "2026-12-14") >= 0 && string.CompareOrdinal(r.Item1, "2026-12-26") < 0 && r.Item3 > 0);
    }

    [Fact]
    public async Task Three_strong_weeks_upgrade_the_goal_and_keep_everything_the_runner_has_done()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, plan) = await HalfMarathoner(factory);
        await Calls(factory, plan, CoachVerdict.Thriving, TimeSpan.FromMinutes(115), 2, 1, 0);
        var before = await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}")));
        var past = Sessions(before.GetProperty("plan")).Where(s => string.CompareOrdinal(s.GetProperty("date").GetString(), "2026-11-19") < 0).ToList();
        var logged = past.Last(s => s.GetProperty("type").GetString() is not ("Strength" or "Rest"));
        var date = logged.GetProperty("date").GetString();
        var type = logged.GetProperty("type").GetString();
        await Json(await client.PutAsJsonAsync(Url($"/api/v1/me/plans/{plan}/check-ins/{date}/{type}"), new { status = "Done", effort = 4 }));

        var offer = await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}/goal/proposal")));

        offer.GetProperty("currentGoal").GetString().ShouldBe("02:00:00");
        offer.GetProperty("suggestedGoal").GetString().ShouldBe("01:55:00");
        offer.GetProperty("proposed").GetProperty("goalTime").GetString().ShouldBe("01:55:00");
        (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}")))).GetProperty("plan").ToString().ShouldBe(before.GetProperty("plan").ToString());

        (await Apply(client, plan, offer.GetProperty("token").GetString())).StatusCode.ShouldBe(HttpStatusCode.OK);

        var after = await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}")));
        after.GetProperty("inputs").GetProperty("goalTime").GetString().ShouldBe("01:55:00");
        after.GetProperty("inputs").GetProperty("runDays").ToString().ShouldBe(before.GetProperty("inputs").GetProperty("runDays").ToString());
        after.GetProperty("plan").GetProperty("race").ToString().ShouldBe(before.GetProperty("plan").GetProperty("race").ToString());
        after.GetProperty("coaching").GetArrayLength().ShouldBe(3);
        // Every run already behind them is still on the day it was run, as the same kind of session.
        Sessions(after.GetProperty("plan")).Take(past.Count).Select(s => (s.GetProperty("date").GetString(), s.GetProperty("type").GetString()))
            .ShouldBe(past.Select(s => (s.GetProperty("date").GetString(), s.GetProperty("type").GetString())));
        var entry = (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}/check-ins")))).EnumerateArray().ShouldHaveSingleItem();
        entry.GetProperty("date").GetString().ShouldBe(date);
        entry.GetProperty("prescribedKm").GetDouble().ShouldBe(logged.GetProperty("distanceKm").GetDouble(), 0.01);

        // Agreed once: it isn't asked again, and the old preview can't be replayed.
        (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}/goal/proposal")))).GetProperty("suggestedGoal").ValueKind.ShouldBe(JsonValueKind.Null);
        (await Apply(client, plan, offer.GetProperty("token").GetString())).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_slower_goal_is_only_offered_when_training_has_been_a_struggle()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, plan) = await HalfMarathoner(factory);
        // Easy recordings point to a slow race on their own; the training itself has gone to plan.
        await Calls(factory, plan, CoachVerdict.OnTrack, TimeSpan.FromMinutes(150), 1);
        (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}/goal/proposal")))).GetProperty("suggestedGoal").ValueKind.ShouldBe(JsonValueKind.Null);

        await Calls(factory, plan, CoachVerdict.Struggling, TimeSpan.FromMinutes(150), 0);
        var offer = await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}/goal/proposal")));

        TimeSpan.Parse(offer.GetProperty("suggestedGoal").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(TimeSpan.FromHours(2));
        (await Apply(client, plan, offer.GetProperty("token").GetString())).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}/goal/proposal")))).GetProperty("suggestedGoal").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Strong_weeks_with_a_gap_between_them_are_not_a_streak()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, plan) = await HalfMarathoner(factory);
        await Calls(factory, plan, CoachVerdict.Thriving, TimeSpan.FromMinutes(115), 4, 2, 0);

        (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}/goal/proposal")))).GetProperty("suggestedGoal").ValueKind.ShouldBe(JsonValueKind.Null);
        (await Apply(client, plan, new string('A', 64))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Another_runner_can_neither_see_nor_take_the_goal()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (_, plan) = await HalfMarathoner(factory);
        await Calls(factory, plan, CoachVerdict.Thriving, TimeSpan.FromMinutes(115), 2, 1, 0);
        var (other, _) = await HalfMarathoner(factory);

        (await other.GetAsync(Url($"/api/v1/me/plans/{plan}/goal/proposal"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Apply(other, plan, new string('A', 64))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
