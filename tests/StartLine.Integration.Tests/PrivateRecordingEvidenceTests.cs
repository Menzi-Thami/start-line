using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Sync;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

public partial class PrivateCoachPilotTests
{
    private static Task<HttpResponseMessage> Classify(HttpClient client, Guid id, bool hard = true, int? effort = 9) =>
        client.PostAsJsonAsync(Url(Pilot + "/recording-feedback"), new { activityId = id, hardEffort = hard, effort });

    private static async Task<Activity> Recording(PilotFactory factory, Runner owner, int daysAgo = 1, bool race = false,
        bool upload = false, bool expired = false, bool mixed = false, bool garmin = false)
    {
        var now = factory.Time.GetUtcNow(); var date = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-daysAgo);
        ActivitySample[] samples = [.. Enumerable.Range(0, 1501).Select(s => new ActivitySample(TimeSpan.FromSeconds(s), s * 5000d / 1500))];
        var run = Activity.Record(owner.RunnerId, new(date.ToDateTime(new(6, 0), DateTimeKind.Utc), ActivityKind.Run, samples, DeviceTotals.None), date,
            mixed ? [new("Synthetic QA", SessionType.Intervals, "Synthetic intervals", 5, 290, 310, Shape: WorkShape.Reps)] : [],
            upload ? ActivityOrigin.Upload with { RecordedOnGarmin = garmin } : ActivityOrigin.Strava(Random.Shared.NextInt64(1, long.MaxValue), expired ? now.AddDays(-7) : now, false, race));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        if (!upload && !await db.ProviderConnections.AnyAsync(c => c.RunnerId == owner.RunnerId))
            db.ProviderConnections.Add(ProviderConnection.Connect(owner.RunnerId, SyncProvider.Strava, Random.Shared.NextInt64(1, long.MaxValue), "activity:read_all",
                new("synthetic-protected-access", "synthetic-protected-refresh", now.AddDays(1)), now));
        db.Activities.Add(run); await db.SaveChangesAsync(); return run;
    }

    [Fact]
    public async Task Owner_reads_declared_races_automatically_but_no_imported_data_reaches_assistant_context()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        var race = await Recording(factory, owner, race: true);
        var unknown = await Recording(factory, owner, daysAgo: 3);
        var before = await Plan(owner.Client, owner.PlanId!.Value);
        var context = await Context(owner.Client);
        context.GetProperty("importedTraining").GetProperty("stravaRuns").GetInt32().ShouldBe(2);
        context.GetProperty("outlook").GetProperty("evidenceCount").GetInt32().ShouldBe(1);
        context.GetProperty("outlook").GetProperty("projectionOnly").GetBoolean().ShouldBeTrue();
        context.GetProperty("benchmarks").GetArrayLength().ShouldBe(0);
        await Json(await Consent(owner.Client, true));
        var assistant = await AsAssistant(factory, owner, p => p.ReadContextAsync(true, default));
        assistant.ImportedTraining.ShouldBeNull();
        assistant.Outlook.EvidenceCount.ShouldBe(0);
        assistant.Outlook.CentralSeconds.ShouldBeNull();
        assistant.Uploads.ShouldBeEmpty();
        JsonSerializer.Serialize(assistant).ShouldNotContain(race.Id.ToString());
        JsonSerializer.Serialize(assistant).ShouldNotContain(unknown.Id.ToString());
        (await Plan(owner.Client, owner.PlanId.Value)).ToString().ShouldBe(before.ToString());
        await using var scope = factory.Services.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.SingleAsync(p => p.Id == owner.PlanId);
        saved.PilotBenchmarks.ShouldBeEmpty(); saved.PilotRevisions.ShouldBeEmpty(); saved.PilotRecordingFeedback.ShouldBeEmpty();
    }

    [Fact]
    public async Task Classification_failure_retry_reload_expiry_and_source_removal_preserve_only_own_judgement()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        var run = await Recording(factory, owner);
        (await Context(owner.Client)).GetProperty("outlook").GetProperty("evidenceCount").GetInt32().ShouldBe(0);
        factory.Failure.FailNextPlanUpdate = true;
        (await Classify(owner.Client, run.Id)).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        (await Context(owner.Client)).GetProperty("outlook").GetProperty("evidenceCount").GetInt32().ShouldBe(0);
        await Json(await Classify(owner.Client, run.Id));
        await Json(await Classify(owner.Client, run.Id)); // Retry is idempotent for the activity.
        var reload = await Context(factory.CreateClient().As(owner.Subject));
        reload.GetProperty("outlook").GetProperty("evidenceCount").GetInt32().ShouldBe(1);
        reload.GetProperty("benchmarks").GetArrayLength().ShouldBe(0);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.SingleAsync(p => p.Id == owner.PlanId);
            saved.PilotRecordingFeedback.ShouldBe([new PrivateRecordingFeedback(run.Id, true, 9)]);
            saved.PilotRevisions.ShouldBeEmpty();
        }
        var exported = await GetJson(owner.Client, "/api/v1/me/export");
        var plan = exported.GetProperty("plans").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == owner.PlanId);
        var judgement = plan.GetProperty("pilotRecordingFeedback")[0];
        judgement.EnumerateObject().Select(p => p.Name).Order().ShouldBe(["activityId", "effort", "hardEffort"]);
        factory.Time.Advance(TimeSpan.FromDays(7));
        var expired = await Context(owner.Client);
        expired.GetProperty("outlook").GetProperty("centralSeconds").ValueKind.ShouldBe(JsonValueKind.Null);
        expired.GetProperty("importedTraining").GetProperty("stravaRuns").GetInt32().ShouldBe(0);
        (await Classify(owner.Client, run.Id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await Json(await owner.Client.DeleteAsync(Url(Pilot + "/recording-feedback/" + run.Id)));
        await Json(await Benchmark(owner.Client, date: "2026-10-14"));
        await Recording(factory, owner, race: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            db.ProviderConnections.RemoveRange(await db.ProviderConnections.Where(c => c.RunnerId == owner.RunnerId).ToListAsync());
            await db.SaveChangesAsync();
        }
        var disconnected = await Context(owner.Client);
        disconnected.GetProperty("importedTraining").GetProperty("stravaStatus").GetString().ShouldBe("NotConnected");
        disconnected.GetProperty("importedTraining").GetProperty("stravaRuns").GetInt32().ShouldBe(0);
        disconnected.GetProperty("outlook").GetProperty("evidenceCount").GetInt32().ShouldBe(1); // Own manual result survives.
    }

    [Fact]
    public async Task Invalid_foreign_expired_and_mixed_recordings_cannot_be_promoted_and_gate_still_applies()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); var other = await SignedUp(factory); factory.Allow(owner.RunnerId);
        var run = await Recording(factory, owner);
        var foreign = await Recording(factory, other);
        var expired = await Recording(factory, owner, daysAgo: 2, expired: true);
        var mixed = await Recording(factory, owner, daysAgo: 3, mixed: true);
        (await Classify(owner.Client, foreign.Id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Classify(owner.Client, expired.Id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Classify(owner.Client, mixed.Id)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        foreach (var effort in new int?[] { null, 0, 7, 11 })
            (await Classify(owner.Client, run.Id, effort: effort)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await Json(await Classify(owner.Client, run.Id, false, null));
        (await Context(owner.Client)).GetProperty("outlook").GetProperty("evidenceCount").GetInt32().ShouldBe(0);
        await Json(await owner.Client.DeleteAsync(Url(Pilot + "/recording-feedback/" + run.Id)));
        (await Classify(other.Client, run.Id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Classify(factory.CreateClient(), run.Id)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        factory.Allow(other.RunnerId);
        (await Classify(owner.Client, run.Id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fitness_review_uses_uploads_only_and_rechecks_evidence_before_saving(bool garmin)
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Recording(factory, owner, race: true);
        var synced = await Context(owner.Client);
        (synced.TryGetProperty("paceReview", out var review) && review.ValueKind == JsonValueKind.Object).ShouldBeFalse();
        synced.GetProperty("paceReviewNote").GetString()!.ShouldContain("Your recent hard efforts");
        var run = await Recording(factory, owner, daysAgo: 2, upload: true, garmin: garmin);
        await Json(await Classify(owner.Client, run.Id));
        var request = (await Context(owner.Client)).GetProperty("paceReview");
        request.GetProperty("benchmarkId").GetGuid().ShouldBe(run.Id);
        var preview = await Json(await owner.Client.PostAsJsonAsync(Url(Pilot + "/preview"), request));
        await Json(await Classify(owner.Client, run.Id, false, null));
        (await Apply(owner.Client, preview)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Easy_or_cut_short_owner_feedback_overrules_old_benchmark_confirmation_on_fresh_reads()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        var run = await Recording(factory, owner, upload: true);
        await Json(await Classify(owner.Client, run.Id));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            db.SessionCheckIns.Add(SessionCheckIn.Create(owner.PlanId!.Value, run.LocalDate, SessionType.Easy,
                new(CheckInStatus.Done, 3, ActivityId: run.Id)));
            await db.SaveChangesAsync();
        }
        (await Context(owner.Client)).GetProperty("outlook").GetProperty("evidenceCount").GetInt32().ShouldBe(0);
        (await Classify(owner.Client, run.Id)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Plan(owner.Client, owner.PlanId!.Value)).GetProperty("isPrivate").GetBoolean().ShouldBeTrue();
    }
}
