using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Domain.Activities;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

public partial class PrivateCoachPilotTests
{
    /// <summary>Replaces the runner's plan with a made-up marathon plan that started before today and had a 5 km time trial yesterday.</summary>
    private static async Task<Runner> Marathon(PilotFactory factory, Runner owner, int trialDaysAgo = 1)
    {
        var today = DateOnly.FromDateTime(factory.Time.GetUtcNow().UtcDateTime);
        PrivateStep Step(double km, PaceZone zone, double fast, double slow) => new(StepKind.Run, km, null, zone, fast, slow, null, 1, []);
        PrivateSession Session(int day, SessionType type, string title, params PrivateStep[] steps) => new(Guid.NewGuid(), today.AddDays(day), type, title, 6, steps[^1].Zone, steps);
        var race = today.AddDays(60);
        var prescription = new PrivatePrescription(1,
        [
            Session(-trialDaysAgo, SessionType.Tempo, "5 km time trial", Step(1.5, PaceZone.Easy, 400, 430), Step(5, PaceZone.Race, 290, 310)),
            Session(3, SessionType.Tempo, "Tempo at 5:20–5:30", Step(6, PaceZone.Tempo, 320, 330)),
            Session(6, SessionType.LongRunRacePace, "Long run", Step(12, PaceZone.LongRun, 400, 430), Step(6, PaceZone.Race, 341, 346)),
            Session(60, SessionType.Race, "Race", Step(5, PaceZone.Race, 351, 356), Step(37.195, PaceZone.Race, 341, 346)),
        ],
        [new(PaceZone.Easy, 400, 430), new(PaceZone.LongRun, 400, 430), new(PaceZone.Recovery, 450, 480), new(PaceZone.Tempo, 320, 330), new(PaceZone.Interval, 290, 300), new(PaceZone.Race, 341, 346)]);
        var inputs = new SavedPlanInputs(null, "Synthetic marathon", 42.195, race, TimeSpan.FromHours(4), [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Sunday],
            DayOfWeek.Sunday, 40, default, [], today.AddDays(-14), StartOn: today.AddDays(-14));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        db.SavedPlans.Remove(await db.SavedPlans.SingleAsync(p => p.Id == owner.PlanId));
        await db.SaveChangesAsync();
        var plan = SavedPlan.CreatePrivate(owner.RunnerId, "Synthetic marathon", inputs, prescription);
        db.SavedPlans.Add(plan);
        await db.SaveChangesAsync();
        return owner with { PlanId = plan.Id };
    }

    private static Task<HttpResponseMessage> PreviewAim(Runner owner, string aim, string trainFrom = "04:00:00", HttpClient? client = null) =>
        (client ?? owner.Client).PostAsJsonAsync(Url($"/api/v1/me/plans/{owner.PlanId}/race-aim/preview"), new { aim, trainFrom });
    private static Task<HttpResponseMessage> SaveAim(Runner owner, string aim, string? stamp, string trainFrom = "04:00:00") =>
        owner.Client.PutAsJsonAsync(Url($"/api/v1/me/plans/{owner.PlanId}/race-aim"), new { aim, trainFrom, stamp });

    private static double Tempo(JsonElement plan) => plan.GetProperty("paces").EnumerateArray().Single(p => p.GetProperty("zone").GetString() == "Tempo").GetProperty("fastestSecondsPerKm").GetDouble();

    [Fact]
    public async Task A_target_is_previewed_exactly_saved_as_previewed_and_undone_by_the_first_target()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        owner = await Marathon(factory, owner);
        var before = await Plan(owner.Client, owner.PlanId!.Value);
        var preview = await Json(await PreviewAim(owner, "03:45:01"));
        (await Plan(owner.Client, owner.PlanId.Value)).ToString().ShouldBe(before.ToString());
        Tempo(preview.GetProperty("plan")).ShouldBe(312);
        preview.GetProperty("notes").EnumerateArray().Select(n => n.GetString()!).ShouldContain(n => n.Contains("A time trial or race can take them further", StringComparison.Ordinal));

        var stamp = preview.GetProperty("stamp").GetString()!;
        (await SaveAim(owner, "03:45:01", Convert.ToBase64String(new byte[8]))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        Tempo(await Plan(owner.Client, owner.PlanId.Value)).ShouldBe(320);
        await Json(await SaveAim(owner, "03:45:01", stamp));
        var after = await Plan(owner.Client, owner.PlanId.Value);
        after.GetProperty("weeks").ToString().ShouldBe(preview.GetProperty("plan").GetProperty("weeks").ToString());
        (await SaveAim(owner, "03:44:01", stamp, "03:45:00")).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        await Json(await SaveAim(owner, "04:00:01", null, "03:45:00"));
        (await Plan(owner.Client, owner.PlanId.Value)).GetProperty("weeks").ToString().ShouldBe(before.GetProperty("weeks").ToString());

        (await PreviewAim(owner, "07:30:00")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PreviewAim(owner, "03:45:01", "03:30:00")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var stranger = await SignedUp(factory);
        (await PreviewAim(owner, "03:45:01", client: stranger.Client)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PreviewAim(owner, "03:45:01", client: factory.CreateClient())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(3)]
    [InlineData(10)]
    public async Task A_planned_time_trial_counts_on_its_time_and_offers_matching_paces(int? effort)
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        owner = await Marathon(factory, owner);
        await Json(await SaveAim(owner, "03:40:01", null));
        await Trial(factory, owner);
        await Rate(owner, effort);
        var context = await Context(owner.Client);
        var trial = context.GetProperty("timeTrial");
        trial.GetProperty("distanceKm").GetDouble().ShouldBe(5);
        trial.GetProperty("elapsedSeconds").GetInt32().ShouldBeInRange(1379, 1381);
        trial.GetProperty("reach").GetString().ShouldBeOneOf("WithinReach", "Stretch");
        trial.GetProperty("fasterPacesHeld").GetBoolean().ShouldBeFalse();
        var request = context.GetProperty("paceReview");
        // The target already gave 8. The trial supports more, and one result is enough.
        request.GetProperty("paceShiftSeconds").GetInt32().ShouldBe(8);
        var preview = await Json(await owner.Client.PostAsJsonAsync(Url(Pilot + "/preview"), request));
        await Json(await Apply(owner.Client, preview));
        Tempo(await Plan(owner.Client, owner.PlanId!.Value)).ShouldBe(304);

        await Json(await Consent(owner.Client, true));
        (await AsAssistant(factory, owner, p => p.ReadContextAsync(true, default))).TimeTrial.ShouldBeNull();
    }

    [Fact]
    public async Task A_time_trial_run_ill_keeps_its_time_and_offers_no_faster_paces()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        owner = await Marathon(factory, owner);
        await Trial(factory, owner);
        await Rate(owner, 9, ill: true);
        var context = await Context(owner.Client);
        context.GetProperty("timeTrial").GetProperty("fasterPacesHeld").GetBoolean().ShouldBeTrue();
        (context.TryGetProperty("paceReview", out var review) && review.ValueKind == JsonValueKind.Object).ShouldBeFalse();
    }

    [Fact]
    public async Task A_trial_from_the_plan_that_was_replaced_still_counts()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        owner = await Marathon(factory, owner);
        await Trial(factory, owner);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            var old = await db.SavedPlans.SingleAsync(p => p.Id == owner.PlanId);
            var next = SavedPlan.CreatePrivate(owner.RunnerId, "Replacement", old.Inputs, old.Prescription! with { Sessions = [.. old.Prescription.Sessions.Skip(1)] });
            old.Archive();
            await db.SaveChangesAsync();
            factory.Time.Advance(TimeSpan.FromMinutes(1));
            db.SavedPlans.Add(next);
            await db.SaveChangesAsync();
        }
        (await Context(owner.Client)).GetProperty("timeTrial").GetProperty("distanceKm").GetDouble().ShouldBe(5);
    }

    private static async Task Trial(PilotFactory factory, Runner owner)
    {
        var now = factory.Time.GetUtcNow(); var date = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-1);
        ActivitySample[] samples = [.. Enumerable.Range(0, 631).Select(s => new ActivitySample(TimeSpan.FromSeconds(s), s * 1500d / 630)),
            .. Enumerable.Range(1, 1380).Select(s => new ActivitySample(TimeSpan.FromSeconds(630 + s), 1500 + s * 5000d / 1380))];
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        db.Activities.Add(Activity.Record(owner.RunnerId, new(date.ToDateTime(new(6, 0), DateTimeKind.Utc), ActivityKind.Run, samples, DeviceTotals.None), date, [],
            ActivityOrigin.Upload with { RecordedOnGarmin = true }));
        await db.SaveChangesAsync();
    }

    private static async Task Rate(Runner owner, int? effort, bool ill = false)
    {
        var day = Sessions(await Plan(owner.Client, owner.PlanId!.Value)).Select(s => s.GetProperty("date").GetString()!).Order().First();
        await Json(await owner.Client.PutAsJsonAsync(Url($"/api/v1/me/plans/{owner.PlanId}/check-ins/{day}/Tempo"), new { status = "Done", effort, pain = "None", ill }));
    }
}
