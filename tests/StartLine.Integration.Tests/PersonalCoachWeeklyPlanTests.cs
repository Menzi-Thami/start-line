using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>
/// The coordinated weekly engine end to end on a disposable local database, with synthetic runners, a synthetic private
/// plan and a fake watch account. Accept applies every edit in one revision; decline and stale accepts change nothing.
/// </summary>
[Collection(RemindersInSeries.Name)]
public class PersonalCoachWeeklyPlanTests
{
    private static readonly DateTimeOffset MondayMorning = new(2026, 10, 19, 7, 0, 0, TimeSpan.Zero);
    private const string Week = "2026-10-12";
    private static string Url(string path) => "https://localhost" + path;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue(body);
        return JsonDocument.Parse(body).RootElement;
    }

    private static async Task<(HttpClient Client, Guid RunnerId, Guid PlanId)> Runner(PersonalCoachFactory factory, System.Text.Json.Nodes.JsonObject? payload = null)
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

        var preview = await Json(await client.PostAsJsonAsync(Url("/api/v1/me/private-prescriptions/preview"), payload ?? PrivatePrescriptionTests.Payload()));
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

    /// <summary>Synthetic runners on the weekly engine, the first one the coach's owner, after Monday's review has run.</summary>
    private static async Task<(PersonalCoachFactory Factory, List<(HttpClient Client, Guid Id, Guid Plan)> Runners)> Reviewed(int runners = 1)
    {
        var factory = new PersonalCoachFactory();
        factory.Coach.WeeklyPlans = true;
        var list = new List<(HttpClient, Guid, Guid)>();
        for (var i = 0; i < runners; i++) list.Add(await Runner(factory));
        factory.Coach.RunnerId = list[0].Item2;
        factory.Time.SetUtcNow(MondayMorning);
        await using var scope = factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<IPersonalCoach>().RunDueAsync(factory.Time.GetUtcNow(), CancellationToken.None)).ShouldBeTrue();
        return (factory, list);
    }

    [Fact]
    public async Task Weekly_review_keeps_one_direct_recording_for_the_owner_and_excludes_lookback_and_unconsented_heart_rate()
    {
        await using var factory = new PersonalCoachFactory();
        var owner = await Runner(factory);
        var other = await Runner(factory);
        factory.Coach.WeeklyPlans = true;
        factory.Coach.RunnerId = owner.RunnerId;
        factory.Time.SetUtcNow(MondayMorning);
        var samples = Enumerable.Range(0, 361).Select(i => new ActivitySample(TimeSpan.FromSeconds(i * 5), i * 10, null, 140)).ToList();
        var recording = new ActivityRecording(MondayMorning.AddDays(-1), ActivityKind.Run, samples, DeviceTotals.None);
        factory.Data.Originals = [recording, recording, new ActivityRecording(MondayMorning.AddDays(-8), ActivityKind.Run, samples, DeviceTotals.None)];
        await using var scope = factory.Services.CreateAsyncScope();
        var coach = scope.ServiceProvider.GetRequiredService<IPersonalCoach>();
        (await coach.RunDueAsync(MondayMorning, CancellationToken.None)).ShouldBeTrue();
        (await coach.RunDueAsync(MondayMorning, CancellationToken.None)).ShouldBeFalse();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var kept = await db.Activities.AsNoTracking().SingleAsync(a => a.RunnerId == owner.RunnerId);
        kept.RecordedOnGarmin.ShouldBeTrue();
        kept.Source.ShouldBe(ActivitySource.Upload);
        kept.CachedUntil.ShouldBeNull();
        kept.AverageHeartRate.ShouldBeNull();
        kept.PlannedSession.ShouldNotBeNull();
        (await db.Activities.AnyAsync(a => a.RunnerId == other.RunnerId)).ShouldBeFalse();
    }

    [Fact]
    public async Task Putting_last_weeks_run_on_the_day_it_was_done_keeps_the_open_recommendation_and_the_rest_of_the_week_can_still_change()
    {
        var (factory, runners) = await Reviewed();
        await using var _ = factory;
        var (client, _, plan) = runners[0];
        async Task<Guid> Upload(DateTime start)
        {
            using var form = new MultipartFormDataContent { { new ByteArrayContent(FitFiles.Run(start, 6000, 400)), "file", "run.fit" } };
            return (await Json(await client.PostAsync(Url("/api/v1/me/activities"), form))).GetProperty("id").GetGuid();
        }
        async Task<JsonElement> Suggestion() => (await Json(await client.GetAsync(Url("/api/v1/me/personal-coach")))).GetProperty("suggestion");
        var offered = (await Suggestion()).GetRawText();

        var run = await Upload(new(2026, 10, 14, 6, 0, 0, DateTimeKind.Utc));
        await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/check-ins/matches"), new { activityId = run, date = "2026-10-13", sessionType = "Easy" }));
        (await Suggestion()).GetRawText().ShouldBe(offered);
        (await client.DeleteAsync(Url($"/api/v1/me/plans/{plan}/check-ins/2026-10-14/Easy"))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Suggestion()).GetRawText().ShouldBe(offered);
        await Json(await client.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{Week}/accept"), null));

        // Tuesday's run done on Wednesday, today: it's done, so it doesn't stand in the way of moving Thursday's.
        factory.Time.SetUtcNow(new(2026, 10, 21, 16, 0, 0, TimeSpan.Zero));
        await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/check-ins/matches"),
            new { activityId = await Upload(new(2026, 10, 21, 6, 0, 0, DateTimeKind.Utc)), date = "2026-10-20", sessionType = "Easy" }));
        var move = await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/life-happens/preview"), new { situation = "MoveRun", date = "2026-10-22", moveTo = "2026-10-23" }));
        move.GetProperty("changes").GetArrayLength().ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task A_hard_week_proposes_one_bundle_that_applies_together_once_and_undoes_together()
    {
        var (factory, runners) = await Reviewed(2);
        await using var _ = factory;
        var (owner, other) = (runners[0], runners[1]);

        var coach = await Json(await owner.Client.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("latest").GetProperty("change").GetProperty("kind").GetString().ShouldBe("WeeklyPlan");
        var suggestion = coach.GetProperty("suggestion");
        suggestion.GetProperty("status").GetString().ShouldBe("Pending");
        var proposal = suggestion.GetProperty("proposal");
        proposal.GetProperty("source").GetString().ShouldBe("Rules");
        var edits = proposal.GetProperty("edits").EnumerateArray().ToList();
        edits.Count.ShouldBeGreaterThan(1);
        // A strained week is lighter in the gym too: Friday's lower body, and only that.
        edits.Single(e => e.GetProperty("before").GetProperty("type").GetString() == "Strength").GetProperty("before").GetProperty("date").GetString().ShouldBe("2026-10-23");
        suggestion.GetProperty("summary").GetString()!.ShouldEndWith("3 runs adjusted, 1 gym session lighter.");
        (await Km(owner.Client, owner.Plan, "2026-10-20")).ShouldBe(6);   // shown, not applied

        (await other.Client.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{Week}/accept"), null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.Client.PostAsync(Url($"/api/v1/me/personal-coach/changes/{Week}/undo"), null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        coach = await Json(await owner.Client.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{Week}/accept"), null));
        coach.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Accepted");
        var again = await Json(await owner.Client.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{Week}/accept"), null));   // double tap
        again.GetProperty("changes").GetArrayLength().ShouldBe(1);
        (await owner.Client.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{Week}/decline"), null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        foreach (var date in new[] { "2026-10-20", "2026-10-22", "2026-10-25" })
            (await Km(owner.Client, owner.Plan, date)).ShouldBe(5.1, 0.001);
        (await Km(owner.Client, owner.Plan, "2026-10-18")).ShouldBe(6);     // past: unchanged
        (await Km(other.Client, other.Plan, "2026-10-20")).ShouldBe(6);     // someone else's plan: untouched
        (await Gym(factory, owner.Plan)).ShouldBe((25, true));
        var change = again.GetProperty("changes")[0];
        change.GetProperty("undoable").GetBoolean().ShouldBeTrue();
        change.GetProperty("edits").GetArrayLength().ShouldBe(edits.Count);

        var undone = await Json(await owner.Client.PostAsync(Url($"/api/v1/me/personal-coach/changes/{Week}/undo"), null));
        undone.GetProperty("changes")[0].GetProperty("undoneAt").ValueKind.ShouldBe(JsonValueKind.String);
        foreach (var date in new[] { "2026-10-20", "2026-10-22", "2026-10-25" })
            (await Km(owner.Client, owner.Plan, date)).ShouldBe(6);
        (await owner.Client.PostAsync(Url($"/api/v1/me/personal-coach/changes/{Week}/undo"), null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Gym(factory, owner.Plan)).ShouldBe((40, true));
    }

    private static async Task<(int? Minutes, bool Reduced)> Gym(PersonalCoachFactory factory, Guid plan)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var gym = (await db.SavedPlans.AsNoTracking().SingleAsync(p => p.Id == plan)).Prescription!.Sessions
            .Single(s => s.Date == new DateOnly(2026, 10, 23) && s.Type == Domain.Plans.SessionType.Strength);
        return (gym.DurationMinutes, gym.ReducedLoad);
    }

    /// <summary>Hard legs two days before the long run, in a good week: it moves, shows on its new day everywhere, and goes back.</summary>
    [Fact]
    public async Task A_hard_leg_day_moves_when_accepted_goes_back_on_undo_and_the_runners_own_move_wins()
    {
        await using var factory = new PersonalCoachFactory();
        factory.Coach.WeeklyPlans = true;
        factory.Data.WellRecovered = true;
        var (payload, legs) = HardFriday();
        var (client, runner, plan) = await Runner(factory, payload);
        factory.Coach.RunnerId = runner;
        factory.Time.SetUtcNow(MondayMorning);
        await using (var scope = factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IPersonalCoach>().RunDueAsync(factory.Time.GetUtcNow(), CancellationToken.None)).ShouldBeTrue();
        async Task<JsonElement> Coach() => await Json(await client.GetAsync(Url("/api/v1/me/personal-coach")));
        async Task<List<JsonElement>> Shown() => [.. (await Json(await client.GetAsync(Url($"/api/v1/me/plans/{plan}")))).GetProperty("plan").GetProperty("weeks")
            .EnumerateArray().SelectMany(w => w.GetProperty("sessions").EnumerateArray()).Where(s => s.GetProperty("prescriptionId").GetGuid() == legs["id"]!.GetValue<Guid>())];

        // Friday is two days before the long run. Wednesday is the nearest day without gym that is clear of it.
        var edit = (await Coach()).GetProperty("suggestion").GetProperty("proposal").GetProperty("edits").EnumerateArray()
            .Single(e => e.GetProperty("before").GetProperty("type").GetString() == "Strength");
        var moved = edit.GetProperty("after").GetProperty("date").GetString()!;
        moved.ShouldBe("2026-10-21");
        (await Coach()).GetProperty("suggestion").GetProperty("summary").GetString()!.ShouldContain("1 gym session moved");
        (await Shown()).Single().GetProperty("date").GetString().ShouldBe("2026-10-23");   // shown, not applied

        await Json(await client.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{Week}/accept"), null));
        (await Shown()).Single().GetProperty("date").GetString().ShouldBe(moved);
        await Json(await client.PostAsync(Url($"/api/v1/me/personal-coach/changes/{Week}/undo"), null));
        (await Shown()).Single().GetProperty("date").GetString().ShouldBe("2026-10-23");
    }

    /// <summary>Hard legs on Friday 23 October, two days before the long run.</summary>
    private static (System.Text.Json.Nodes.JsonObject Payload, System.Text.Json.Nodes.JsonNode Legs) HardFriday()
    {
        var payload = PrivatePrescriptionTests.Payload();
        var legs = payload["prescription"]!["sessions"]!.AsArray().Single(s => s!["date"]!.GetValue<string>() == "2026-10-23" && s["type"]!.GetValue<string>() == "Strength")!;
        (legs["targetRpe"], legs["reducedLoad"], legs["sets"]) = (8, false, 8);
        return (payload, legs);
    }

    [Fact]
    public async Task Easier_paces_after_a_slow_time_trial_are_not_replaced_by_a_leg_day()
    {
        await using var factory = new PersonalCoachFactory();
        factory.Coach.WeeklyPlans = true;
        factory.Data.WellRecovered = true;
        var (payload, _) = HardFriday();
        foreach (var pace in payload["prescription"]!["paces"]!.AsArray())
            (pace!["fastestSecondsPerKm"], pace["slowestSecondsPerKm"]) = pace["zone"]!.GetValue<string>() is "Easy" or "LongRun" or "Recovery" ? (440, 470) : (300, 310);
        var trial = payload["prescription"]!["sessions"]!.AsArray().Single(s => s!["date"]!.GetValue<string>() == "2026-10-15" && s["type"]!.GetValue<string>() == "Easy")!;
        (trial["type"], trial["zone"], trial["targetRpe"], trial["timeTrial"]) = ("Tempo", "Race", 9, true);
        trial["steps"]![0]!["zone"] = "Race";
        var (client, runner, _) = await Runner(factory, payload);
        factory.Coach.RunnerId = runner;
        factory.Time.SetUtcNow(MondayMorning);
        await using (var scope = factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IPersonalCoach>().RunDueAsync(factory.Time.GetUtcNow(), CancellationToken.None)).ShouldBeTrue();

        var coach = await Json(await client.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("suggestion").GetProperty("kind").GetString().ShouldBe("Paces");
        coach.GetProperty("suggestion").GetProperty("summary").GetString()!.ShouldContain("easier");
        coach.GetProperty("latest").GetProperty("evidenceNotes").EnumerateArray().ShouldContain(n => n.GetString()!.StartsWith("Leg day on Fri 23 Oct", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Moving_gym_before_answering_keeps_the_runners_day_and_refuses_the_old_recommendation()
    {
        var (factory, runners) = await Reviewed();
        await using var _ = factory;
        var owner = runners[0];
        var gym = (await Json(await owner.Client.GetAsync(Url("/api/v1/me/personal-coach")))).GetProperty("suggestion").GetProperty("proposal").GetProperty("edits").EnumerateArray()
            .Single(e => e.GetProperty("before").GetProperty("type").GetString() == "Strength").GetProperty("sessionId").GetGuid();
        var move = Url($"/api/v1/me/private-prescriptions/plans/{owner.Plan}/gym/{gym}/move");
        var token = (await Json(await owner.Client.PostAsJsonAsync(move, new { target = "2026-10-24" }))).GetProperty("token").GetString();
        await Json(await owner.Client.PostAsJsonAsync(move, new { target = "2026-10-24", token }));

        (await owner.Client.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{Week}/accept"), null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await using var scope = factory.Services.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.AsNoTracking().SingleAsync(p => p.Id == owner.Plan);
        saved.GymMoves.Single().Date.ShouldBe(new DateOnly(2026, 10, 24));
        saved.PrescriptionChanges.ShouldBeEmpty();
        (await Gym(factory, owner.Plan)).ShouldBe((40, true));
    }

    [Fact]
    public async Task Declining_keeps_every_session()
    {
        var (factory, runners) = await Reviewed();
        await using var _ = factory;
        var owner = runners[0];

        var kept = await Json(await owner.Client.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{Week}/decline"), null));
        kept.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Declined");
        kept.GetProperty("changes").GetArrayLength().ShouldBe(0);
        (await Km(owner.Client, owner.Plan, "2026-10-20")).ShouldBe(6);
        (await Km(owner.Client, owner.Plan, "2026-10-25")).ShouldBe(6);
    }

    [Fact]
    public async Task Logging_an_edited_session_makes_the_recommendation_stale_and_accepting_it_changes_nothing()
    {
        var (factory, runners) = await Reviewed();
        await using var _ = factory;
        var owner = runners[0];
        factory.Time.SetUtcNow(MondayMorning.AddHours(3));
        (await owner.Client.PutAsJsonAsync(Url($"/api/v1/me/plans/{owner.Plan}/check-ins/2026-10-20/Easy"),
            new { status = "Skipped" })).EnsureSuccessStatusCode();

        var coach = await Json(await owner.Client.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("NeedsReview");
        var rejected = await owner.Client.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{Week}/accept"), null);
        rejected.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await rejected.Content.ReadAsStringAsync()).ShouldContain("suggestion_changed");
        (await Km(owner.Client, owner.Plan, "2026-10-22")).ShouldBe(6);
    }

    [Fact]
    public async Task A_checked_in_run_gets_feedback_straight_away_and_soreness_illness_and_cramps_are_kept()
    {
        var (factory, runners) = await Reviewed();
        await using var _ = factory;
        var owner = runners[0];
        factory.Time.SetUtcNow(MondayMorning.AddHours(2));

        var saved = await Json(await owner.Client.PutAsJsonAsync(Url($"/api/v1/me/plans/{owner.Plan}/check-ins/2026-10-18/LongRun"),
            new { status = "Done", effort = 7, soreness = "Heavy", ill = true, cramps = true, distanceKm = 6.2 }));
        saved.GetProperty("soreness").GetString().ShouldBe("Heavy");
        saved.GetProperty("ill").GetBoolean().ShouldBeTrue();
        saved.GetProperty("cramps").GetBoolean().ShouldBeTrue();

        var coach = await Json(await owner.Client.GetAsync(Url("/api/v1/me/personal-coach")));
        var after = coach.GetProperty("afterRun");
        after.GetProperty("date").GetString().ShouldBe("2026-10-18");
        var lines = after.GetProperty("lines").EnumerateArray().Select(l => l.GetString()!).ToList();
        lines.ShouldContain("6.2 of 6 km.");
        lines.ShouldContain("Felt 7/10 against 4/10 planned: harder than it should have.");
        lines.ShouldContain(l => l.Contains("salt problem", StringComparison.Ordinal));
        after.GetProperty("nextWeek").GetString()!.ShouldStartWith("Increases are paused");
    }

    [Fact]
    public async Task A_recommendation_names_the_runs_already_on_the_watch()
    {
        var (factory, runners) = await Reviewed();
        await using var _ = factory;
        var owner = runners[0];

        (await owner.Client.GetAsync(Url($"/api/v1/me/plans/{owner.Plan}/sessions/2026-10-22/Easy/workout.fit"))).EnsureSuccessStatusCode();
        var coach = await Json(await owner.Client.GetAsync(Url("/api/v1/me/personal-coach")));
        var onWatch = coach.GetProperty("suggestion").GetProperty("onWatch").EnumerateArray().Select(e => e.GetGuid()).ToList();
        onWatch.Count.ShouldBe(1);
        coach.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Pending");   // a download doesn't make it stale

        var accepted = await Json(await owner.Client.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{Week}/accept"), null));
        accepted.GetProperty("changes")[0].GetProperty("onWatch").EnumerateArray().Single().GetGuid().ShouldBe(onWatch[0]);
    }

    /// <summary>The steps a watch would run: what each one lasts, its speed range and how often it repeats.</summary>
    private static async Task<string> OnWatch(HttpClient client, Guid plan, string day, string type = "Easy")
    {
        var response = await client.GetAsync(Url($"/api/v1/me/plans/{plan}/sessions/{day}/{type}/workout.fit"));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var file = WorkoutFileTests.Decode(await response.Content.ReadAsByteArrayAsync());
        return string.Join("; ", file.Steps.Select(s => FormattableString.Invariant(
            $"{s.GetDurationType()} {s.GetDurationDistance()} {s.GetDurationTime()} {s.GetCustomTargetSpeedLow():0.###}-{s.GetCustomTargetSpeedHigh():0.###} x{s.GetRepeatSteps()}")));
    }

    [Fact]
    public async Task The_watch_file_follows_an_accepted_week_and_its_undo_and_old_copies_are_named()
    {
        var (factory, runners) = await Reviewed();
        await using var _ = factory;
        var owner = runners[0];
        const string day = "2026-10-22";
        async Task<JsonElement> Coach() => await Json(await owner.Client.GetAsync(Url("/api/v1/me/personal-coach")));
        static int Stale(JsonElement coach) => coach.GetProperty("changes")[0].GetProperty("onWatch").GetArrayLength();

        var written = await OnWatch(owner.Client, owner.Plan, day);
        written.ShouldContain("Distance 6000");
        await Coach();
        (await OnWatch(owner.Client, owner.Plan, day)).ShouldBe(written);   // a suggestion changes no file

        await Json(await owner.Client.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{Week}/accept"), null));
        Stale(await Coach()).ShouldBe(1);
        var eased = await OnWatch(owner.Client, owner.Plan, day);
        eased.ShouldContain("Distance 5100");
        Stale(await Coach()).ShouldBe(0);   // downloaded again: the watch is up to date

        await Json(await owner.Client.PostAsync(Url($"/api/v1/me/personal-coach/changes/{Week}/undo"), null));
        Stale(await Coach()).ShouldBe(1);
        (await OnWatch(owner.Client, owner.Plan, day)).ShouldBe(written);
        Stale(await Coach()).ShouldBe(0);
    }

    [Fact]
    public async Task A_run_downloaded_on_the_day_it_was_moved_to_is_remembered()
    {
        await using var factory = new PersonalCoachFactory();
        var (client, runner, plan) = await Runner(factory);
        factory.Coach.RunnerId = runner;
        var change = new { situation = "MoveRun", date = "2026-10-08", moveTo = "2026-10-09" };
        var preview = await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/life-happens/preview"), change));
        await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/plans/{plan}/life-happens/apply"), new { change, token = preview.GetProperty("token").GetString() }));

        (await OnWatch(client, plan, "2026-10-09")).ShouldContain("Distance 6000");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var moved = (await db.SavedPlans.AsNoTracking().SingleAsync(p => p.Id == plan)).Prescription!.Sessions
            .Single(s => s.Date == new DateOnly(2026, 10, 8) && s.Type == Domain.Plans.SessionType.Easy);
        var export = await db.WatchExports.AsNoTracking().SingleAsync(e => e.SavedPlanId == plan);
        export.SessionId.ShouldBe(moved.Id);
        export.Matches(moved).ShouldBeTrue();
    }

    [Fact]
    public async Task The_owner_sees_coach_status_and_can_check_the_AI_and_Garmin_without_secrets()
    {
        var (factory, runners) = await Reviewed(2);
        await using var _ = factory;
        var (owner, other) = (runners[0], runners[1]);

        var status = await Json(await owner.Client.GetAsync(Url("/api/v1/me/personal-coach/status")));
        status.GetProperty("coachOn").GetBoolean().ShouldBeTrue();
        status.GetProperty("weeklyEngineOn").GetBoolean().ShouldBeTrue();
        status.GetProperty("aiConfigured").GetBoolean().ShouldBeFalse();
        status.GetProperty("aiWillRun").GetBoolean().ShouldBeFalse();
        status.GetProperty("lastReviewWeek").GetString().ShouldBe(Week);
        status.GetProperty("lastOutcome").GetString().ShouldBe("rules_only");
        var body = status.GetRawText();
        body.ShouldNotContain(owner.Id.ToString());
        body.ShouldNotContain("key", Case.Insensitive);

        var ai = await Json(await owner.Client.PostAsync(Url("/api/v1/me/personal-coach/status/check-ai"), null));
        ai.GetProperty("outcome").GetString().ShouldBe("not_configured");
        var garmin = await Json(await owner.Client.PostAsync(Url("/api/v1/me/personal-coach/status/check-garmin"), null));
        garmin.GetProperty("outcome").GetString().ShouldBe("ok");
        garmin.GetProperty("runs").GetInt32().ShouldBeGreaterThan(0);
        factory.Data.Down = true;
        (await Json(await owner.Client.PostAsync(Url("/api/v1/me/personal-coach/status/check-garmin"), null))).GetProperty("outcome").GetString().ShouldBe("outage");

        (await other.Client.GetAsync(Url("/api/v1/me/personal-coach/status"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.Client.PostAsync(Url("/api/v1/me/personal-coach/status/check-ai"), null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Turning_the_engine_off_returns_to_the_single_change_review()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, _) = await Runner(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        await using (var scope = factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IPersonalCoach>().RunDueAsync(factory.Time.GetUtcNow(), CancellationToken.None)).ShouldBeTrue();

        var coach = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("latest").GetProperty("change").GetProperty("kind").GetString().ShouldBe("LighterWeek");
        coach.GetProperty("suggestion").TryGetProperty("proposal", out var proposal).ShouldBeTrue();
        proposal.ValueKind.ShouldBe(JsonValueKind.Null);
    }
}
