using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>Weeks already run stay exactly as they were asked for, whatever the runner changes about the plan afterwards.</summary>
public sealed class PastTrainingTests
{
    private const string Today = "2026-11-18";
    private static Uri Url(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue($"{response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    private static async Task<(HttpClient Client, Guid Plan, JsonElement Saved)> Runner(AutomaticTotalsFactory factory)
    {
        factory.Time.SetUtcNow(new(2026, 10, 8, 10, 0, 0, TimeSpan.Zero));
        var client = factory.CreateClient().As(Guid.NewGuid().ToString());
        await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "History QA", timeZone = "Africa/Johannesburg", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }));
        var id = (await Json(await client.PostAsJsonAsync(Url("/api/v1/me/plans"), new
        {
            plan = new
            {
                raceName = "History Half",
                distanceKm = 21.0975,
                raceDate = "2027-02-07",
                goalTime = "02:00:00",
                runDays = new[] { "Tuesday", "Thursday", "Saturday", "Sunday" },
                longRunDay = "Sunday",
                currentWeeklyKm = 40,
                planFrom = "2026-10-08",
                version = 3,
            },
        }))).GetProperty("id").GetGuid();
        factory.Time.SetUtcNow(new(2026, 11, 18, 10, 0, 0, TimeSpan.Zero));
        return (client, id, await Read(client, id));
    }

    private static async Task<JsonElement> Read(HttpClient client, Guid id) => await Json(await client.GetAsync(Url($"/api/v1/me/plans/{id}")));

    /// <summary>Every session, each with the pace it asks for: its own once it's history, otherwise its zone's in the plan.</summary>
    private static List<string> Sessions(JsonElement saved, bool past)
    {
        var plan = saved.GetProperty("plan");
        var paces = plan.GetProperty("paces").EnumerateArray().ToDictionary(p => p.GetProperty("zone").GetString()!, p => p.GetRawText());
        return [.. plan.GetProperty("weeks").EnumerateArray().SelectMany(w => w.GetProperty("sessions").EnumerateArray())
            .Where(s => string.CompareOrdinal(s.GetProperty("date").GetString(), Today) < 0 == past).Select(s =>
            {
                var node = JsonNode.Parse(s.GetRawText())!.AsObject();
                var target = node["targetPace"]?.ToJsonString() ?? (s.GetProperty("zone").GetString() is { } zone ? paces[zone] : null);
                node.Remove("targetPace");
                return node.ToJsonString() + target;
            })];
    }

    private static object Edit(JsonElement saved, Action<JsonObject> change, string? answers = null)
    {
        var inputs = JsonNode.Parse(saved.GetProperty("inputs").GetRawText())!.AsObject();
        change(inputs);
        return new { plan = inputs, replaceCurrent = true, expectedPlanId = saved.GetProperty("id").GetGuid(), expectedAnswers = answers ?? saved.GetProperty("answers").GetString() };
    }

    [Fact]
    public async Task A_new_goal_new_days_and_a_replan_leave_every_past_session_as_it_was()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, id, first) = await Runner(factory);
        var history = Sessions(first, past: true);
        history.Count.ShouldBe(17);

        await Json(await client.PostAsJsonAsync(Url("/api/v1/me/plans"), Edit(first, i => i["goalTime"] = "01:50:00")));
        var faster = await Read(client, id);
        Sessions(faster, past: true).ShouldBe(history);
        Sessions(faster, past: false).ShouldNotBe(Sessions(first, past: false));

        // Again, from a goal that already moved once: still the first plan's sessions, not the second's.
        await Json(await client.PostAsJsonAsync(Url("/api/v1/me/plans"), Edit(faster, i => { i["goalTime"] = "02:10:00"; i["runDays"] = new JsonArray("Monday", "Wednesday", "Friday", "Sunday"); })));
        Sessions(await Read(client, id), past: true).ShouldBe(history);

        await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{id}/replan"), new { replanFrom = Today, setback = "Illness" }));
        Sessions(await Read(client, id), past: true).ShouldBe(history);
        await Json(await client.DeleteAsync(Url($"/api/v1/me/plans/{id}/replan")));
        Sessions(await Read(client, id), past: true).ShouldBe(history);
        // What a stored session loses on the way to the database and back, it would lose for good.
        using (var scope = factory.Services.CreateScope())
        {
            var past = (await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.AsNoTracking().SingleAsync(p => p.Id == id)).Past.ShouldNotBeNull();
            PastTrainingJson.Write(PastTrainingJson.Read(PastTrainingJson.Write(past))).ShouldBe(PastTrainingJson.Write(past));
            past.Weeks.SelectMany(w => w.Sessions).ShouldContain(s => s.Steps != null);
        }

        (await client.GetAsync(Url("/api/v1/me/export"))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_edit_from_an_old_copy_cannot_undo_a_newer_one()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, id, phone) = await Runner(factory);
        await Json(await client.PostAsJsonAsync(Url("/api/v1/me/plans"), Edit(phone, i => i["strengthDays"] = new JsonArray("Monday"))));

        var stale = await client.PostAsJsonAsync(Url("/api/v1/me/plans"), Edit(phone, i => i["goalTime"] = "01:55:00"));
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var latest = await Read(client, id);
        latest.GetProperty("inputs").GetProperty("goalTime").GetString().ShouldBe("02:00:00");
        latest.GetProperty("inputs").GetProperty("strengthDays").GetArrayLength().ShouldBe(1);

        await Json(await client.PostAsJsonAsync(Url("/api/v1/me/plans"), Edit(latest, i => i["goalTime"] = "01:55:00")));
        (await Read(client, id)).GetProperty("inputs").GetProperty("strengthDays").GetArrayLength().ShouldBe(1);
    }
}
