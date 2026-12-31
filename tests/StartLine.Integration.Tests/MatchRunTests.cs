using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace StartLine.Integration.Tests;

/// <summary>"Was this Tuesday's run?": a recording from another day becomes the planned run, once, everywhere, and can be taken back.</summary>
public sealed class MatchRunTests
{
    private static Uri Url(string path) => new(path, UriKind.Relative);
    private static async Task<JsonElement> Json(HttpResponseMessage response)
    { var body = await response.Content.ReadAsStringAsync(); response.IsSuccessStatusCode.ShouldBeTrue(body); return JsonDocument.Parse(body).RootElement; }

    /// <summary>A 10 km plan from Monday 19 October with runs on Tuesday, Thursday and Sunday; it's Sunday 1 November unless said otherwise.</summary>
    private sealed record Runner(StartLineApiFactory Factory, HttpClient Client, Guid PlanId) : IAsyncDisposable
    {
        public static async Task<Runner> New(int daysEarlier = 0)
        {
            var factory = new StartLineApiFactory();
            factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 1, 16, 0, 0, TimeSpan.Zero).AddDays(-daysEarlier));
            var client = factory.CreateClient().As(Guid.NewGuid().ToString());
            await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "Synthetic runner", timeZone = "Africa/Johannesburg", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }));
            var saved = await Json(await client.PostAsJsonAsync(Url("/api/v1/me/plans"), new { plan = new { raceName = "Flexible 10K", distanceKm = 10, raceDate = "2026-12-20", goalTime = "00:52:00", runDays = new[] { "Tuesday", "Thursday", "Sunday" }, longRunDay = "Sunday", currentWeeklyKm = 40, planFrom = "2026-10-19", version = 5 } }));
            return new(factory, client, saved.GetProperty("id").GetGuid());
        }

        public string Plan => $"/api/v1/me/plans/{PlanId}";

        public async Task<string> PlanText() => (await Json(await Client.GetAsync(Url(Plan)))).GetProperty("plan").GetProperty("weeks").GetRawText();

        public async Task<List<(string Date, string Type, double Km)>> Week() =>
            [.. JsonDocument.Parse(await PlanText()).RootElement.EnumerateArray().SelectMany(w => w.GetProperty("sessions").EnumerateArray())
                .Select(s => (s.GetProperty("date").GetString()!, s.GetProperty("type").GetString()!, s.GetProperty("distanceKm").GetDouble()))
                .Where(s => s.Item2 != "Strength" && string.CompareOrdinal(s.Item1, "2026-10-26") >= 0 && string.CompareOrdinal(s.Item1, "2026-11-01") <= 0)];

        public async Task<Guid> Upload(int day, double km, int hour = 5)
        {
            using var form = new MultipartFormDataContent { { new ByteArrayContent(FitFiles.Run(new DateTime(2026, 10, day, hour, 0, 0, DateTimeKind.Utc), km * 1000, 330)), "file", $"run-{day}-{hour}.fit" } };
            return (await Json(await Client.PostAsync(Url("/api/v1/me/activities"), form))).GetProperty("id").GetGuid();
        }

        public Task<HttpResponseMessage> Match(Guid run, string date, string type) => Client.PostAsJsonAsync(Url($"{Plan}/check-ins/matches"), new { activityId = run, date, sessionType = type });

        public async Task Move(string date, string moveTo)
        {
            var move = new { situation = "MoveRun", date, moveTo };
            var preview = await Json(await Client.PostAsJsonAsync(Url($"{Plan}/life-happens/preview"), move));
            await Json(await Client.PostAsJsonAsync(Url($"{Plan}/life-happens/apply"), new { change = move, token = preview.GetProperty("token").GetString() }));
        }

        /// <summary>Taking the tick back, from the card or any time later, is the undo.</summary>
        public Task<HttpResponseMessage> Untick(string date, string type) => Client.DeleteAsync(Url($"{Plan}/check-ins/{date}/{type}"));

        public async Task<string?> PlannedTypeOf(Guid run) =>
            (await Json(await Client.GetAsync(Url("/api/v1/me/activities")))).EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == run).GetProperty("plannedSessionType").GetString();

        public async Task<(int Planned, int Done)> Adherence()
        {
            var adherence = (await Json(await Client.GetAsync(Url($"{Plan}/insights")))).GetProperty("trends").GetProperty("adherence");
            return (adherence.GetProperty("planned").GetInt32(), adherence.GetProperty("done").GetInt32());
        }

        public ValueTask DisposeAsync() => Factory.DisposeAsync();
    }

    [Fact]
    public async Task A_late_run_becomes_the_planned_one_counts_once_and_the_undo_puts_everything_back()
    {
        await using var runner = await Runner.New();
        var week = await runner.Week();
        var tuesday = week.Single(s => s.Date == "2026-10-27");
        var run = await runner.Upload(28, tuesday.Km);
        var (before, original) = (await runner.Adherence(), await runner.PlanText());
        (await runner.PlannedTypeOf(run)).ShouldBeNull();

        var tick = await Json(await runner.Match(run, tuesday.Date, tuesday.Type));
        (tick.GetProperty("date").GetString(), tick.GetProperty("status").GetString(), tick.GetProperty("activityId").GetGuid()).ShouldBe(("2026-10-28", "Done", run));
        (await runner.Week()).ShouldBe([tuesday with { Date = "2026-10-28" }, .. week.Skip(1)]);
        (await runner.PlannedTypeOf(run)).ShouldBe(tuesday.Type);
        (await runner.Adherence()).ShouldBe((before.Planned, before.Done + 1));
        var log = (await Json(await runner.Client.GetAsync(Url("/api/v1/me/running")))).EnumerateArray().ToList();
        log.Count.ShouldBe(1);
        log[0].GetProperty("date").GetString().ShouldBe("2026-10-28");

        // Once only, and its logged day can't be taken from under it.
        (await runner.Match(run, "2026-10-29", week[1].Type)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await runner.Untick("2026-10-28", tuesday.Type)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await runner.PlanText()).ShouldBe(original);
        (await Json(await runner.Client.GetAsync(Url($"{runner.Plan}/check-ins")))).GetArrayLength().ShouldBe(0);
        (await runner.PlannedTypeOf(run)).ShouldBeNull();
        (await runner.Adherence()).ShouldBe(before);
        // A second tap changes nothing.
        (await runner.Untick("2026-10-28", tuesday.Type)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await runner.PlanText()).ShouldBe(original);
    }

    [Fact]
    public async Task A_day_with_its_own_run_keeps_it()
    {
        await using var runner = await Runner.New();
        var week = await runner.Week();
        var (tuesday, thursday) = (week[0], week[1]);
        var run = await runner.Upload(29, tuesday.Km);
        var original = await runner.PlanText();

        (await runner.Match(run, tuesday.Date, tuesday.Type)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await runner.PlanText()).ShouldBe(original);
        (await runner.PlannedTypeOf(run)).ShouldBe(thursday.Type);
    }

    [Fact]
    public async Task A_moved_run_done_on_yet_another_day_cannot_be_planned_again_until_its_tick_is_gone()
    {
        // On Monday, Sunday's run moves to Wednesday. It's done on Friday.
        await using var runner = await Runner.New(daysEarlier: 6);
        var week = await runner.Week();
        var sunday = week[^1];
        await runner.Move(sunday.Date, "2026-10-28");
        runner.Factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 30, 16, 0, 0, TimeSpan.Zero));
        var tick = await Json(await runner.Match(await runner.Upload(30, sunday.Km), "2026-10-28", sunday.Type));
        var done = await runner.Week();
        done.ShouldBe([.. week.SkipLast(1), sunday with { Date = "2026-10-30" }]);

        Task<HttpResponseMessage> Restore() => runner.Client.PostAsJsonAsync(Url($"{runner.Plan}/adjustments/restore"), new { dates = new[] { sunday.Date } });
        (await Restore()).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await runner.Week()).ShouldBe(done);

        // An Undo from a screen that hasn't seen the runner's later words doesn't take them back.
        await Json(await runner.Client.PutAsJsonAsync(Url($"{runner.Plan}/check-ins/2026-10-30/{sunday.Type}"), new { status = "Done", effort = 6, note = "Felt good", distanceUnreported = false }));
        (await runner.Client.DeleteAsync(Url($"{runner.Plan}/check-ins/2026-10-30/{sunday.Type}?expectedVersion={Uri.EscapeDataString(tick.GetProperty("version").GetString()!)}"))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await runner.Untick("2026-10-30", sunday.Type)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Restore()).IsSuccessStatusCode.ShouldBeTrue();
    }

    [Fact]
    public async Task Undoing_a_later_move_onto_a_done_runs_own_day_does_not_plan_it_again()
    {
        // Sunday's run moves to Wednesday and is done on Friday. Thursday's then moves to Sunday, and that move is undone.
        await using var runner = await Runner.New(daysEarlier: 6);
        var week = await runner.Week();
        var (thursday, sunday) = (week[1], week[2]);
        await runner.Move(sunday.Date, "2026-10-28");
        runner.Factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 29, 4, 0, 0, TimeSpan.Zero));
        await runner.Move(thursday.Date, sunday.Date);
        runner.Factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 30, 16, 0, 0, TimeSpan.Zero));
        await Json(await runner.Match(await runner.Upload(30, sunday.Km), "2026-10-28", sunday.Type));
        var done = await runner.Week();
        (await runner.Client.PostAsJsonAsync(Url($"{runner.Plan}/adjustments/restore"), new { dates = new[] { thursday.Date } })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await runner.Week()).ShouldBe(done);
    }

    [Fact]
    public async Task A_run_goes_back_to_the_day_it_had_been_moved_to_whatever_was_done_on_its_first_day()
    {
        // Tuesday's run moves to Wednesday, but the runner goes out on Tuesday after all: that was Thursday's, early.
        await using var runner = await Runner.New(daysEarlier: 6);
        var week = await runner.Week();
        var (tuesday, thursday) = (week[0], week[1]);
        await runner.Move(tuesday.Date, "2026-10-28");
        runner.Factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 30, 16, 0, 0, TimeSpan.Zero));
        await Json(await runner.Match(await runner.Upload(27, thursday.Km), thursday.Date, thursday.Type));
        var before = await runner.PlanText();
        // Wednesday's was done on Friday.
        await Json(await runner.Match(await runner.Upload(30, tuesday.Km), "2026-10-28", tuesday.Type));
        (await runner.Untick("2026-10-30", tuesday.Type)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await runner.PlanText()).ShouldBe(before);
    }

    [Fact]
    public async Task Rebuilding_the_plan_on_the_day_a_run_was_planned_keeps_it_done_and_the_undo_brings_back_what_was_asked()
    {
        await using var runner = await Runner.New();
        var sunday = (await runner.Week())[^1];
        await Json(await runner.Match(await runner.Upload(31, sunday.Km), sunday.Date, sunday.Type));

        await Json(await runner.Client.PostAsJsonAsync(Url($"{runner.Plan}/replan"), new { replanFrom = "2026-11-01", setback = "MissedTraining", recentWeeklyKm = 20 }));
        (await runner.Week())[^1].ShouldBe(sunday with { Date = "2026-10-31" });

        (await runner.Untick("2026-10-31", sunday.Type)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await runner.Week())[^1].ShouldBe(sunday);
    }

    [Fact]
    public async Task Another_run_moved_onto_the_free_day_stays_there_when_the_tick_is_taken_back()
    {
        // It's Thursday. Its run was done on Wednesday, so Sunday's comes forward to today.
        await using var runner = await Runner.New(daysEarlier: 3);
        var week = await runner.Week();
        var (thursday, sunday) = (week[1], week[2]);
        await Json(await runner.Match(await runner.Upload(28, thursday.Km), thursday.Date, thursday.Type));
        await runner.Move(sunday.Date, thursday.Date);
        var after = await runner.PlanText();
        (await runner.Week()).ShouldBe([week[0], thursday with { Date = "2026-10-28" }, sunday with { Date = thursday.Date }]);

        (await runner.Untick("2026-10-28", thursday.Type)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await runner.PlanText()).ShouldBe(after);
        (await Json(await runner.Client.GetAsync(Url($"{runner.Plan}/check-ins")))).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task A_run_done_early_stays_done_when_a_break_starts_on_the_day_it_was_planned()
    {
        await using var runner = await Runner.New();
        var sunday = (await runner.Week())[^1];
        await Json(await runner.Match(await runner.Upload(31, sunday.Km), sunday.Date, sunday.Type));

        var rest = new { from = "2026-11-01", back = "2026-11-05", reason = "Illness", activity = "Rest" };
        var preview = await Json(await runner.Client.PostAsJsonAsync(Url($"{runner.Plan}/breaks/preview"), rest));
        await Json(await runner.Client.PostAsJsonAsync(Url($"{runner.Plan}/breaks"), new { @break = rest, token = preview.GetProperty("token").GetString() }));
        (await runner.Week())[^1].ShouldBe(sunday with { Date = "2026-10-31" });

        (await runner.Untick("2026-10-31", sunday.Type)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await runner.Week()).ShouldNotContain(s => s.Date == "2026-10-31");
    }

    [Fact]
    public async Task An_answered_day_someone_elses_run_and_a_day_too_far_away_are_refused_and_change_nothing()
    {
        await using var runner = await Runner.New();
        var tuesday = (await runner.Week())[0];
        var (late, far) = (await runner.Upload(28, tuesday.Km), await runner.Upload(20, tuesday.Km));
        var original = await runner.PlanText();

        (await runner.Match(far, tuesday.Date, tuesday.Type)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await runner.Match(Guid.NewGuid(), tuesday.Date, tuesday.Type)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var other = runner.Factory.CreateClient().As(Guid.NewGuid().ToString());
        (await other.PostAsJsonAsync(Url($"{runner.Plan}/check-ins/matches"), new { activityId = late, date = tuesday.Date, sessionType = tuesday.Type })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await Json(await runner.Client.PutAsJsonAsync(Url($"{runner.Plan}/check-ins/{tuesday.Date}/{tuesday.Type}"), new { status = "Skipped" }));
        (await runner.Match(late, tuesday.Date, tuesday.Type)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await runner.PlanText()).ShouldBe(original);
    }
}
