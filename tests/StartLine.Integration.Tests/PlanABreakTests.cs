using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>Plan a break through the API: preview, save, come back early or later, for every kind of plan.</summary>
public sealed class PlanABreakTests
{
    private const string Plans = "/api/v1/me/plans";

    private static Uri Url(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue(body);
        return JsonDocument.Parse(body).RootElement;
    }

    private static List<(string Date, string Type, double Km)> Sessions(JsonElement plan) => [.. plan.GetProperty("weeks").EnumerateArray()
        .SelectMany(w => w.GetProperty("sessions").EnumerateArray())
        .Select(s => (s.GetProperty("date").GetString()!, s.GetProperty("type").GetString()!, s.GetProperty("distanceKm").GetDouble()))];

    private static List<(string Date, string Type, double Km)> Between(JsonElement plan, string from, string before) =>
        [.. Sessions(plan).Where(s => string.CompareOrdinal(s.Date, from) >= 0 && string.CompareOrdinal(s.Date, before) < 0)];

    private static async Task<HttpClient> Runner(StartLineApiFactory factory, DateTimeOffset now)
    {
        factory.Time.SetUtcNow(now);
        var client = factory.CreateClient().As(Guid.NewGuid().ToString());
        await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "Synthetic runner", timeZone = "Etc/UTC", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }));
        return client;
    }

    private static object Half(string race = "2027-02-28", object[]? holidays = null) => new
    {
        raceName = "Synthetic half",
        distanceKm = 21.0975,
        raceDate = race,
        goalTime = "01:55:00",
        runDays = new[] { "Tuesday", "Thursday", "Saturday", "Sunday" },
        longRunDay = "Sunday",
        currentWeeklyKm = 30,
        experience = "Regular",
        planFrom = "2026-10-08",
        version = 3,
        holidays,
    };

    private static async Task<Guid> Save(HttpClient client, object plan) =>
        (await Json(await client.PostAsJsonAsync(Url(Plans), new { plan }))).GetProperty("id").GetGuid();

    private static async Task<JsonElement> Plan(HttpClient client, Guid id) => (await Json(await client.GetAsync(Url($"{Plans}/{id}")))).GetProperty("plan");

    private static async Task<JsonElement> Confirm(HttpClient client, Guid id, object rest)
    {
        var preview = await Json(await client.PostAsJsonAsync(Url($"{Plans}/{id}/breaks/preview"), rest));
        return await Json(await client.PostAsJsonAsync(Url($"{Plans}/{id}/breaks"), new { @break = rest, token = preview.GetProperty("token").GetString() }));
    }

    private static readonly DateTimeOffset MidPlan = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_holiday_is_previewed_saved_extended_and_cut_short_without_touching_what_was_run()
    {
        await using var factory = new StartLineApiFactory();
        var client = await Runner(factory, new(2026, 10, 8, 10, 0, 0, TimeSpan.Zero));
        var id = await Save(client, Half());
        factory.Time.SetUtcNow(MidPlan);
        var written = await Plan(client, id);
        var ran = Between(written, "2026-12-01", "2026-12-07").First();
        await Json(await client.PutAsJsonAsync(Url($"{Plans}/{id}/check-ins/{ran.Date}/{ran.Type}"), new { status = "Done", effort = 4 }));

        var holiday = new { from = "2026-12-14", back = "2026-12-24", reason = "Holiday", activity = "Rest" };
        var preview = await Json(await client.PostAsJsonAsync(Url($"{Plans}/{id}/breaks/preview"), holiday));
        preview.GetProperty("days").GetInt32().ShouldBe(10);
        preview.GetProperty("return").GetString().ShouldBe("ReducedWeek");
        preview.GetProperty("after").GetProperty("returnWeekKm").GetDouble().ShouldBeLessThan(preview.GetProperty("before").GetProperty("returnWeekKm").GetDouble());
        preview.GetProperty("after").GetProperty("firstLongRunKm").GetDouble().ShouldBeLessThan(preview.GetProperty("before").GetProperty("firstLongRunKm").GetDouble());
        (await Plan(client, id)).GetRawText().ShouldBe(written.GetRawText());
        (await client.PostAsJsonAsync(Url($"{Plans}/{id}/breaks"), new { @break = holiday, token = new string('0', 64) })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var stranger = factory.CreateClient().As(Guid.NewGuid().ToString());
        (await stranger.PostAsJsonAsync(Url($"{Plans}/{id}/breaks/preview"), holiday)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await Json(await client.PostAsJsonAsync(Url($"{Plans}/{id}/breaks"), new { @break = holiday, token = preview.GetProperty("token").GetString() }));
        var away = await Plan(client, id);
        Between(away, "2026-12-14", "2026-12-24").ShouldBeEmpty();
        Between(away, "2026-10-01", "2026-12-14").ShouldBe(Between(written, "2026-10-01", "2026-12-14"));
        var rest = away.GetProperty("breaks")[0];
        var breakId = rest.GetProperty("id").GetGuid();
        // An overlapping second break is refused, and so is one across the race.
        (await client.PostAsJsonAsync(Url($"{Plans}/{id}/breaks/preview"), new { from = "2026-12-20", back = "2026-12-28", reason = "Work", activity = "Rest" })).IsSuccessStatusCode.ShouldBeFalse();
        (await client.PostAsJsonAsync(Url($"{Plans}/{id}/breaks/preview"), new { from = "2027-02-20", back = "2027-03-05", reason = "Work", activity = "Rest" })).IsSuccessStatusCode.ShouldBeFalse();

        // Four days in: longer, then back today after all.
        factory.Time.SetUtcNow(new(2026, 12, 18, 8, 0, 0, TimeSpan.Zero));
        await Confirm(client, id, new { id = breakId, from = "2026-12-14", back = "2026-12-28", reason = "Holiday", activity = "Rest" });
        Between(await Plan(client, id), "2026-12-14", "2026-12-28").ShouldBeEmpty();
        (await client.DeleteAsync(Url($"{Plans}/{id}/breaks/{breakId}"))).IsSuccessStatusCode.ShouldBeFalse();
        await Confirm(client, id, new { id = breakId, from = "2026-12-14", back = "2026-12-18", reason = "Holiday", activity = "Rest" });
        var early = await Plan(client, id);
        Between(early, "2026-12-14", "2026-12-18").ShouldBeEmpty();
        Between(early, "2026-12-18", "2026-12-28").ShouldNotBeEmpty();
        Between(early, "2026-10-01", "2026-12-14").ShouldBe(Between(written, "2026-10-01", "2026-12-14"));

        var welcomed = await Json(await client.PostAsync(Url($"{Plans}/{id}/breaks/{breakId}/welcome-back"), null));
        welcomed.GetProperty("plan").GetProperty("breaks")[0].GetProperty("welcomedBack").GetString().ShouldBe("2026-12-18");
        (await Json(await client.GetAsync(Url("/api/v1/me/export")))).GetRawText().ShouldContain("2026-12-14");
    }

    [Fact]
    public async Task The_coach_never_reads_a_planned_break_as_missed_training()
    {
        await using var factory = new StartLineApiFactory();
        var client = await Runner(factory, new(2026, 10, 8, 10, 0, 0, TimeSpan.Zero));
        var id = await Save(client, Half());
        factory.Time.SetUtcNow(MidPlan);
        await Confirm(client, id, new { from = "2026-12-14", back = "2026-12-21", reason = "Travel", activity = "Rest" });

        // While away there's nothing to review.
        factory.Time.SetUtcNow(new(2026, 12, 16, 8, 0, 0, TimeSpan.Zero));
        var during = await Json(await client.GetAsync(Url($"{Plans}/{id}/coach/proposal")));
        during.GetProperty("hasChanges").GetBoolean().ShouldBeFalse();

        factory.Time.SetUtcNow(new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));
        var back = await Json(await client.GetAsync(Url($"{Plans}/{id}/coach/proposal")));
        var call = back.GetProperty("proposed").GetProperty("coaching").EnumerateArray().Last();
        call.GetProperty("verdict").GetString().ShouldBe("OnTrack");
        call.GetRawText().ShouldContain("BackFromABreak");
        call.GetRawText().ShouldNotContain("MissedVolume");
    }

    [Fact]
    public async Task A_break_can_be_entered_after_it_began_or_after_it_ended_and_takes_back_what_the_coach_made_of_it()
    {
        await using var factory = new StartLineApiFactory();
        var client = await Runner(factory, new(2026, 10, 8, 10, 0, 0, TimeSpan.Zero));
        var id = await Save(client, Half());
        // Three normal weeks, then one run in the week of 14 December before falling ill.
        factory.Time.SetUtcNow(new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));
        var written = await Plan(client, id);
        foreach (var run in Between(written, "2026-11-23", "2026-12-14").Append(Between(written, "2026-12-14", "2026-12-21")[0]).Where(r => r.Type != "Strength"))
            await Json(await client.PutAsJsonAsync(Url($"{Plans}/{id}/check-ins/{run.Date}/{run.Type}"), new { status = "Done", effort = 4 }));
        foreach (var run in Between(written, "2026-12-14", "2026-12-21").Skip(1).Where(r => r.Type != "Strength"))
            await Json(await client.PutAsJsonAsync(Url($"{Plans}/{id}/check-ins/{run.Date}/{run.Type}"), new { status = "Skipped" }));
        var judged = await Json(await client.GetAsync(Url($"{Plans}/{id}/coach/proposal")));
        judged.GetRawText().ShouldContain("MissedVolume");
        await Json(await client.PostAsJsonAsync(Url($"{Plans}/{id}/coach/apply"), new { token = judged.GetProperty("token").GetString() }));

        // Two days later they say so. Still unwell, back on the 26th.
        factory.Time.SetUtcNow(new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero));
        var preview = await Confirm(client, id, new { from = "2026-12-14", back = "2026-12-26", reason = "Illness", activity = "Rest" });
        preview.GetProperty("days").GetInt32().ShouldBe(12);
        var saved = await Json(await client.PostAsync(Url($"{Plans}/{id}/coach"), null));
        saved.GetProperty("coaching").GetRawText().ShouldNotContain("MissedVolume");
        saved.GetProperty("coaching").GetRawText().ShouldContain("BackFromABreak");
        var away = saved.GetProperty("plan");
        // The run they did is still there. What they skipped was never missed.
        Between(away, "2026-12-14", "2026-12-26").Where(s => s.Type != "Strength").ShouldBe([Between(written, "2026-12-14", "2026-12-21")[0]]);
        Between(away, "2026-10-12", "2026-12-14").ShouldBe(Between(written, "2026-10-12", "2026-12-14"));

        // Entered by mistake: everything is back.
        var breakId = away.GetProperty("breaks")[0].GetProperty("id").GetGuid();
        var undone = (await Json(await client.DeleteAsync(Url($"{Plans}/{id}/breaks/{breakId}")))).GetProperty("plan");
        Between(undone, "2026-10-12", "2026-12-21").ShouldBe(Between(written, "2026-10-12", "2026-12-21"));

        // Or told about it once it's over: no welcome back, and the week ahead still allows for it.
        factory.Time.SetUtcNow(new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero));
        var over = await Confirm(client, id, new { from = "2026-12-15", back = "2026-12-27", reason = "Holiday", activity = "LightRunning" });
        over.GetProperty("after").GetProperty("returnWeekKm").GetDouble().ShouldBeLessThan(over.GetProperty("before").GetProperty("returnWeekKm").GetDouble());
        var after = await Plan(client, id);
        after.GetProperty("breaks")[0].GetProperty("welcomedBack").GetString().ShouldBe("2026-12-28");
        // Only the run they logged on the first day, and nothing new asked for on days that have gone.
        Between(after, "2026-12-15", "2026-12-27").ShouldBe([Between(written, "2026-12-14", "2026-12-21")[0]]);
    }

    [Fact]
    public async Task More_than_four_weeks_away_builds_the_rest_of_the_plan_again()
    {
        await using var factory = new StartLineApiFactory();
        var client = await Runner(factory, new(2026, 10, 8, 10, 0, 0, TimeSpan.Zero));
        var id = await Save(client, Half());
        factory.Time.SetUtcNow(MidPlan);
        var preview = await Confirm(client, id, new { from = "2026-12-08", back = "2027-01-11", reason = "Personal", activity = "Rest" });
        preview.GetProperty("return").GetString().ShouldBe("Reassess");
        preview.GetProperty("rebuilt").GetBoolean().ShouldBeTrue();
        var plan = await Plan(client, id);
        Between(plan, "2026-12-08", "2027-01-11").ShouldBeEmpty();
        plan.GetProperty("weeks").EnumerateArray().Last().GetProperty("sessions").EnumerateArray().ShouldContain(s => s.GetProperty("type").GetString() == "Race");
        plan.GetProperty("replan").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_race_date_the_runner_set_can_move_with_the_break_but_an_organised_race_cannot()
    {
        await using var factory = new StartLineApiFactory();
        var client = await Runner(factory, new(2026, 10, 8, 10, 0, 0, TimeSpan.Zero));
        var id = await Save(client, Half());
        factory.Time.SetUtcNow(MidPlan);
        var before = await Plan(client, id);
        var preview = await Confirm(client, id, new { from = "2026-12-14", back = "2026-12-28", reason = "Holiday", activity = "Rest", moveRace = true });
        preview.GetProperty("canMoveRace").GetBoolean().ShouldBeTrue();
        preview.GetProperty("after").GetProperty("raceDate").GetString().ShouldBe("2027-03-14");
        var plan = await Plan(client, id);
        plan.GetProperty("race").GetProperty("date").GetString().ShouldBe("2027-03-14");
        // Weeks already run stay as they were asked for, even the first ones, which a full-length plan to the new date has no room for.
        Between(plan, "2026-10-12", "2026-12-07").ShouldBe(Between(before, "2026-10-12", "2026-12-07"));
        plan.GetProperty("weeks").EnumerateArray().Select(w => w.GetProperty("number").GetInt32()).ShouldBe(Enumerable.Range(1, plan.GetProperty("weeks").GetArrayLength()));
        // Taking the break back takes the race back with it.
        var cancelled = await Json(await client.DeleteAsync(Url($"{Plans}/{id}/breaks/{plan.GetProperty("breaks")[0].GetProperty("id").GetGuid()}")));
        cancelled.GetProperty("plan").GetProperty("race").GetProperty("date").GetString().ShouldBe("2027-02-28");
        Sessions(cancelled.GetProperty("plan")).ShouldBe(Sessions(before));

        var races = await Json(await client.GetAsync(Url("/api/v1/races")));
        var race = races.EnumerateArray().First(r => string.CompareOrdinal(r.GetProperty("date").GetString(), "2027-02-15") > 0 && string.CompareOrdinal(r.GetProperty("date").GetString(), "2027-08-01") < 0
            && r.GetProperty("distanceKm").GetDouble() is > 9 and < 60);
        var other = await Runner(factory, MidPlan);
        var km = race.GetProperty("distanceKm").GetDouble();
        var organised = await Save(other, new
        {
            raceSlug = race.GetProperty("slug").GetString(),
            goalTime = TimeSpan.FromMinutes(Math.Round(km * 6)).ToString("c", System.Globalization.CultureInfo.InvariantCulture),
            runDays = new[] { "Tuesday", "Thursday", "Sunday" },
            longRunDay = "Sunday",
            currentWeeklyKm = 30,
            experience = "Regular",
            planFrom = "2026-12-07",
            version = 3
        });
        var asked = new { from = "2026-12-28", back = "2027-01-04", reason = "Holiday", activity = "Rest" };
        (await Json(await other.PostAsJsonAsync(Url($"{Plans}/{organised}/breaks/preview"), asked))).GetProperty("canMoveRace").GetBoolean().ShouldBeFalse();
        (await other.PostAsJsonAsync(Url($"{Plans}/{organised}/breaks/preview"), new { asked.from, asked.back, asked.reason, asked.activity, moveRace = true })).IsSuccessStatusCode.ShouldBeFalse();
    }

    [Fact]
    public async Task Holidays_entered_with_a_new_plan_show_in_its_preview_and_are_saved_as_breaks()
    {
        await using var factory = new StartLineApiFactory();
        var client = await Runner(factory, new(2026, 10, 8, 10, 0, 0, TimeSpan.Zero));
        var plan = Half(holidays: [new { from = "2026-11-23", back = "2026-11-30", activity = "Rest" }]);
        var preview = await Json(await client.PostAsJsonAsync(Url("/api/v1/plans"), plan));
        Between(preview, "2026-11-23", "2026-11-30").ShouldBeEmpty();
        preview.GetProperty("weeks").EnumerateArray().Single(w => w.GetProperty("startDate").GetString() == "2026-11-23").GetProperty("isCutback").GetBoolean().ShouldBeTrue();
        var saved = await Plan(client, await Save(client, plan));
        saved.GetProperty("breaks").GetArrayLength().ShouldBe(1);
        Sessions(saved).ShouldBe(Sessions(preview));
        // The calendar feed a plan's link gives leaves the holiday free too.
        var feed = await client.GetStringAsync(Url("/api/v1/plans/calendar.ics?raceName=Synthetic%20half&distanceKm=21.0975&raceDate=2027-02-28&goalTime=01:55:00&runDays=Tuesday&runDays=Thursday&runDays=Saturday&runDays=Sunday"
            + "&longRunDay=Sunday&currentWeeklyKm=30&experience=Regular&planFrom=2026-10-08&version=3&holidays[0].from=2026-11-23&holidays[0].back=2026-11-30&holidays[0].activity=Rest"));
        feed.ShouldContain("DTSTART;VALUE=DATE:20261201");
        feed.ShouldNotContain("DTSTART;VALUE=DATE:20261124");
        (await client.PostAsJsonAsync(Url("/api/v1/plans"), Half(holidays: [new { from = "2027-02-25", back = "2027-03-05" }]))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_break_lays_over_a_private_prescription_and_cancelling_it_puts_everything_back()
    {
        await using var factory = new StartLineApiFactory();
        factory.Time.SetUtcNow(new(2026, 10, 8, 10, 0, 0, TimeSpan.Zero));
        var subject = Guid.NewGuid().ToString();
        var client = factory.CreateClient().As(subject);
        await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "Synthetic runner", timeZone = "Etc/UTC", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            (await db.Runners.SingleAsync(r => r.IdentitySubject == subject)).SetPrivatePrescriptionsEnabled(true);
            await db.SaveChangesAsync();
        }

        const string imports = "/api/v1/me/private-prescriptions";
        var draft = await Json(await client.PostAsJsonAsync(Url(imports + "/preview"), PrivatePrescriptionTests.Payload()));
        var id = (await Json(await client.PostAsJsonAsync(Url($"{imports}/{draft.GetProperty("importId").GetGuid()}/activate"),
            new { token = draft.GetProperty("token").GetString(), consentToReplace = true }))).GetProperty("planId").GetGuid();
        var written = await Plan(client, id);

        var rest = new { from = "2026-10-12", back = "2026-10-19", reason = "Holiday", activity = "Rest" };
        var preview = await Confirm(client, id, rest);
        preview.GetProperty("canMoveRace").GetBoolean().ShouldBeFalse();
        var away = await Plan(client, id);
        away.GetProperty("isPrivate").GetBoolean().ShouldBeTrue();
        Between(away, "2026-10-12", "2026-10-19").ShouldBeEmpty();
        Between(away, "2026-10-19", "2026-10-26").Sum(s => s.Km).ShouldBeLessThanOrEqualTo(Between(written, "2026-10-19", "2026-10-26").Sum(s => s.Km));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.AsNoTracking().SingleAsync(p => p.Id == id);
            // The prescription itself still holds every session its coach wrote.
            stored.Prescription!.Sessions.Count(s => s.Date >= new DateOnly(2026, 10, 12) && s.Date < new DateOnly(2026, 10, 19)).ShouldBeGreaterThan(0);
        }

        var cancelled = await Json(await client.DeleteAsync(Url($"{Plans}/{id}/breaks/{away.GetProperty("breaks")[0].GetProperty("id").GetGuid()}")));
        cancelled.GetProperty("plan").GetRawText().ShouldBe(written.GetRawText());
    }
}
