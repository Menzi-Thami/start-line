using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>
/// A held Strava run completes its planned session on read, through the API, the database and the sync worker: nothing is
/// stored, the runner's word wins, and the completion lapses with the cached copy or the connection.
/// </summary>
[Collection(StravaInSeries.Name)]
public sealed class StravaCompletionTests
{
    // Wednesday evening in Johannesburg: the week of 19 October is behind the runner.
    private static readonly DateTimeOffset Wednesday = new(2026, 10, 28, 16, 0, 0, TimeSpan.Zero);
    private static long nextAthlete = 80_000;

    private static Uri Url(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue(body);
        return JsonDocument.Parse(body).RootElement;
    }

    private sealed record Planned(StravaApiFactory Factory, HttpClient Client, long Athlete, Guid PlanId, IReadOnlyList<JsonElement> Sessions)
    {
        public JsonElement On(string date) => Sessions.Single(s => s.GetProperty("date").GetString() == date && s.GetProperty("type").GetString() != "Strength");

        public async Task<JsonElement> Completions() => await Json(await Client.GetAsync(Url($"/api/v1/me/plans/{PlanId}/strava-completions")));

        public async Task<JsonElement> CheckIns() => await Json(await Client.GetAsync(Url($"/api/v1/me/plans/{PlanId}/check-ins")));

        public async Task<int> AdherenceDone() =>
            (await Json(await Client.GetAsync(Url($"/api/v1/me/plans/{PlanId}/insights")))).GetProperty("trends").GetProperty("adherence").GetProperty("done").GetInt32();

        public Task<HttpResponseMessage> CheckIn(string date, string status) =>
            Client.PutAsJsonAsync(Url($"/api/v1/me/plans/{PlanId}/check-ins/{date}/{On(date).GetProperty("type").GetString()}"), new { status, effort = (int?)null });

        /// <summary>Strava has a run, and tells Taperday, which fetches it.</summary>
        public async Task<long> Synced(DateTimeOffset start, double metres, double secondsPerKm = 360)
        {
            var id = Factory.Strava.AddRun(Athlete, start, metres, secondsPerKm);
            (await Push("activity", id, "create")).StatusCode.ShouldBe(HttpStatusCode.OK);
            await Factory.SyncAsync();
            return id;
        }

        public Task<HttpResponseMessage> Push(string objectType, long objectId, string aspect, object? updates = null) =>
            Factory.CreateClient().PostAsJsonAsync(Url($"/api/v1/webhooks/strava/{StravaApiFactory.HookSecret}"), new Dictionary<string, object?>
            {
                ["object_type"] = objectType,
                ["object_id"] = objectId,
                ["aspect_type"] = aspect,
                ["owner_id"] = Athlete,
                ["subscription_id"] = StravaApiFactory.SubscriptionId,
                ["event_time"] = Factory.Time.GetUtcNow().ToUnixTimeSeconds(),
                ["updates"] = updates ?? new { },
            });
    }

    /// <summary>
    /// A runner in Johannesburg on a 10K plan from 19 October (runs Monday, Tuesday, Wednesday, Friday and Sunday, strength
    /// on Thursday, Saturday off), with Strava connected.
    /// </summary>
    private static async Task<Planned> Runner(StravaApiFactory factory)
    {
        factory.Time.SetUtcNow(Wednesday);
        var client = factory.CreateClient().As(Guid.NewGuid().ToString());
        await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "Synthetic runner", timeZone = "Africa/Johannesburg", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }));
        var athlete = Interlocked.Increment(ref nextAthlete);
        var authorize = await Json(await client.PostAsync(Url("/api/v1/me/sync/strava/authorize"), null));
        var state = Uri.UnescapeDataString(new Uri(authorize.GetProperty("authorizeUrl").GetString()!).Query.Split("state=")[1]);
        await Json(await client.PostAsJsonAsync(Url("/api/v1/me/sync/strava"), new { code = FakeStravaApi.CodeFor(athlete), state, scope = "read,activity:read_all" }));
        await factory.SyncAsync();
        var saved = await Json(await client.PostAsJsonAsync(Url("/api/v1/me/plans"), new
        {
            plan = new
            {
                raceName = "Flexible 10K",
                distanceKm = 10,
                raceDate = "2026-12-20",
                goalTime = "00:52:00",
                runDays = new[] { "Monday", "Tuesday", "Wednesday", "Friday", "Sunday" },
                longRunDay = "Sunday",
                currentWeeklyKm = 40,
                planFrom = "2026-10-19",
                strengthDays = new[] { "Thursday" },
                version = 2,
            },
        }));
        var id = saved.GetProperty("id").GetGuid();
        var plan = (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{id}")))).GetProperty("plan");
        return new(factory, client, athlete, id, [.. plan.GetProperty("weeks").EnumerateArray().SelectMany(w => w.GetProperty("sessions").EnumerateArray())]);
    }

    /// <summary>08:00 in Johannesburg on that day.</summary>
    private static DateTimeOffset Morning(string date) => new(DateOnly.Parse(date, CultureInfo.InvariantCulture).ToDateTime(new TimeOnly(6, 0)), TimeSpan.Zero);

    private static double Metres(JsonElement session, double share = 1) => session.GetProperty("distanceKm").GetDouble() * 1000 * share;

    [Fact]
    public async Task A_synced_run_completes_its_session_on_read_without_storing_a_check_in_and_repeated_syncs_change_nothing()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);
        (await runner.AdherenceDone()).ShouldBe(0);

        var id = await runner.Synced(Morning("2026-10-19"), Metres(runner.On("2026-10-19"), 0.6));

        var completions = await runner.Completions();
        var completion = completions.EnumerateArray().ShouldHaveSingleItem();
        completion.GetProperty("date").GetString().ShouldBe("2026-10-19");
        completion.GetProperty("sessionType").GetString().ShouldBe(runner.On("2026-10-19").GetProperty("type").GetString());
        completion.GetProperty("state").GetString().ShouldBe("Completed");
        completion.GetProperty("measure").GetString().ShouldBe("Distance");
        completion.GetProperty("feedback").GetString().ShouldBe("Shorter");
        completion.GetProperty("actualKm").GetDouble().ShouldBe(Metres(runner.On("2026-10-19"), 0.6) / 1000, tolerance: 0.01);
        completion.GetProperty("cachedUntil").GetDateTimeOffset().ShouldBe(Wednesday.AddDays(7));
        (await runner.CheckIns()).GetArrayLength().ShouldBe(0);
        (await runner.AdherenceDone()).ShouldBe(1);

        // The webhook again, an edit, and a catch-up: still one completion, and still nothing written.
        await runner.Push("activity", id, "create");
        await runner.Push("activity", id, "update", new { title = "Morning run" });
        await factory.SyncAsync();
        (await runner.Completions()).GetRawText().ShouldBe(completions.GetRawText());
        (await runner.CheckIns()).GetArrayLength().ShouldBe(0);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        (await db.SessionCheckIns.CountAsync(c => c.SavedPlanId == runner.PlanId)).ShouldBe(0);
    }

    [Fact]
    public async Task An_unmarked_hard_run_gives_the_outlook_a_time_that_lapses_with_the_synced_copy()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);
        foreach (var day in new[] { "2026-10-22", "2026-10-23", "2026-10-24", "2026-10-26" }) await runner.Synced(Morning(day), 8000, 410);
        (await Outlook()).GetProperty("outlook").GetProperty("status").GetString().ShouldBe("InsufficientEvidence");

        await runner.Synced(Morning("2026-10-27"), 6000, 300);
        var response = await runner.Client.GetAsync(Url($"/api/v1/me/plans/{runner.PlanId}/outlook"));
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var found = await Json(response);
        found.GetProperty("runs").GetInt32().ShouldBe(5);
        found.GetProperty("outlook").GetProperty("status").GetString().ShouldBe("Estimate");
        found.GetProperty("suggestedFinishSeconds").ValueKind.ShouldBe(JsonValueKind.Null, "a time taken as a goal is kept, so it can't come from a synced run");
        found.GetProperty("outlook").GetProperty("confidence").GetString().ShouldBe("Low");
        found.GetProperty("outlook").GetProperty("goalSeconds").GetInt32().ShouldBe(52 * 60);
        var types = (await Json(await runner.Client.GetAsync(Url("/api/v1/me/activities")))).EnumerateArray()
            .ToDictionary(a => a.GetProperty("localDate").GetString()!, a => a.GetProperty("detected").GetProperty("type").GetString());
        types["2026-10-27"].ShouldBe("TimeTrial");
        types["2026-10-26"].ShouldBe("Easy");

        factory.Time.Advance(TimeSpan.FromDays(8));
        (await Outlook()).GetProperty("runs").GetInt32().ShouldBe(0);

        async Task<JsonElement> Outlook() => await Json(await runner.Client.GetAsync(Url($"/api/v1/me/plans/{runner.PlanId}/outlook")));
    }

    [Fact]
    public async Task Synced_runs_stay_in_the_outlook_for_weeks_because_they_are_fetched_again()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);
        foreach (var day in new[] { "2026-10-22", "2026-10-23", "2026-10-24", "2026-10-26" }) await runner.Synced(Morning(day), 8000, 410);

        for (var day = 0; day < 21; day++)
        {
            factory.Time.Advance(TimeSpan.FromDays(1));
            await factory.SyncAsync();
        }

        (await Json(await runner.Client.GetAsync(Url($"/api/v1/me/plans/{runner.PlanId}/outlook")))).GetProperty("runs").GetInt32().ShouldBe(4);
    }

    /// <summary>Each client is a separate session, as a phone and a laptop are.</summary>
    [Fact]
    public async Task A_race_goal_follows_the_runner_to_another_device_and_survives_replacing_the_plan_for_the_same_race()
    {
        await using var factory = new StravaApiFactory();
        factory.Time.SetUtcNow(Wednesday);
        var subject = Guid.NewGuid().ToString();
        var phone = await SignedIn(subject);
        var id = await Save(phone, "00:52:00", replace: false);
        await Json(await phone.PutAsJsonAsync(Url($"/api/v1/me/plans/{id}/race-aim"), new { aim = "00:45:00" }));

        var laptop = factory.CreateClient().As(subject);
        (await Aim(laptop, id)).ShouldBe("00:45:00");
        var replaced = await Save(laptop, "00:50:00", replace: true);
        (await Aim(phone, replaced)).ShouldBe("00:45:00");

        // Another account on the same laptop sees nothing of it.
        var other = await SignedIn(Guid.NewGuid().ToString());
        (await other.GetAsync(Url($"/api/v1/me/plans/{replaced}/outlook"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Aim(other, await Save(other, "00:52:00", replace: false))).ShouldBeNull();

        async Task<HttpClient> SignedIn(string who)
        {
            var client = factory.CreateClient().As(who);
            await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "Synthetic runner", timeZone = "Africa/Johannesburg", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }));
            return client;
        }

        async Task<Guid> Save(HttpClient client, string goal, bool replace) => (await Json(await client.PostAsJsonAsync(Url("/api/v1/me/plans"), new
        {
            replaceCurrent = replace,
            plan = new { raceName = "Flexible 10K", distanceKm = 10, raceDate = "2026-12-20", goalTime = goal, runDays = new[] { "Monday", "Wednesday", "Friday", "Sunday" }, longRunDay = "Sunday", currentWeeklyKm = 40 },
        }))).GetProperty("id").GetGuid();

        async Task<string?> Aim(HttpClient client, Guid plan) =>
            (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}/outlook")))).GetProperty("raceAim").GetString();
    }

    [Fact]
    public async Task A_race_goal_is_saved_with_the_plan_and_changes_no_training()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);
        var plan = Url($"/api/v1/me/plans/{runner.PlanId}");
        var before = (await Json(await runner.Client.GetAsync(plan))).GetProperty("plan").GetRawText();

        (await Put("00:45:00")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Aim()).ShouldBe("00:45:00");
        (await Json(await runner.Client.GetAsync(plan))).GetProperty("plan").GetRawText().ShouldBe(before);

        (await Put("00:01:00")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Aim()).ShouldBe("00:45:00");
        (await Put(null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Aim()).ShouldBeNull();

        Task<HttpResponseMessage> Put(string? aim) => runner.Client.PutAsJsonAsync(Url($"/api/v1/me/plans/{runner.PlanId}/race-aim"), new { aim });
        async Task<string?> Aim() => (await Json(await runner.Client.GetAsync(Url($"/api/v1/me/plans/{runner.PlanId}/outlook")))).GetProperty("raceAim").GetString();
    }

    [Fact]
    public async Task The_runners_own_answer_wins_a_skip_is_shown_as_a_conflict_and_removing_it_brings_the_completion_back()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);
        await runner.Synced(Morning("2026-10-20"), Metres(runner.On("2026-10-20")));

        await Json(await runner.CheckIn("2026-10-20", "Skipped"));
        (await runner.Completions()).EnumerateArray().ShouldHaveSingleItem().GetProperty("state").GetString().ShouldBe("Conflict");
        (await runner.AdherenceDone()).ShouldBe(0);

        await Json(await runner.CheckIn("2026-10-20", "Done"));
        (await runner.Completions()).EnumerateArray().ShouldHaveSingleItem().GetProperty("state").GetString().ShouldBe("Recorded");
        (await runner.AdherenceDone()).ShouldBe(1);

        var type = runner.On("2026-10-20").GetProperty("type").GetString();
        (await runner.Client.DeleteAsync(Url($"/api/v1/me/plans/{runner.PlanId}/check-ins/2026-10-20/{type}"))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await runner.Completions()).EnumerateArray().ShouldHaveSingleItem().GetProperty("state").GetString().ShouldBe("Completed");
    }

    [Fact]
    public async Task When_the_cached_copy_lapses_a_session_falls_back_to_what_the_runner_ticked()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);
        await runner.Synced(Morning("2026-10-19"), Metres(runner.On("2026-10-19")));
        await runner.Synced(Morning("2026-10-20"), Metres(runner.On("2026-10-20")));
        // "Keep this tick" on Tuesday: a plain Done, the runner's own.
        await Json(await runner.CheckIn("2026-10-20", "Done"));
        var held = (await runner.Completions()).EnumerateArray().ToArray();
        held.Length.ShouldBe(2);
        held.Single(c => c.GetProperty("date").GetString() == "2026-10-20").GetProperty("state").GetString().ShouldBe("Recorded");
        var own = (await runner.CheckIns()).EnumerateArray().ShouldHaveSingleItem();
        own.GetProperty("activityId").ValueKind.ShouldBe(JsonValueKind.Null);
        own.GetProperty("distanceKm").ValueKind.ShouldBe(JsonValueKind.Null);
        own.GetProperty("duration").ValueKind.ShouldBe(JsonValueKind.Null);
        (await runner.AdherenceDone()).ShouldBe(2);

        // Strava access is lost without Taperday hearing, so a week of refreshes fails and the copies lapse.
        factory.Strava.Revoke(runner.Athlete);
        for (var day = 1; day <= 7; day++)
        {
            factory.Time.Advance(TimeSpan.FromDays(1));
            await factory.SyncAsync();
        }

        (await runner.Completions()).GetArrayLength().ShouldBe(0);
        var kept = (await runner.CheckIns()).EnumerateArray().ShouldHaveSingleItem();
        kept.GetProperty("date").GetString().ShouldBe("2026-10-20");
        kept.GetProperty("status").GetString().ShouldBe("Done");
        (await runner.AdherenceDone()).ShouldBe(1);
    }

    [Fact]
    public async Task Disconnect_keeps_the_runners_own_distance_and_does_not_rewrite_the_plan()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);
        var path = $"/api/v1/me/plans/{runner.PlanId}";
        var type = runner.On("2026-10-19").GetProperty("type").GetString();
        await runner.Synced(Morning("2026-10-19"), Metres(runner.On("2026-10-19")));
        await Json(await runner.Client.PutAsJsonAsync(Url($"{path}/check-ins/2026-10-19/{type}"),
            new { status = "Done", effort = 3, distanceKm = 7.25, duration = "00:48:00" }));
        var before = (await Json(await runner.Client.GetAsync(Url(path)))).GetProperty("plan").GetRawText();
        await Json(await runner.Client.DeleteAsync(Url("/api/v1/me/sync/strava")));
        var outlook = await Json(await runner.Client.GetAsync(Url($"{path}/outlook")));
        outlook.GetProperty("runs").GetInt32().ShouldBe(1);
        outlook.GetProperty("stravaRuns").GetInt32().ShouldBe(0);
        outlook.GetProperty("longestRunKm").GetDouble().ShouldBe(7.25);
        (await Json(await runner.Client.GetAsync(Url(path)))).GetProperty("plan").GetRawText().ShouldBe(before);
    }

    [Fact]
    public async Task Disconnecting_strava_removes_its_completions_at_once()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);
        await runner.Synced(Morning("2026-10-19"), Metres(runner.On("2026-10-19")));
        (await runner.Completions()).GetArrayLength().ShouldBe(1);
        (await OutlookRuns()).ShouldBe(1);

        await Json(await runner.Client.DeleteAsync(Url("/api/v1/me/sync/strava")));

        (await OutlookRuns()).ShouldBe(0);
        (await runner.Completions()).GetArrayLength().ShouldBe(0);
        (await runner.AdherenceDone()).ShouldBe(0);

        async Task<int> OutlookRuns() =>
            (await Json(await runner.Client.GetAsync(Url($"/api/v1/me/plans/{runner.PlanId}/outlook")))).GetProperty("runs").GetInt32();
    }

    [Fact]
    public async Task Revoking_access_on_strava_removes_its_completions()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);
        await runner.Synced(Morning("2026-10-19"), Metres(runner.On("2026-10-19")));

        factory.Strava.Revoke(runner.Athlete);
        await runner.Push("athlete", runner.Athlete, "update", new { authorized = "false" });
        await factory.SyncAsync();

        (await runner.Completions()).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task A_run_arriving_days_late_completes_the_session_of_the_runners_local_day()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);

        // 22:30 UTC on Tuesday is half past midnight on Wednesday in Johannesburg; it arrives a week later.
        await runner.Synced(new DateTimeOffset(2026, 10, 20, 22, 30, 0, TimeSpan.Zero), Metres(runner.On("2026-10-21")));

        var completion = (await runner.Completions()).EnumerateArray().ShouldHaveSingleItem();
        completion.GetProperty("date").GetString().ShouldBe("2026-10-21");
        completion.GetProperty("sessionType").GetString().ShouldBe(runner.On("2026-10-21").GetProperty("type").GetString());
        completion.GetProperty("feedback").GetString().ShouldBe("Near");
    }

    [Fact]
    public async Task Uploading_the_file_of_a_synced_run_counts_it_once_as_the_runners_own_upload()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);
        var start = Morning("2026-10-19");
        var metres = Metres(runner.On("2026-10-19"));
        await runner.Synced(start, metres);

        var bytes = new ByteArrayContent(FitFiles.Run(start.UtcDateTime, metres, 360));
        bytes.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var file = new MultipartFormDataContent { { bytes, "file", "run.fit" } };
        (await runner.Client.PostAsync(Url("/api/v1/me/activities"), file)).StatusCode.ShouldBe(HttpStatusCode.Created);
        await factory.SyncAsync();

        (await Json(await runner.Client.GetAsync(Url("/api/v1/me/activities")))).GetArrayLength().ShouldBe(1);
        (await runner.Completions()).GetArrayLength().ShouldBe(0);
        (await runner.AdherenceDone()).ShouldBe(1);
    }

    [Fact]
    public async Task Strength_and_rest_days_two_runs_in_a_day_and_trivial_runs_complete_nothing()
    {
        await using var factory = new StravaApiFactory();
        var runner = await Runner(factory);

        await runner.Synced(Morning("2026-10-22"), 8000); // Thursday: strength only
        await runner.Synced(Morning("2026-10-24"), 8000); // Saturday: rest
        await runner.Synced(Morning("2026-10-23"), 5000); // Friday, twice: which one was the session?
        await runner.Synced(Morning("2026-10-23").AddHours(9), 6000);
        await runner.Synced(Morning("2026-10-25"), 500); // Sunday: 500 m in 3 minutes

        (await runner.Completions()).GetArrayLength().ShouldBe(0);
        (await runner.AdherenceDone()).ShouldBe(0);
    }
}
