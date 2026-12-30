using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>The run analysis through the API: whose run it is, the runner's own finish, and only changes that were really accepted.</summary>
public sealed class RunAnalysisTests(StartLineApiFactory factory) : IClassFixture<StartLineApiFactory>
{
    private static readonly DateOnly RaceDay = new(2026, 10, 4);
    private static readonly DateTime RaceMorning = new(2026, 10, 4, 5, 0, 0, DateTimeKind.Utc);
    private static readonly object Profile = new { displayName = "Naledi", timeZone = "Africa/Johannesburg", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true, heartRateConsent = true };

    private static Uri Url(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue(body);
        return JsonDocument.Parse(body).RootElement;
    }

    private async Task<(HttpClient Client, Guid RunnerId)> Runner()
    {
        var client = factory.CreateClient().As(Guid.NewGuid().ToString());
        return (client, (await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), Profile))).GetProperty("id").GetGuid());
    }

    private async Task<T> InDatabase<T>(Func<StartLineDbContext, Task<T>> work)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var result = await work(db);
        await db.SaveChangesAsync();
        return result;
    }

    private Task<Guid> Plan(Guid runnerId, DateOnly raceDate) => InDatabase(db =>
    {
        var plan = SavedPlan.Create(runnerId, "Spring 10K", new SavedPlanInputs(null, "Spring 10K", 10, raceDate, TimeSpan.FromMinutes(50),
            [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday], DayOfWeek.Sunday, 25, Experience.Regular, [], new(2026, 8, 10), GeneratorVersion: 2));
        db.SavedPlans.Add(plan);
        return Task.FromResult(plan.Id);
    });

    private static async Task<Guid> Upload(HttpClient client, DateTime start, params Stretch[] stretches)
    {
        var bytes = new ByteArrayContent(FitFiles.Run(start, stretches));
        bytes.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return (await Json(await client.PostAsync(Url("/api/v1/me/activities"), new MultipartFormDataContent { { bytes, "file", "run.fit" } }))).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> Analysis(HttpClient client, Guid id) => await Json(await client.GetAsync(Url($"/api/v1/me/activities/{id}/analysis")));

    [Fact]
    public async Task A_race_is_unconfirmed_until_the_runner_answers_and_the_answer_is_kept()
    {
        var (client, runnerId) = await Runner();
        var plan = await Plan(runnerId, RaceDay);
        var run = await Upload(client, RaceMorning, new Stretch(6000, 295), new Stretch(3700, 350));

        var before = await Analysis(client, run);

        before.GetProperty("analysis").GetProperty("purpose").GetString().ShouldBe("Race");
        before.GetProperty("analysis").GetProperty("shift").GetProperty("fromKm").GetDouble().ShouldBe(6);
        var race = before.GetProperty("race");
        race.GetProperty("planId").GetGuid().ShouldBe(plan);
        race.GetProperty("coveredShare").GetDouble().ShouldBe(0.97, tolerance: 0.001);
        race.GetProperty("goalSeconds").GetDouble().ShouldBe(3000);
        race.GetProperty("result").ValueKind.ShouldBe(JsonValueKind.Null);
        before.GetProperty("impact").GetProperty("kind").GetString().ShouldBe("PlanFinished");

        await Json(await client.PutAsJsonAsync(Url($"/api/v1/me/journey/plans/{plan}/race-result"),
            new { outcome = "Finished", raceDate = "2026-10-04", finishTime = "00:52:10", activityId = run }));

        var after = (await Analysis(client, run)).GetProperty("race").GetProperty("result");
        after.GetProperty("outcome").GetString().ShouldBe("Finished");
        after.GetProperty("finishTime").GetString().ShouldBe("00:52:10");
        after.GetProperty("version").GetString().ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task Training_impact_needs_an_accepted_change_from_a_review_that_read_the_run()
    {
        var (client, runnerId) = await Runner();
        var plan = await Plan(runnerId, new(2026, 11, 15));
        var sunday = await InDatabase(db => Task.FromResult(new DateOnly(2026, 10, 4)));
        var run = await Upload(client, RaceMorning, new Stretch(12_000, 420));
        var type = (await Json(await client.GetAsync(Url($"/api/v1/me/activities/{run}")))).GetProperty("plan").GetProperty("sessionType").GetString()!;
        await InDatabase(db =>
        {
            db.SessionCheckIns.Add(SessionCheckIn.Create(plan, sunday, Enum.Parse<SessionType>(type), new CheckInAnswers(CheckInStatus.Done, 7, Soreness: LegSoreness.Mild)));
            return Task.FromResult(0);
        });

        var before = await Analysis(client, run);
        before.GetProperty("impact").GetProperty("kind").GetString().ShouldBe("NothingChanged");
        before.GetProperty("impact").GetProperty("countsInReview").GetBoolean().ShouldBeTrue();
        before.GetProperty("feedback").GetProperty("effort").GetInt32().ShouldBe(7);
        before.GetProperty("race").ValueKind.ShouldBe(JsonValueKind.Null);

        // A later week's change came from a review of other runs, so this one gets no credit for it.
        await Call(plan, CoachDecision.AsPlanned(new(2026, 10, 12), CoachVerdict.Struggling, CoachReason.FeltHarderThanPlanned) with { HoldVolume = true });
        (await Analysis(client, run)).GetProperty("impact").GetProperty("kind").GetString().ShouldBe("NothingChanged");

        // The review that read this run's week changed the next one.
        await Call(plan, CoachDecision.AsPlanned(new(2026, 10, 5), CoachVerdict.Struggling, CoachReason.MissedVolume) with { HoldVolume = true });
        var applied = (await Analysis(client, run)).GetProperty("impact");
        applied.GetProperty("kind").GetString().ShouldBe("Applied");
        applied.GetProperty("weekStart").GetString().ShouldBe("2026-10-05");
        applied.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).ShouldBe(["MissedVolume"]);

        // The same change, accepted before this run was here to be read, had nothing to do with it.
        await InDatabase(db => db.CoachWeeks.Where(w => w.SavedPlanId == plan)
            .ExecuteUpdateAsync(set => set.SetProperty(w => w.CreatedAt, RaceMorning.AddDays(-1))));
        var unrelated = (await Analysis(client, run)).GetProperty("impact");
        unrelated.GetProperty("kind").GetString().ShouldBe("NothingChanged");
        unrelated.GetProperty("countsInReview").GetBoolean().ShouldBeFalse();
    }

    private Task<int> Call(Guid plan, CoachDecision decision) => InDatabase(db =>
    {
        db.CoachWeeks.Add(CoachWeek.From(plan, decision));
        return Task.FromResult(0);
    });

    [Fact]
    public async Task An_unplanned_run_has_an_analysis_and_no_plan_to_change()
    {
        var (client, _) = await Runner();
        var analysis = await Analysis(client, await Upload(client, RaceMorning, new Stretch(5000, 360)));

        analysis.GetProperty("analysis").GetProperty("purpose").GetString().ShouldBe("Unstructured");
        analysis.GetProperty("analysis").GetProperty("sections").GetArrayLength().ShouldBe(5);
        analysis.GetProperty("impact").GetProperty("kind").GetString().ShouldBe("NoPlan");
    }

    [Fact]
    public async Task Another_runners_analysis_is_not_found()
    {
        var (owner, _) = await Runner();
        var (other, _) = await Runner();
        var run = await Upload(owner, RaceMorning, new Stretch(5000, 360));

        (await other.GetAsync(Url($"/api/v1/me/activities/{run}/analysis"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await factory.CreateClient().GetAsync(Url($"/api/v1/me/activities/{run}/analysis"))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
