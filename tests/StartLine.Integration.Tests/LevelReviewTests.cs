using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Domain.Activities;
using StartLine.Domain.Plans;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>Easy, Medium and Hard through the API: compared before a plan is built, then changed in one under way without touching what's been run.</summary>
public sealed class LevelReviewTests
{
    private const string Plans = "/api/v1/me/plans";

    // Thursday of week 7 of a plan that started on Monday 12 October, so a change starts on the 30th.
    private static readonly DateTimeOffset Thursday = new(2026, 11, 26, 6, 0, 0, TimeSpan.Zero);
    private const string NextMonday = "2026-11-30";
    private const string SavedOver = "Saving over your plan for this race can’t make it easier or harder. Open your saved plan and use Change my plan to see what you can change.";
    private static long nextRun = 7_000_000;

    private static Uri Url(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue(body);
        return JsonDocument.Parse(body).RootElement;
    }

    private static async Task Refused(HttpResponseMessage response, HttpStatusCode status, string message)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, body);
        JsonDocument.Parse(body).RootElement.GetProperty("detail").GetString().ShouldBe(message);
    }

    private static Dictionary<string, object?> Marathon(string? level = "Medium", string? workouts = null, int version = 5) => new()
    {
        ["raceName"] = "Synthetic Marathon",
        ["distanceKm"] = 42.195,
        ["raceDate"] = "2027-02-28",
        ["goalTime"] = "04:00:00",
        ["runDays"] = new[] { "Tuesday", "Wednesday", "Thursday", "Saturday", "Sunday" },
        ["longRunDay"] = "Sunday",
        ["currentWeeklyKm"] = 40,
        ["planFrom"] = "2026-10-08",
        ["version"] = version,
        ["level"] = level,
        ["workouts"] = workouts,
    };

    private static Dictionary<string, object?> Half(string level = "Medium") => new(Marathon(level))
    {
        ["raceName"] = "Synthetic Half",
        ["distanceKm"] = 21.0975,
        ["raceDate"] = "2027-01-31",
        ["goalTime"] = "01:55:00",
    };

    private static async Task<(HttpClient Client, Guid Runner)> Runner(StartLineApiFactory factory, DateTimeOffset? now = null)
    {
        if (factory.Time.GetUtcNow() < (now ?? Thursday)) factory.Time.SetUtcNow(now ?? Thursday);
        var client = factory.CreateClient().As(Guid.NewGuid().ToString());
        var profile = await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "Synthetic runner", timeZone = "Africa/Johannesburg", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }));
        return (client, profile.GetProperty("id").GetGuid());
    }

    private static async Task<Guid> Save(HttpClient client, Dictionary<string, object?> plan, bool replaceCurrent = false) =>
        (await Json(await client.PostAsJsonAsync(Url(Plans), new { plan, replaceCurrent }))).GetProperty("id").GetGuid();

    private static async Task<JsonElement> Read(HttpClient client, Guid plan) => await Json(await client.GetAsync(Url($"{Plans}/{plan}")));

    private static async Task<JsonElement> Level(HttpClient client, Guid plan)
    {
        var response = await client.GetAsync(Url($"{Plans}/{plan}/level"));
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        return await Json(response);
    }

    private static Task<HttpResponseMessage> Preview(HttpClient client, Guid plan, string level, string? workouts = null) =>
        client.PostAsJsonAsync(Url($"{Plans}/{plan}/level/preview"), new { level, workouts });

    private static Task<HttpResponseMessage> Apply(HttpClient client, Guid plan, string level, string? token, string? workouts = null) =>
        client.PostAsJsonAsync(Url($"{Plans}/{plan}/level/apply"), new { level, workouts, token });

    private static async Task<JsonElement> Change(HttpClient client, Guid plan, string level, string? workouts = null)
    {
        var preview = await Json(await Preview(client, plan, level, workouts));
        return await Json(await Apply(client, plan, level, preview.GetProperty("token").GetString(), workouts));
    }

    private static List<JsonElement> Weeks(JsonElement plan) => [.. plan.GetProperty("weeks").EnumerateArray()];

    private static string Start(JsonElement week) => week.GetProperty("startDate").GetString()!;

    private static List<JsonElement> Sessions(JsonElement plan, string before) =>
        [.. Weeks(plan).SelectMany(w => w.GetProperty("sessions").EnumerateArray()).Where(s => string.CompareOrdinal(s.GetProperty("date").GetString(), before) < 0)];

    // What was asked for, without the pace a kept day now carries with it.
    private static List<string> Asked(JsonElement plan, string before) =>
        [.. Sessions(plan, before).Select(s => $"{s.GetProperty("date")} {s.GetProperty("type")} {s.GetProperty("distanceKm")} {s.GetProperty("detail")} {s.GetProperty("steps")}")];

    private static async Task<SavedPlan> Stored(AutomaticTotalsFactory factory, Guid plan)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.AsNoTracking().SingleAsync(p => p.Id == plan);
    }

    [Theory]
    [InlineData("Easy", null)]
    [InlineData("Hard", "Medium")]
    public async Task A_change_is_previewed_then_taken_and_nothing_already_run_moves(string level, string? workouts)
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory);
        var plan = await Save(client, Marathon());
        var before = await Read(client, plan);
        var run = Sessions(before.GetProperty("plan"), "2026-11-26").Last(s => s.GetProperty("type").GetString() != "Strength");
        var (date, type) = (run.GetProperty("date").GetString(), run.GetProperty("type").GetString());
        await Json(await client.PutAsJsonAsync(Url($"{Plans}/{plan}/check-ins/{date}/{type}"), new { status = "Done", effort = 4, note = "Felt fine" }));
        var row = await Stored(factory, plan);

        var choices = await Level(client, plan);
        var preview = await Json(await Preview(client, plan, level, workouts));

        // Looking changes nothing.
        preview.GetProperty("from").GetString().ShouldBe(NextMonday);
        (preview.GetProperty("level").GetString(), preview.GetProperty("workouts").GetString()).ShouldBe((level, workouts));
        (await Stored(factory, plan)).Version.ShouldBe(row.Version);
        (await Read(client, plan)).GetProperty("plan").ToString().ShouldBe(before.GetProperty("plan").ToString());
        var (was, becomes) = (preview.GetProperty("before").GetProperty("longestRunKm").GetDouble(), preview.GetProperty("after").GetProperty("longestRunKm").GetDouble());
        (becomes > was).ShouldBe(level == "Hard");

        var applied = await Json(await Apply(client, plan, level, preview.GetProperty("token").GetString(), workouts));

        var after = await Read(client, plan);
        applied.GetProperty("plan").ToString().ShouldBe(after.GetProperty("plan").ToString());
        applied.GetProperty("answers").GetString().ShouldBe(after.GetProperty("answers").GetString());
        // Exactly the previewed weeks, and exactly the old ones before them.
        Weeks(after.GetProperty("plan")).Where(w => string.CompareOrdinal(Start(w), NextMonday) >= 0).Select(w => w.ToString())
            .ShouldBe(Weeks(preview).Select(w => w.ToString()));
        Asked(after.GetProperty("plan"), NextMonday).ShouldBe(Asked(before.GetProperty("plan"), NextMonday));
        Weeks(after.GetProperty("plan")).Select(w => (Start(w), w.GetProperty("phase").GetString()))
            .ShouldBe(Weeks(before.GetProperty("plan")).Select(w => (Start(w), w.GetProperty("phase").GetString())));
        after.GetProperty("plan").GetProperty("paces").ToString().ShouldBe(before.GetProperty("plan").GetProperty("paces").ToString());
        after.GetProperty("plan").GetProperty("race").ToString().ShouldBe(before.GetProperty("plan").GetProperty("race").ToString());
        after.GetProperty("inputs").GetProperty("goalTime").GetString().ShouldBe("04:00:00");
        (after.GetProperty("inputs").GetProperty("level").GetString(), after.GetProperty("inputs").GetProperty("workouts").GetString()).ShouldBe((level, workouts));
        var entry = (await Json(await client.GetAsync(Url($"{Plans}/{plan}/check-ins")))).EnumerateArray().ShouldHaveSingleItem();
        (entry.GetProperty("date").GetString(), entry.GetProperty("note").GetString()).ShouldBe((date, "Felt fine"));

        // What the choice showed for it was the same weeks.
        JsonElement Offered(string which) => choices.GetProperty("levels").EnumerateArray().Single(l => l.GetProperty("level").GetString() == which);
        choices.GetProperty("levels").EnumerateArray().Select(l => l.GetProperty("level").GetString()).ShouldBe(["Easy", "Medium", "Hard"]);
        Offered("Medium").GetProperty("effort").ToString().ShouldBe(preview.GetProperty("before").ToString());
        if (workouts is null)
        {
            Offered(level).GetProperty("effort").ToString().ShouldBe(preview.GetProperty("after").ToString());
            Offered(level).GetProperty("warnings").ToString().ShouldBe(preview.GetProperty("warnings").ToString());
        }

        // The old preview can't be taken twice.
        await Refused(await Apply(client, plan, level, preview.GetProperty("token").GetString(), workouts), HttpStatusCode.Conflict,
            "Your plan has changed since you looked. Check the new weeks again.");
    }

    [Fact]
    public async Task A_preview_goes_stale_when_the_plan_changes_or_another_level_is_sent()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory);
        var plan = await Save(client, Marathon());
        var token = (await Json(await Preview(client, plan, "Easy"))).GetProperty("token").GetString();

        (await Apply(client, plan, "Hard", token)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Apply(client, plan, "Easy", token, "Hard")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await Save(client, new(Marathon()) { ["goalTime"] = "04:05:00" }, replaceCurrent: true);
        (await Apply(client, plan, "Easy", token)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Apply(client, plan, "Easy", "short")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync(Url($"{Plans}/{plan}/level/preview"), new { })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync(Url($"{Plans}/{plan}/level/preview"), new { level = "Brutal" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Read(client, plan)).GetProperty("inputs").GetProperty("level").GetString().ShouldBe("Medium");
        await Refused(await Preview(client, plan, "Medium", "Medium"), HttpStatusCode.BadRequest, "Your plan is already set to this.");
    }

    [Fact]
    public async Task Another_runner_or_nobody_can_see_or_change_a_level()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory);
        var plan = await Save(client, Marathon());
        var (other, _) = await Runner(factory);
        var token = new string('A', 64);

        (await other.GetAsync(Url($"{Plans}/{plan}/level"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Preview(other, plan, "Easy")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Apply(other, plan, "Easy", token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var nobody = factory.CreateClient();
        (await nobody.GetAsync(Url($"{Plans}/{plan}/level"))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Preview(nobody, plan, "Easy")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Apply(nobody, plan, "Easy", token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Close_to_race_day_a_plan_can_only_get_easier_and_then_not_change_at_all()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory);
        var plan = await Save(client, Half());
        var building = Weeks((await Read(client, plan)).GetProperty("plan")).Where(w => w.GetProperty("phase").GetString() is "Base" or "Build" or "Peak").Select(Start).ToList();
        const string easierOnly = "There isn’t enough time to build up safely. You can still make it easier.";

        foreach (var left in new[] { 4, 3, 2, 1 })
        {
            // The Thursday before the first of the last few building weeks.
            factory.Time.SetUtcNow(new(DateOnly.ParseExact(building[^left], "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-4).ToDateTime(new(6, 0)), TimeSpan.Zero));
            var level = await Level(client, plan);
            level.GetProperty("canChange").GetBoolean().ShouldBe(left > 1);
            level.GetProperty("levels").ValueKind.ShouldBe(left > 1 ? JsonValueKind.Array : JsonValueKind.Null);
            level.GetProperty("whyNot").GetString().ShouldBe(left > 1 ? null : "You’re too close to race day to change this now.");
            if (left == 4) (await Preview(client, plan, "Hard")).StatusCode.ShouldBe(HttpStatusCode.OK);
            else await Refused(await Preview(client, plan, "Hard"), HttpStatusCode.BadRequest, left > 1 ? easierOnly : "You’re too close to race day to change this now.");
            (await Preview(client, plan, "Easy")).StatusCode.ShouldBe(left > 1 ? HttpStatusCode.OK : HttpStatusCode.BadRequest);
        }
    }

    [Theory]
    [InlineData("pain")]
    [InlineData("break")]
    [InlineData("illness")]
    public async Task Getting_back_to_normal_training_comes_first(string reason)
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory);
        var plan = await Save(client, Marathon());
        if (reason == "break")
        {
            var rest = new { from = "2026-11-27", back = "2026-12-04", reason = "Holiday", activity = "Rest" };
            var token = (await Json(await client.PostAsJsonAsync(Url($"{Plans}/{plan}/breaks/preview"), rest))).GetProperty("token").GetString();
            await Json(await client.PostAsJsonAsync(Url($"{Plans}/{plan}/breaks"), new { @break = rest, token }));
        }
        else if (reason == "illness")
        {
            await Json(await client.PostAsJsonAsync(Url($"{Plans}/{plan}/replan"), new { replanFrom = "2026-11-26", setback = "Illness" }));
        }
        else
        {
            var run = Sessions((await Read(client, plan)).GetProperty("plan"), "2026-11-26").Last(s => s.GetProperty("type").GetString() != "Strength");
            await Json(await client.PutAsJsonAsync(Url($"{Plans}/{plan}/check-ins/{run.GetProperty("date").GetString()}/{run.GetProperty("type").GetString()}"),
                new { status = "Done", effort = 6, pain = "ChangedRunning", painArea = "Knee" }));
        }

        const string message = "Get back to normal training first, then change this.";
        (await Level(client, plan)).GetProperty("whyNot").GetString().ShouldBe(message);
        await Refused(await Preview(client, plan, "Easy"), HttpStatusCode.BadRequest, message);
        (await Read(client, plan)).GetProperty("inputs").GetProperty("level").GetString().ShouldBe("Medium");
    }

    [Fact]
    public async Task A_private_or_past_plan_says_why_it_cannot_change()
    {
        await using var factory = new StartLineApiFactory();
        factory.Time.SetUtcNow(new(2026, 10, 8, 10, 0, 0, TimeSpan.Zero));
        var client = factory.CreateClient().As(Guid.NewGuid().ToString());
        var runner = (await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "Synthetic runner", timeZone = "Etc/UTC", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }))).GetProperty("id").GetGuid();
        var past = await Save(client, Marathon());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            (await db.Runners.SingleAsync(r => r.Id == runner)).SetPrivatePrescriptionsEnabled(true);
            await db.SaveChangesAsync();
        }

        const string imports = "/api/v1/me/private-prescriptions";
        var draft = await Json(await client.PostAsJsonAsync(Url(imports + "/preview"), PrivatePrescriptionTests.Payload()));
        var plan = (await Json(await client.PostAsJsonAsync(Url($"{imports}/{draft.GetProperty("importId").GetGuid()}/activate"),
            new { token = draft.GetProperty("token").GetString(), consentToReplace = true }))).GetProperty("planId").GetGuid();

        const string isPrivate = "Your coach sets this plan, so its difficulty can’t be changed here.";
        var level = await Level(client, plan);
        (level.GetProperty("canChange").GetBoolean(), level.GetProperty("whyNot").GetString()).ShouldBe((false, isPrivate));
        level.GetProperty("level").ValueKind.ShouldBe(JsonValueKind.Null);
        await Refused(await Preview(client, plan, "Easy"), HttpStatusCode.BadRequest, isPrivate);
        await Refused(await Apply(client, plan, "Easy", new string('A', 64)), HttpStatusCode.BadRequest, isPrivate);
        (await Level(client, past)).GetProperty("whyNot").GetString().ShouldBe("This plan has finished.");
        await Refused(await Preview(client, past, "Easy"), HttpStatusCode.BadRequest, "This plan has finished.");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task An_older_plan_reads_as_before_and_gets_a_level_only_when_its_runner_takes_one(int version)
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory);
        var plan = await Save(client, Marathon(level: null, version: version));
        var before = await Read(client, plan);
        before.GetProperty("inputs").GetProperty("version").GetInt32().ShouldBe(version);
        before.GetProperty("inputs").GetProperty("level").ValueKind.ShouldBe(JsonValueKind.Null);
        var built = await Json(await client.PostAsJsonAsync(Url("/api/v1/plans"), Marathon(level: null, version: version)));
        before.GetProperty("plan").GetProperty("weeks").ToString().ShouldBe(built.GetProperty("weeks").ToString());
        var level = await Level(client, plan);
        level.GetProperty("level").ValueKind.ShouldBe(JsonValueKind.Null);
        level.GetProperty("canChange").GetBoolean().ShouldBeTrue();

        // An ordinary edit keeps its version, and can't raise it.
        await Save(client, new(Marathon(level: null, version: version)) { ["currentWeeklyKm"] = 42 }, replaceCurrent: true);
        (await Read(client, plan)).GetProperty("inputs").GetProperty("version").GetInt32().ShouldBe(version);
        await Refused(await client.PostAsJsonAsync(Url(Plans), new { plan = Marathon(), replaceCurrent = true }), HttpStatusCode.Conflict,
            SavedOver);

        before = await Read(client, plan);
        var after = await Change(client, plan, "Easy");
        after.GetProperty("inputs").GetProperty("version").GetInt32().ShouldBe(TrainingPlanGenerator.LevelsVersion);
        Asked(after.GetProperty("plan"), NextMonday).ShouldBe(Asked(before.GetProperty("plan"), NextMonday));
    }

    [Theory]
    [InlineData(3, "03:30:00", 22, "2026-10-22", true)]
    [InlineData(2, "04:00:00", 25, "2026-10-29", false)] // even Easy asks for more than this plan does
    public async Task A_harder_marathon_waits_until_its_goal_pace_running_is_within_reach(int version, string goal, int weeklyKm, string today, bool canGetEasier)
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory, new(DateOnly.ParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToDateTime(new(6, 0)), TimeSpan.Zero));
        // The next goal-pace long run would hold about twice as much of it, and nothing logged shows they're ready.
        var plan = await Save(client, new(Marathon(level: null, version: version)) { ["raceDate"] = "2026-12-27", ["goalTime"] = goal, ["currentWeeklyKm"] = weeklyKm });
        const string first = "The harder plan starts with more running at goal pace than you’ve logged so far. Do the long runs in your plan first.";

        await Refused(await Preview(client, plan, "Hard"), HttpStatusCode.BadRequest, canGetEasier ? first + " You can still make it easier." : first);
        (await Preview(client, plan, "Easy")).StatusCode.ShouldBe(canGetEasier ? HttpStatusCode.OK : HttpStatusCode.BadRequest);
        var level = await Level(client, plan);
        (level.GetProperty("canChange").GetBoolean(), level.GetProperty("whyNot").GetString()).ShouldBe((canGetEasier, canGetEasier ? null : first));
    }

    [Theory]
    [InlineData("late")]
    [InlineData("niggle")]
    public async Task An_easy_plan_with_nothing_to_change_to_says_so_before_the_runner_chooses(string reason)
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory);
        var plan = await Save(client, Half("Easy"));
        (await Level(client, plan)).GetProperty("canChange").GetBoolean().ShouldBeTrue();
        var weeks = Weeks((await Read(client, plan)).GetProperty("plan"));
        string message;
        if (reason == "late")
        {
            message = "There isn’t enough time to build up safely.";
            var last = weeks.Last(w => w.GetProperty("phase").GetString() == "Peak");
            factory.Time.SetUtcNow(new(DateOnly.ParseExact(Start(last), "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-11).ToDateTime(new(6, 0)), TimeSpan.Zero));
        }
        else
        {
            message = "Get back to normal training first, then change this.";
            var run = Sessions((await Read(client, plan)).GetProperty("plan"), "2026-11-26").Last(s => s.GetProperty("type").GetString() != "Strength");
            await Json(await client.PutAsJsonAsync(Url($"{Plans}/{plan}/check-ins/{run.GetProperty("date").GetString()}/{run.GetProperty("type").GetString()}"),
                new { status = "Done", effort = 4, pain = "Niggle", painArea = "Knee" }));
        }

        var level = await Level(client, plan);

        (level.GetProperty("canChange").GetBoolean(), level.GetProperty("whyNot").GetString(), level.GetProperty("levels").ValueKind).ShouldBe((false, message, JsonValueKind.Null));
        await Refused(await Preview(client, plan, "Medium"), HttpStatusCode.BadRequest, message);
        await Refused(await Preview(client, plan, "Hard"), HttpStatusCode.BadRequest, message);
    }

    [Fact]
    public async Task An_older_plan_that_has_not_started_never_gains_weeks_that_have_gone_by()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory, new(2026, 10, 8, 6, 0, 0, TimeSpan.Zero));
        // The first version starts this one months later; version 5 would fill the weeks from 12 October.
        var plan = await Save(client, new(Marathon(level: null, version: 1)) { ["raceDate"] = "2027-09-26", ["startOn"] = "2026-10-12" });
        if (factory.Time.GetUtcNow() < Thursday) factory.Time.SetUtcNow(Thursday);
        string.CompareOrdinal((await Read(client, plan)).GetProperty("plan").GetProperty("startDate").GetString(), "2026-11-26").ShouldBeGreaterThan(0);

        const string message = "This plan can’t change difficulty. Your next plan can.";
        (await Level(client, plan)).GetProperty("whyNot").GetString().ShouldBe(message);
        await Refused(await Preview(client, plan, "Medium"), HttpStatusCode.BadRequest, message);
    }

    [Fact]
    public async Task Synced_runs_shape_the_suggestion_and_leave_nothing_behind()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, runner) = await Runner(factory);
        var plan = await Save(client, Marathon());
        (await Level(client, plan)).GetProperty("suggested").GetString().ShouldBe("Medium");
        // Five full weeks of 64 km, with a longest run of 20, all held from Strava. The plan was built on the 40 km they typed.
        foreach (var monday in Enumerable.Range(0, 5).Select(w => new DateOnly(2026, 10, 19).AddDays(7 * w)))
            foreach (var (day, km) in new[] { (0, 12.37), (2, 15.93), (4, 15.7), (6, 20.0) }) await Synced(factory, runner, monday.AddDays(day), km);

        var level = await Level(client, plan);
        level.GetProperty("suggested").GetString().ShouldBe("Hard");
        level.GetProperty("reason").GetString().ShouldNotBeNull().ShouldContain("64 km a week");
        (await Stored(factory, plan)).Inputs.CurrentWeeklyKm.ShouldBe(40);

        var before = Weeks((await Read(client, plan)).GetProperty("plan"));
        await Change(client, plan, "Hard");
        var after = (await Read(client, plan)).GetProperty("plan").ToString();
        // It grows from the plan's own last full weeks, whatever was run in them.
        var stored = await Stored(factory, plan);
        var last = before.Where(w => string.CompareOrdinal(Start(w), NextMonday) < 0 && !w.GetProperty("isCutback").GetBoolean()).TakeLast(2).ToList();
        stored.Inputs.LevelFromKm.ShouldBe(last.Max(w => w.GetProperty("plannedKm").GetDouble()));
        stored.Inputs.LevelFromLongKm.ShouldBe(last.SelectMany(w => w.GetProperty("sessions").EnumerateArray()).Where(s => s.GetProperty("type").GetString()!.StartsWith("LongRun", StringComparison.Ordinal)).Max(s => s.GetProperty("distanceKm").GetDouble()));
        stored.Inputs.CurrentWeeklyKm.ShouldBe(40);
        foreach (var recorded in new[] { "12.37", "15.93", "64" }) JsonSerializer.Serialize(stored.Inputs).ShouldNotContain(recorded);

        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().Activities.Where(a => a.RunnerId == runner).ExecuteDeleteAsync();
        (await Read(client, plan)).GetProperty("plan").ToString().ShouldBe(after);
        (await Level(client, plan)).GetProperty("suggested").GetString().ShouldBe("Medium");
    }

    private static async Task Synced(AutomaticTotalsFactory factory, Guid runner, DateOnly day, double km)
    {
        var recording = new ActivityRecording(new DateTimeOffset(day.ToDateTime(new TimeOnly(5, 0)), TimeSpan.Zero), ActivityKind.Run,
            [new(TimeSpan.Zero, 0), new(TimeSpan.FromMinutes(6 * km), km * 1000)], DeviceTotals.None);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        db.Activities.Add(Activity.Record(runner, recording, day, [], ActivityOrigin.Strava(Interlocked.Increment(ref nextRun), factory.Time.GetUtcNow(), false)));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task An_app_from_before_levels_keeps_them_and_nobody_changes_one_through_an_ordinary_edit()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory);
        var plan = await Save(client, Marathon());
        await Change(client, plan, "Easy");
        var anchored = (await Stored(factory, plan)).Inputs;
        anchored.LevelFrom.ShouldBe(new DateOnly(2026, 11, 30));

        await Save(client, new(Marathon(level: null, version: 4)) { ["goalTime"] = "04:10:00" }, replaceCurrent: true);

        var edited = (await Stored(factory, plan)).Inputs;
        (edited.GeneratorVersion, edited.Level, edited.LevelChange(), edited.GoalTime).ShouldBe((5, TrainingLevel.Easy, anchored.LevelChange(), new TimeSpan(4, 10, 0)));
        await Refused(await client.PostAsJsonAsync(Url(Plans), new { plan = Marathon("Hard"), replaceCurrent = true }), HttpStatusCode.Conflict,
            SavedOver);

        // Its weeks start later now, so there's nothing for the change to start from. The level is still theirs.
        await Save(client, new(Marathon("Easy")) { ["startOn"] = "2026-12-07" }, replaceCurrent: true);
        var moved = (await Stored(factory, plan)).Inputs;
        (moved.Level, moved.LevelFrom, moved.LevelFromKm, moved.LevelFromLongKm).ShouldBe((TrainingLevel.Easy, null, null, null));

        // Another race is another plan, with whatever level it was built with.
        var next = await Save(client, Half("Hard"), replaceCurrent: true);
        next.ShouldNotBe(plan);
        (await Stored(factory, next)).Inputs.Level.ShouldBe(TrainingLevel.Hard);
    }

    [Fact]
    public async Task The_rest_of_the_week_stays_unless_the_runner_goes_away_or_falls_ill()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory, new(2026, 11, 24, 6, 0, 0, TimeSpan.Zero));
        var plan = await Save(client, Marathon());
        var before = await Read(client, plan);
        await Change(client, plan, "Easy");

        // The week was kept as it was, so there's no coach's call to make on it until Monday.
        (await Json(await client.GetAsync(Url($"{Plans}/{plan}/coach/proposal?recovery=Ready")))).GetProperty("canApply").GetBoolean().ShouldBeFalse();
        factory.Time.SetUtcNow(Thursday);
        await Json(await client.PostAsJsonAsync(Url($"{Plans}/{plan}/replan"), new { replanFrom = "2026-11-26", setback = "Illness" }));

        var after = (await Read(client, plan)).GetProperty("plan");
        Asked(after, "2026-11-26").ShouldBe(Asked(before.GetProperty("plan"), "2026-11-26"));
        Sessions(after, NextMonday).ShouldNotContain(s => string.CompareOrdinal(s.GetProperty("date").GetString(), "2026-11-26") >= 0 && s.GetProperty("distanceKm").GetDouble() > 0);
        (await Read(client, plan)).GetProperty("inputs").GetProperty("level").GetString().ShouldBe("Easy");
    }

    [Fact]
    public async Task A_break_planned_after_a_change_takes_only_its_own_days_and_gives_them_back()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory, new(2026, 11, 24, 6, 0, 0, TimeSpan.Zero));
        var plan = await Save(client, Marathon("Easy"));
        await Change(client, plan, "Hard");
        var before = (await Read(client, plan)).GetProperty("plan");
        var rest = new { from = "2026-11-26", back = "2026-11-27", reason = "Work", activity = "Rest" };
        var token = (await Json(await client.PostAsJsonAsync(Url($"{Plans}/{plan}/breaks/preview"), rest))).GetProperty("token").GetString();
        await Json(await client.PostAsJsonAsync(Url($"{Plans}/{plan}/breaks"), new { @break = rest, token }));

        var away = (await Read(client, plan)).GetProperty("plan");
        Asked(away, NextMonday).ShouldBe(Asked(before, NextMonday).Where(s => !s.StartsWith("2026-11-26", StringComparison.Ordinal)));

        factory.Time.SetUtcNow(new(2026, 11, 25, 6, 0, 0, TimeSpan.Zero));
        var id = away.GetProperty("breaks")[0].GetProperty("id").GetString();
        await Json(await client.DeleteAsync(Url($"{Plans}/{plan}/breaks/{id}")));
        Asked((await Read(client, plan)).GetProperty("plan"), "2027-03-01").ShouldBe(Asked(before, "2027-03-01"));
    }

    [Fact]
    public async Task An_edit_after_a_change_starts_with_it_and_undoing_a_rebuild_brings_the_kept_days_back()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory, new(2026, 11, 24, 6, 0, 0, TimeSpan.Zero));
        var plan = await Save(client, Marathon());
        await Change(client, plan, "Easy");
        var before = (await Read(client, plan)).GetProperty("plan");

        await Save(client, new(Marathon("Easy")) { ["runDays"] = new[] { "Monday", "Wednesday", "Friday", "Sunday" } }, replaceCurrent: true);

        var edited = (await Read(client, plan)).GetProperty("plan");
        Asked(edited, NextMonday).ShouldBe(Asked(before, NextMonday));
        Sessions(edited, "2026-12-07").Where(s => string.CompareOrdinal(s.GetProperty("date").GetString(), NextMonday) >= 0 && s.GetProperty("distanceKm").GetDouble() > 0)
            .Select(s => s.GetProperty("date").GetString()).ShouldBe(["2026-11-30", "2026-12-02", "2026-12-04", "2026-12-06"]);

        await Json(await client.PostAsJsonAsync(Url($"{Plans}/{plan}/replan"), new { replanFrom = "2026-11-25", setback = "Illness" }));
        await Json(await client.DeleteAsync(Url($"{Plans}/{plan}/replan")));
        Asked((await Read(client, plan)).GetProperty("plan"), "2027-03-01").ShouldBe(Asked(edited, "2027-03-01"));
    }

    [Fact]
    public async Task A_rebuild_on_the_monday_of_a_change_lasts_until_it_is_undone_weeks_later()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory, new(2026, 11, 23, 6, 0, 0, TimeSpan.Zero));
        var plan = await Save(client, Marathon());
        await Change(client, plan, "Hard");
        var changed = (await Read(client, plan)).GetProperty("plan");

        await Json(await client.PostAsJsonAsync(Url($"{Plans}/{plan}/replan"), new { replanFrom = "2026-11-23", setback = "Illness" }));

        var rebuilt = Weeks((await Read(client, plan)).GetProperty("plan")).Where(w => string.CompareOrdinal(Start(w), "2026-11-23") >= 0).Select(w => w.GetProperty("plannedKm").GetDouble()).ToList();
        rebuilt[1].ShouldBeLessThanOrEqualTo(rebuilt[0] * 1.1 + 0.5);

        // Saved and read back in between, the plan still knows which Monday the change was made for.
        factory.Time.SetUtcNow(new(2026, 12, 10, 6, 0, 0, TimeSpan.Zero));
        await Save(client, new(Marathon("Hard")) { ["goalTime"] = "04:10:00", ["replanFrom"] = "2026-11-23", ["setback"] = "Illness" }, replaceCurrent: true);
        await Save(client, new(Marathon("Hard")) { ["replanFrom"] = "2026-11-23", ["setback"] = "Illness" }, replaceCurrent: true);
        await Json(await client.DeleteAsync(Url($"{Plans}/{plan}/replan")));

        var undone = await Read(client, plan);
        undone.GetProperty("inputs").GetProperty("levelFrom").GetString().ShouldBe(NextMonday);
        List<string> Ahead(JsonElement of) => Asked(of, "2027-03-01")[Asked(of, "2026-12-10").Count..];
        Ahead(undone.GetProperty("plan")).ShouldBe(Ahead(changed));
    }

    [Fact]
    public async Task Changed_in_a_short_first_week_the_next_edit_reaches_the_rest_of_it()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory, new(2026, 11, 24, 6, 0, 0, TimeSpan.Zero));
        Dictionary<string, object?> Asks(string level) => new(Marathon(level)) { ["planFrom"] = "2026-11-24", ["startOn"] = "2026-11-24" };
        var plan = await Save(client, Asks("Medium"));
        var before = (await Read(client, plan)).GetProperty("plan");
        await Change(client, plan, "Hard");
        (await Stored(factory, plan)).Inputs.LevelFrom.ShouldBeNull();

        // Saving the same answers isn't an edit, so the week stays as promised.
        await Save(client, Asks("Hard"), replaceCurrent: true);
        Asked((await Read(client, plan)).GetProperty("plan"), NextMonday).ShouldBe(Asked(before, NextMonday));
        var edit = new Dictionary<string, object?>(Asks("Hard")) { ["runDays"] = new[] { "Monday", "Wednesday", "Friday", "Sunday" } };
        await Save(client, edit, replaceCurrent: true);

        var built = await Json(await client.PostAsJsonAsync(Url("/api/v1/plans"), edit));
        Asked((await Read(client, plan)).GetProperty("plan"), "2027-03-01").ShouldBe(Asked(built, "2027-03-01"));
    }

    [Fact]
    public async Task A_level_goes_wherever_the_plan_goes()
    {
        await using var factory = new AutomaticTotalsFactory();
        var (client, _) = await Runner(factory);
        var plan = await Save(client, Marathon("Hard", "Medium"));

        var inputs = (await Read(client, plan)).GetProperty("inputs");
        (inputs.GetProperty("level").GetString(), inputs.GetProperty("workouts").GetString()).ShouldBe(("Hard", "Medium"));
        var exported = (await Json(await client.GetAsync(Url("/api/v1/me/export")))).GetProperty("plans")[0].GetProperty("inputs");
        (exported.GetProperty("level").GetString(), exported.GetProperty("workouts").GetString()).ShouldBe(("Hard", "Medium"));
        await Save(client, Marathon("Hard", "Medium"), replaceCurrent: true);
        (await Stored(factory, plan)).Inputs.Workouts.ShouldBe(TrainingLevel.Medium);

        // A shared link's calendar is the same plan.
        const string link = "/api/v1/plans/calendar.ics?raceName=Synthetic%20Marathon&distanceKm=42.195&raceDate=2027-02-28&goalTime=04:00:00&runDays=Tuesday&runDays=Thursday&runDays=Sunday"
            + "&longRunDay=Sunday&currentWeeklyKm=40&planFrom=2026-10-08&version=5";
        var hard = await factory.CreateClient().GetStringAsync(Url(link + "&level=Hard"));
        hard.ShouldNotBe(await factory.CreateClient().GetStringAsync(Url(link + "&level=Easy")));
    }

    [Fact]
    public async Task Anyone_can_compare_the_three_levels_with_their_own_numbers()
    {
        await using var factory = new AutomaticTotalsFactory();
        if (factory.Time.GetUtcNow() < Thursday) factory.Time.SetUtcNow(Thursday);
        var client = factory.CreateClient();

        var choices = await Json(await client.PostAsJsonAsync(Url("/api/v1/plans/levels"), Marathon(workouts: "Easy")));

        choices.GetProperty("suggested").GetString().ShouldBe("Medium");
        choices.GetProperty("reason").GetString().ShouldNotBeNullOrWhiteSpace();
        var levels = choices.GetProperty("levels").EnumerateArray().ToList();
        levels.Select(l => l.GetProperty("level").GetString()).ShouldBe(["Easy", "Medium", "Hard"]);
        foreach (var level in levels)
        {
            var built = await Json(await client.PostAsJsonAsync(Url("/api/v1/plans"), Marathon(level.GetProperty("level").GetString(), "Easy")));
            var training = Weeks(built).Where(w => w.GetProperty("phase").GetString() is "Base" or "Build" or "Peak");
            level.GetProperty("effort").GetProperty("biggestWeekKm").GetDouble().ShouldBe(training.Max(w => w.GetProperty("plannedKm").GetDouble()));
            level.GetProperty("effort").GetProperty("hardDays").GetInt32().ShouldBe(1);
            level.GetProperty("warnings").ToString().ShouldBe(built.GetProperty("warnings").ToString());
            level.GetProperty("sameAs").ValueKind.ShouldBe(JsonValueKind.Null);
        }

        var silent = await Json(await client.PostAsJsonAsync(Url("/api/v1/plans/levels"), new Dictionary<string, object?>(Marathon(null)) { ["currentWeeklyKm"] = null }));
        silent.GetProperty("suggested").ValueKind.ShouldBe(JsonValueKind.Null);
        silent.GetProperty("reason").ValueKind.ShouldBe(JsonValueKind.Null);
        silent.GetProperty("levels").GetArrayLength().ShouldBe(3);
    }

    [Fact]
    public async Task A_level_that_makes_no_sense_is_refused_on_its_own_field()
    {
        await using var factory = new AutomaticTotalsFactory();
        if (factory.Time.GetUtcNow() < Thursday) factory.Time.SetUtcNow(Thursday);
        var client = factory.CreateClient();
        async Task<string[]> Fields(Dictionary<string, object?> plan)
        {
            var response = await client.PostAsJsonAsync(Url("/api/v1/plans"), plan);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            return [.. JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("errors").EnumerateObject().Select(e => e.Name.ToUpperInvariant())];
        }

        (await Fields(Marathon(version: 4))).ShouldBe(["LEVEL"]);
        (await Fields(new(Marathon()) { ["levelFrom"] = "2026-11-24", ["levelFromKm"] = 40, ["levelFromLongKm"] = 15 })).ShouldBe(["LEVELFROM"]);
        (await Fields(new(Marathon()) { ["levelFrom"] = "2026-11-23", ["levelFromKm"] = 40 })).ShouldBe(["LEVELFROMLONGKM"]);
        (await client.PostAsJsonAsync(Url("/api/v1/plans"), Marathon("Brutal"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
