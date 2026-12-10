using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Dynastream.Fit;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.PrivateCoachPilot;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Infrastructure.Persistence;
using StartLine.Infrastructure.PrivateCoachPilot;

namespace StartLine.Integration.Tests;

/// <summary>Private-coach sequences use only synthetic runners and the guarded disposable SQL database.</summary>
public class PrivateCoachPilotTests
{
    private const string Pilot = "/api/v1/me/private-coach-pilot";
    private const string Plans = "/api/v1/me/plans";
    private static string Url(string path) => "https://localhost" + path;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue(body);
        response.Headers.CacheControl?.NoStore.ShouldBeTrue();
        return JsonDocument.Parse(body).RootElement;
    }

    private sealed record Runner(HttpClient Client, Guid RunnerId, Guid? PlanId, string Subject);

    private static async Task<Runner> SignedUp(PilotFactory factory, bool privatePlan = true, string timeZone = "Etc/UTC", bool shortFirstQuality = false, bool laterQuality = false, bool progressEvidence = false)
    {
        var subject = Guid.NewGuid().ToString(); var client = factory.CreateClient().As(subject);
        var profile = await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new
        {
            displayName = "Synthetic coach QA",
            timeZone,
            units = "Kilometres",
            weeklyEmails = false,
            acceptPrivacyNotice = true,
        }));
        var runnerId = profile.GetProperty("id").GetGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            var runner = await db.Runners.SingleAsync(r => r.Id == runnerId);
            runner.SetPrivatePrescriptionsEnabled(true);
            await db.SaveChangesAsync();
        }
        if (!privatePlan) return new(client, runnerId, null, subject);
        var payload = PrivatePrescriptionTests.Payload();
        var quality = payload["prescription"]!["sessions"]!.AsArray().Single(s => s!["date"]!.GetValue<string>() == "2026-10-15" && s["type"]!.GetValue<string>() == "Easy")!;
        quality["type"] = "Tempo"; quality["targetRpe"] = 7; quality["zone"] = "Tempo";
        quality["steps"]![0]!["zone"] = "Tempo";
        if (shortFirstQuality) quality["steps"]![0]!["distanceKm"] = 3;
        if (laterQuality)
        {
            var later = payload["prescription"]!["sessions"]!.AsArray().Single(s => s!["date"]!.GetValue<string>() == "2026-10-20" && s["type"]!.GetValue<string>() == "Easy")!;
            later["type"] = "Tempo"; later["targetRpe"] = 7; later["zone"] = "Tempo";
            later["steps"]![0]!["zone"] = "Tempo"; later["steps"]![0]!["distanceKm"] = 7;
        }
        if (progressEvidence)
            foreach (var date in new[] { "2026-10-08", "2026-10-11", "2026-10-15", "2026-10-18", "2026-10-20" })
            {
                var session = payload["prescription"]!["sessions"]!.AsArray().Single(s => s!["date"]!.GetValue<string>() == date && s["type"]!.GetValue<string>() != "Strength")!;
                session["type"] = "Tempo"; session["targetRpe"] = 7; session["zone"] = "Tempo";
                session["steps"]![0]!["zone"] = "Tempo";
                session["steps"]![0]!["fastestSecondsPerKm"] = 315; session["steps"]![0]!["slowestSecondsPerKm"] = 325;
            }
        var preview = await Json(await client.PostAsJsonAsync(Url("/api/v1/me/private-prescriptions/preview"), payload));
        var active = await Json(await client.PostAsJsonAsync(Url($"/api/v1/me/private-prescriptions/{preview.GetProperty("importId").GetGuid()}/activate"),
            new { token = preview.GetProperty("token").GetString(), consentToReplace = true }));
        return new(client, runnerId, active.GetProperty("planId").GetGuid(), subject);
    }

    private static Task<HttpResponseMessage> Consent(HttpClient client, bool assistantAccess, bool autoEase = false, bool assistantApply = false, bool autoProgress = false) =>
        client.PutAsJsonAsync(Url(Pilot + "/consent"), new { assistantAccess, autoEase, assistantApply, autoProgress });

    private static Task<HttpResponseMessage> Benchmark(HttpClient client, string date = "2026-10-07", int elapsedSeconds = 1500, int effort = 9, double distanceKm = 5) =>
        client.PostAsJsonAsync(Url(Pilot + "/benchmarks"), new { date, distanceKm, elapsedSeconds, effort, kind = "Benchmark" });

    private static Task<JsonElement> Context(HttpClient client) => GetJson(client, Pilot);
    private static async Task<JsonElement> GetJson(HttpClient client, string path) => await Json(await client.GetAsync(Url(path)));
    private static async Task<JsonElement> Plan(HttpClient client, Guid id) => (await GetJson(client, $"{Plans}/{id}")).GetProperty("plan");

    private static IEnumerable<JsonElement> Sessions(JsonElement plan) => plan.GetProperty("weeks").EnumerateArray().SelectMany(w => w.GetProperty("sessions").EnumerateArray());
    private static JsonElement On(JsonElement plan, string date, string? type = null) => Sessions(plan).Single(s => s.GetProperty("date").GetString() == date
        && (type is null ? s.GetProperty("type").GetString() != "Strength" : s.GetProperty("type").GetString() == type));

    private static Task<HttpResponseMessage> Preview(HttpClient client, string kind = "EaseWeek", string? weekStart = null, Guid? sessionId = null,
        int? paceShiftSeconds = null, Guid? benchmarkId = null) => client.PostAsJsonAsync(Url(Pilot + "/preview"), new
        {
            kind,
            reason = "Synthetic fatigue review",
            weekStart,
            sessionId,
            paceShiftSeconds,
            benchmarkId,
        });
    private static Task<HttpResponseMessage> Apply(HttpClient client, JsonElement preview) => client.PostAsJsonAsync(Url(Pilot + "/apply"), new { token = preview.GetProperty("token").GetString() });

    [Fact]
    public async Task Gate_off_other_owner_anonymous_and_missing_private_plan_are_denied()
    {
        await using var factory = new PilotFactory();
        var owner = await SignedUp(factory); var other = await SignedUp(factory);
        (await owner.Client.GetAsync(Url(Pilot))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        factory.Allow(owner.RunnerId);
        (await Context(owner.Client)).GetProperty("planId").GetGuid().ShouldBe(owner.PlanId!.Value);
        (await other.Client.GetAsync(Url(Pilot))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Preview(other.Client)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await factory.CreateClient().GetAsync(Url(Pilot))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Preview(factory.CreateClient())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var withoutPlan = await SignedUp(factory, privatePlan: false);
        factory.Allow(withoutPlan.RunnerId);
        (await withoutPlan.Client.GetAsync(Url(Pilot))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await Json(await withoutPlan.Client.PostAsJsonAsync(Url(Plans), new { plan = PrivatePrescriptionTests.Payload()["baseline"] }));
        (await withoutPlan.Client.GetAsync(Url(Pilot))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Consent_is_default_off_explicit_separate_and_revocable_without_deleting_the_plan()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        var context = await Context(owner.Client);
        context.GetProperty("consent").GetProperty("assistantAccess").GetBoolean().ShouldBeFalse();
        context.GetProperty("consent").GetProperty("autoEase").GetBoolean().ShouldBeFalse();
        await Json(await Consent(owner.Client, false, true));
        context = await Context(owner.Client);
        context.GetProperty("consent").GetProperty("assistantAccess").GetBoolean().ShouldBeFalse();
        context.GetProperty("consent").GetProperty("autoEase").GetBoolean().ShouldBeTrue();
        await Json(await Consent(owner.Client, true, true));
        context = await Context(owner.Client);
        context.GetProperty("consent").GetProperty("assistantAccess").GetBoolean().ShouldBeTrue();
        context.GetProperty("consent").GetProperty("autoEase").GetBoolean().ShouldBeTrue();
        await Json(await Consent(owner.Client, false));
        context = await Context(owner.Client);
        context.GetProperty("consent").GetProperty("assistantAccess").GetBoolean().ShouldBeFalse();
        context.GetProperty("consent").GetProperty("autoEase").GetBoolean().ShouldBeFalse();
        (await Plan(owner.Client, owner.PlanId!.Value)).GetProperty("isPrivate").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Only_explicit_recent_hard_elapsed_results_supply_a_forecast_and_deletion_removes_it()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        var initial = await Context(owner.Client);
        initial.GetProperty("outlook").GetProperty("status").GetString().ShouldBe("InsufficientEvidence");
        initial.GetProperty("outlook").GetProperty("centralSeconds").ValueKind.ShouldBe(JsonValueKind.Null);
        (await Benchmark(owner.Client, date: "2026-10-09")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Benchmark(owner.Client, date: "2024-10-07")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Benchmark(owner.Client, effort: 6)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Benchmark(owner.Client, elapsedSeconds: 0)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Benchmark(owner.Client, elapsedSeconds: 59)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Benchmark(owner.Client, distanceKm: -1)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var missingElapsed = await owner.Client.PostAsJsonAsync(Url(Pilot + "/benchmarks"), new { date = "2026-10-07", distanceKm = 5, movingSeconds = 1500, effort = 9, kind = "Benchmark" });
        missingElapsed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await Json(await Benchmark(owner.Client, date: "2026-08-01"));
        await Json(await Benchmark(owner.Client, effort: 7));
        (await Context(owner.Client)).GetProperty("outlook").GetProperty("centralSeconds").ValueKind.ShouldBe(JsonValueKind.Null);
        await Json(await Benchmark(owner.Client));
        var context = await Context(owner.Client); var outlook = context.GetProperty("outlook");
        outlook.GetProperty("status").GetString().ShouldBe("Estimate");
        outlook.GetProperty("evidenceCount").GetInt32().ShouldBe(1);
        outlook.GetProperty("centralSeconds").GetInt32().ShouldNotBe(outlook.GetProperty("goalSeconds").GetInt32());
        var benchmark = context.GetProperty("benchmarks").EnumerateArray().Single(b => b.GetProperty("date").GetString() == "2026-10-07" && b.GetProperty("effort").GetInt32() == 9);
        benchmark.GetProperty("elapsedSeconds").GetInt32().ShouldBe(1500);
        await Json(await owner.Client.DeleteAsync(Url($"{Pilot}/benchmarks/{benchmark.GetProperty("id").GetGuid()}")));
        (await Context(owner.Client)).GetProperty("outlook").GetProperty("centralSeconds").ValueKind.ShouldBe(JsonValueKind.Null);
    }


    [Fact]
    public async Task Preview_apply_retry_reload_calendar_and_export_keep_the_same_plan_and_completed_history()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Json(await owner.Client.PutAsJsonAsync(Url($"{Plans}/{owner.PlanId}/check-ins/2026-10-08/Easy"), new { status = "Done", effort = 4 }));
        var original = await Plan(owner.Client, owner.PlanId!.Value);
        var preview = await Json(await Preview(owner.Client));
        (await Plan(owner.Client, owner.PlanId.Value)).GetRawText().ShouldBe(original.GetRawText());
        On(preview.GetProperty("proposed"), "2026-10-11").GetProperty("distanceKm").GetDouble().ShouldBeLessThan(6);
        var result = await Json(await Apply(owner.Client, preview));
        result.GetProperty("applied").GetBoolean().ShouldBeTrue();
        result.GetProperty("context").GetProperty("planId").GetGuid().ShouldBe(owner.PlanId.Value);
        var revision = result.GetProperty("revisionId").GetGuid();
        var retry = await Json(await Apply(owner.Client, preview));
        retry.GetProperty("revisionId").GetGuid().ShouldBe(revision);
        retry.GetProperty("context").GetProperty("revisions").GetArrayLength().ShouldBe(1);
        var reopened = await Plan(owner.Client, owner.PlanId.Value);
        reopened.GetRawText().ShouldBe(result.GetProperty("context").GetProperty("plan").GetRawText());
        Sessions(reopened).Select(s => s.GetProperty("prescriptionId").GetGuid()).ShouldBe(Sessions(original).Select(s => s.GetProperty("prescriptionId").GetGuid()));
        On(reopened, "2026-10-08", "Easy").GetRawText().ShouldBe(On(original, "2026-10-08", "Easy").GetRawText());
        foreach (var gym in Sessions(original).Where(s => s.GetProperty("type").GetString() == "Strength"))
            Sessions(reopened).Single(s => s.GetProperty("prescriptionId").GetGuid() == gym.GetProperty("prescriptionId").GetGuid()).GetRawText().ShouldBe(gym.GetRawText());
        (await GetJson(owner.Client, $"{Plans}/{owner.PlanId}/check-ins")).GetArrayLength().ShouldBe(1);
        var calendar = await owner.Client.GetStringAsync(Url($"/api/v1/me/private-prescriptions/plans/{owner.PlanId}/calendar.ics"));
        calendar.ShouldContain("5.1 km");
        var fit = await owner.Client.GetAsync(Url($"{Plans}/{owner.PlanId}/sessions/2026-10-11/LongRun/workout.fit"));
        fit.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var stream = new MemoryStream(await fit.Content.ReadAsByteArrayAsync());
        var decoder = new Decode(); decoder.CheckIntegrity(stream).ShouldBeTrue(); stream.Position = 0;
        var broadcaster = new MesgBroadcaster(); var stages = new List<WorkoutStepMesg>();
        broadcaster.WorkoutStepMesgEvent += (_, e) => stages.Add((WorkoutStepMesg)e.mesg);
        decoder.MesgEvent += broadcaster.OnMesg; decoder.MesgDefinitionEvent += broadcaster.OnMesgDefinition;
        decoder.Read(stream).ShouldBeTrue(); stages.Single().GetDurationDistance().ShouldBe(5100f);
        var export = (await GetJson(owner.Client, "/api/v1/me/export")).GetRawText();
        export.ShouldContain("pilotRevisions"); export.ShouldNotContain(preview.GetProperty("token").GetString()!);
        (await Json(await owner.Client.GetAsync(Url(Plans)))).GetArrayLength().ShouldBe(1);
    }


    [Fact]
    public async Task Storage_failure_leaves_the_plan_and_audit_unchanged_and_the_same_preview_can_retry()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        var original = await Plan(owner.Client, owner.PlanId!.Value);
        var preview = await Json(await Preview(owner.Client));
        factory.Failure.FailNextPlanUpdate = true;
        (await Apply(owner.Client, preview)).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        (await Plan(owner.Client, owner.PlanId.Value)).GetRawText().ShouldBe(original.GetRawText());
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(0);
        var retry = await Json(await Apply(owner.Client, preview));
        retry.GetProperty("applied").GetBoolean().ShouldBeTrue();
        retry.GetProperty("context").GetProperty("revisions").GetArrayLength().ShouldBe(1);
        retry.GetProperty("context").GetProperty("planId").GetGuid().ShouldBe(owner.PlanId.Value);
    }

    [Fact]
    public async Task Expired_tampered_stale_and_new_local_day_proofs_cannot_write()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory, timeZone: "Africa/Johannesburg"); factory.Allow(owner.RunnerId);
        var original = await Plan(owner.Client, owner.PlanId!.Value);
        var stale = await Json(await Preview(owner.Client));
        await Json(await Benchmark(owner.Client));
        (await Apply(owner.Client, stale)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await owner.Client.PostAsJsonAsync(Url(Pilot + "/apply"), new { token = "tampered-proof" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var expires = await Json(await Preview(owner.Client)); factory.Time.Advance(TimeSpan.FromMinutes(16));
        (await Apply(owner.Client, expires)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 8, 21, 55, 0, TimeSpan.Zero));
        var midnight = await Json(await Preview(owner.Client)); factory.Time.Advance(TimeSpan.FromMinutes(6));
        (await Apply(owner.Client, midnight)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Plan(owner.Client, owner.PlanId.Value)).GetRawText().ShouldBe(original.GetRawText());
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task A_proof_cannot_be_used_by_another_owner_and_revocation_invalidates_outstanding_proposals()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); var other = await SignedUp(factory);
        factory.Allow(owner.RunnerId); await Json(await Consent(owner.Client, true, true));
        var preview = await Json(await Preview(owner.Client));
        factory.Allow(other.RunnerId);
        (await Apply(other.Client, preview)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        factory.Allow(owner.RunnerId); await Json(await Consent(owner.Client, false));
        (await Apply(owner.Client, preview)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Undo_is_explicit_audited_idempotent_and_blocked_after_the_session_is_logged()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        var original = await Plan(owner.Client, owner.PlanId!.Value);
        var eased = await Json(await Apply(owner.Client, await Json(await Preview(owner.Client))));
        var id = eased.GetProperty("revisionId").GetGuid();
        var undo = await Json(await owner.Client.PostAsJsonAsync(Url(Pilot + "/undo"), new { revisionId = id }));
        undo.GetProperty("applied").GetBoolean().ShouldBeTrue();
        (await Plan(owner.Client, owner.PlanId.Value)).GetRawText().ShouldBe(original.GetRawText());
        var retry = await Json(await owner.Client.PostAsJsonAsync(Url(Pilot + "/undo"), new { revisionId = id }));
        retry.GetProperty("revisionId").GetGuid().ShouldBe(undo.GetProperty("revisionId").GetGuid());
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(2);
        var next = await Json(await Apply(owner.Client, await Json(await Preview(owner.Client))));
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 11, 10, 0, 0, TimeSpan.Zero));
        await Json(await owner.Client.PutAsJsonAsync(Url($"{Plans}/{owner.PlanId}/check-ins/2026-10-11/LongRun"), new { status = "Done", effort = 4 }));
        (await owner.Client.PostAsJsonAsync(Url(Pilot + "/undo"), new { revisionId = next.GetProperty("revisionId").GetGuid() })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Quality_easing_keeps_identity_and_taper_stays_fixed()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        var original = await Plan(owner.Client, owner.PlanId!.Value);
        var quality = On(original, "2026-10-15", "Tempo");
        var preview = await Json(await Preview(owner.Client, "EaseSession", sessionId: quality.GetProperty("prescriptionId").GetGuid()));
        var result = await Json(await Apply(owner.Client, preview));
        var eased = On(result.GetProperty("context").GetProperty("plan"), "2026-10-15", "Easy");
        eased.GetProperty("prescriptionId").GetGuid().ShouldBe(quality.GetProperty("prescriptionId").GetGuid());
        eased.GetProperty("distanceKm").GetDouble().ShouldBeGreaterThanOrEqualTo(quality.GetProperty("distanceKm").GetDouble() * .85 - .001);
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 24, 9, 0, 0, TimeSpan.Zero));
        (await Preview(owner.Client)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var after = await Plan(owner.Client, owner.PlanId.Value);
        foreach (var session in Sessions(original).Where(s => string.CompareOrdinal(s.GetProperty("date").GetString(), "2026-10-24") >= 0))
            Sessions(after).Single(s => s.GetProperty("prescriptionId").GetGuid() == session.GetProperty("prescriptionId").GetGuid()).GetRawText().ShouldBe(session.GetRawText());
    }

    [Fact]
    public async Task Assistant_proposals_always_need_owner_apply_even_with_weekly_auto_ease_consent()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Should.ThrowAsync<ForbiddenException>(() => AsAssistant(factory, owner, p => p.ReadContextAsync(true, default)));
        await Json(await Consent(owner.Client, true));
        var preview = await AsAssistant(factory, owner, p => p.PreviewAsync(new(PilotChangeKind.EaseWeek, "Synthetic assistant easing"), true, default));
        var blocked = await AsAssistant(factory, owner, p => p.ApplyAsync(new(preview.Token), true, default));
        blocked.Applied.ShouldBeFalse(); blocked.ReviewRequired.ShouldBeTrue();
        await Json(await Consent(owner.Client, true, true));
        preview = await AsAssistant(factory, owner, p => p.PreviewAsync(new(PilotChangeKind.EaseWeek, "Synthetic assistant easing"), true, default));
        var proposed = await AsAssistant(factory, owner, p => p.ApplyAsync(new(preview.Token), true, default));
        proposed.Applied.ShouldBeFalse(); proposed.ReviewRequired.ShouldBeTrue();
        var applied = await Json(await owner.Client.PostAsJsonAsync(Url(Pilot + "/apply"), new { token = preview.Token }));
        applied.GetProperty("applied").GetBoolean().ShouldBeTrue();
        await Json(await Benchmark(owner.Client));
        var benchmark = (await Context(owner.Client)).GetProperty("benchmarks")[0].GetProperty("id").GetGuid();
        var calibration = await AsAssistant(factory, owner, p => p.PreviewAsync(new(PilotChangeKind.CalibratePaces, "Synthetic pace evidence", PaceShiftSeconds: 8, BenchmarkId: benchmark), true, default));
        (await AsAssistant(factory, owner, p => p.ApplyAsync(new(calibration.Token), true, default))).ReviewRequired.ShouldBeTrue();
        var approved = await Json(await owner.Client.PostAsJsonAsync(Url(Pilot + "/apply"), new { token = calibration.Token }));
        approved.GetProperty("applied").GetBoolean().ShouldBeTrue();
        var context = await Context(owner.Client);
        context.GetProperty("revisions").GetArrayLength().ShouldBe(2);
        (await Preview(owner.Client, "CalibratePaces", paceShiftSeconds: 1, benchmarkId: benchmark)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Separately_consented_assistant_applies_one_exact_easing_in_place_and_retries_are_idempotent()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Json(await Consent(owner.Client, true, assistantApply: true));
        await Json(await Benchmark(owner.Client));
        var original = await Plan(owner.Client, owner.PlanId!.Value);
        var preview = await AsAssistant(factory, owner, p => p.PreviewAsync(new(PilotChangeKind.EaseWeek, "Synthetic recorded fatigue"), true, default));
        preview.ReviewRequired.ShouldBeFalse();
        var applied = await AsAssistant(factory, owner, p => p.ApplyAsync(new(preview.Token), true, default));
        applied.Applied.ShouldBeTrue(); applied.ReviewRequired.ShouldBeFalse();
        var retried = await AsAssistant(factory, owner, p => p.ApplyAsync(new(preview.Token), true, default));
        retried.RevisionId.ShouldBe(applied.RevisionId);
        var context = await Context(owner.Client);
        context.GetProperty("planId").GetGuid().ShouldBe(owner.PlanId.Value);
        context.GetProperty("benchmarks").GetArrayLength().ShouldBe(1);
        var history = context.GetProperty("revisions").EnumerateArray().Single();
        history.GetProperty("automatic").GetBoolean().ShouldBeTrue();
        history.GetProperty("assistant").GetBoolean().ShouldBeTrue();
        On(context.GetProperty("plan"), "2026-10-08").GetRawText().ShouldBe(On(original, "2026-10-08").GetRawText());
        On(context.GetProperty("plan"), "2026-11-07", "Race").GetRawText().ShouldBe(On(original, "2026-11-07", "Race").GetRawText());

        var second = await AsAssistant(factory, owner, p => p.PreviewAsync(new(PilotChangeKind.EaseWeek, "Another synthetic request", WeekStart: new(2026, 10, 12)), true, default));
        second.ReviewRequired.ShouldBeTrue();
        var held = await AsAssistant(factory, owner, p => p.ApplyAsync(new(second.Token), true, default));
        held.Applied.ShouldBeFalse(); held.ReviewRequired.ShouldBeTrue();
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task Assistant_write_permission_is_independent_revocable_and_never_approves_calibration()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        (await Consent(owner.Client, false, assistantApply: true)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await Json(await Consent(owner.Client, true, assistantApply: true));
        var preview = await AsAssistant(factory, owner, p => p.PreviewAsync(new(PilotChangeKind.EaseWeek, "Synthetic assistant request"), true, default));
        await Json(await Consent(owner.Client, true));
        await Should.ThrowAsync<ConflictException>(() => AsAssistant(factory, owner, p => p.ApplyAsync(new(preview.Token), true, default)));
        await Json(await Consent(owner.Client, true, assistantApply: true));
        await Json(await Benchmark(owner.Client));
        var id = (await Context(owner.Client)).GetProperty("benchmarks")[0].GetProperty("id").GetGuid();
        var pace = await AsAssistant(factory, owner, p => p.PreviewAsync(new(PilotChangeKind.CalibratePaces,
            "Synthetic timed evidence", PaceShiftSeconds: 8, BenchmarkId: id), true, default));
        pace.ReviewRequired.ShouldBeTrue();
        var held = await AsAssistant(factory, owner, p => p.ApplyAsync(new(pace.Token), true, default));
        held.Applied.ShouldBeFalse(); held.ReviewRequired.ShouldBeTrue();
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Assistant_travel_updates_the_same_plan_without_Garmin_or_import_and_preserves_history()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Json(await Consent(owner.Client, true));
        var travel = new PrivateCoachPilotAvailabilityRequest(new(2026, 10, 9), new(2026, 10, 12), "Synthetic owner-stated travel");
        await Should.ThrowAsync<ForbiddenException>(() => AsAssistant(factory, owner, p => p.ApplyAvailabilityAsync(travel, default)));
        await Json(await Consent(owner.Client, true, assistantApply: true));
        await Json(await Benchmark(owner.Client));
        await Json(await owner.Client.PutAsJsonAsync(Url($"{Plans}/{owner.PlanId}/check-ins/2026-10-08/Easy"), new { status = "Done", effort = 4 }));
        var original = await Plan(owner.Client, owner.PlanId!.Value);
        var applied = await AsAssistant(factory, owner, p => p.ApplyAvailabilityAsync(travel, default));
        applied.Applied.ShouldBeTrue(); applied.Dates.ShouldBe([new DateOnly(2026, 10, 11)]);
        var after = await Plan(owner.Client, owner.PlanId.Value);
        Sessions(after).ShouldNotContain(s => s.GetProperty("date").GetString() == "2026-10-11" && s.GetProperty("type").GetString() != "Strength");
        On(after, "2026-10-08").GetRawText().ShouldBe(On(original, "2026-10-08").GetRawText());
        On(after, "2026-10-15").GetRawText().ShouldBe(On(original, "2026-10-15").GetRawText());
        foreach (var gym in Sessions(original).Where(s => s.GetProperty("type").GetString() == "Strength"))
            Sessions(after).Single(s => s.GetProperty("prescriptionId").GetGuid() == gym.GetProperty("prescriptionId").GetGuid()).GetRawText().ShouldBe(gym.GetRawText());
        var context = await Context(owner.Client);
        context.GetProperty("planId").GetGuid().ShouldBe(owner.PlanId.Value);
        context.GetProperty("benchmarks").GetArrayLength().ShouldBe(1);
        (await GetJson(owner.Client, $"{Plans}/{owner.PlanId}/check-ins")).GetArrayLength().ShouldBe(1);
        after.GetProperty("adjustments")[0].GetProperty("reason").GetString().ShouldBe(travel.Reason);
        after.GetProperty("adjustments")[0].GetProperty("assistant").GetBoolean().ShouldBeTrue();
        (await AsAssistant(factory, owner, p => p.ApplyAvailabilityAsync(travel, default))).Applied.ShouldBeFalse();
        (await Plan(owner.Client, owner.PlanId.Value)).GetProperty("adjustments").GetArrayLength().ShouldBe(1);
        var calendar = await owner.Client.GetStringAsync(Url($"/api/v1/me/private-prescriptions/plans/{owner.PlanId}/calendar.ics"));
        calendar.ShouldNotContain("DTSTART;VALUE=DATE:20261011");
        (await GetJson(owner.Client, "/api/v1/me/export")).GetRawText().ShouldContain(travel.Reason);
        await Json(await owner.Client.PostAsJsonAsync(Url($"{Plans}/{owner.PlanId}/adjustments/restore"), new { dates = new[] { "2026-10-11" } }));
        On(await Plan(owner.Client, owner.PlanId.Value), "2026-10-11").GetRawText().ShouldBe(On(original, "2026-10-11").GetRawText());
        (await Context(owner.Client)).GetProperty("benchmarks").GetArrayLength().ShouldBe(1);
    }

    [Theory]
    [InlineData("2026-10-08", "2026-10-11")]
    [InlineData("2026-10-07", "2026-10-11")]
    [InlineData("2026-10-12", "2026-10-09")]
    [InlineData("2026-10-09", "2026-10-23")]
    public async Task Assistant_availability_rejects_today_past_reversed_or_out_of_horizon_dates(string from, string until)
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Json(await Consent(owner.Client, true, assistantApply: true));
        var original = await Plan(owner.Client, owner.PlanId!.Value);
        await Should.ThrowAsync<StartLine.Domain.Common.DomainException>(() => AsAssistant(factory, owner,
            p => p.ApplyAvailabilityAsync(new(DateOnly.ParseExact(from, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                DateOnly.ParseExact(until, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), "Synthetic travel"), default)));
        (await Plan(owner.Client, owner.PlanId.Value)).GetRawText().ShouldBe(original.GetRawText());
    }

    [Fact]
    public async Task Calibration_requires_owned_hard_recent_evidence_and_cannot_change_race_pace()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        var original = await Plan(owner.Client, owner.PlanId!.Value);
        (await Preview(owner.Client, "CalibratePaces", paceShiftSeconds: 8, benchmarkId: Guid.NewGuid())).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await Json(await Benchmark(owner.Client, effort: 7));
        var easy = (await Context(owner.Client)).GetProperty("benchmarks")[0].GetProperty("id").GetGuid();
        (await Preview(owner.Client, "CalibratePaces", paceShiftSeconds: 8, benchmarkId: easy)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await Json(await Benchmark(owner.Client, date: "2026-08-01"));
        var stale = (await Context(owner.Client)).GetProperty("benchmarks").EnumerateArray().Single(b => b.GetProperty("date").GetString() == "2026-08-01").GetProperty("id").GetGuid();
        (await Preview(owner.Client, "CalibratePaces", paceShiftSeconds: 8, benchmarkId: stale)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await Json(await Benchmark(owner.Client));
        var hard = (await Context(owner.Client)).GetProperty("benchmarks").EnumerateArray().Single(b => b.GetProperty("effort").GetInt32() == 9 && b.GetProperty("date").GetString() == "2026-10-07").GetProperty("id").GetGuid();
        (await Preview(owner.Client, "CalibratePaces", paceShiftSeconds: -8, benchmarkId: hard)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await Json(await Apply(owner.Client, await Json(await Preview(owner.Client, "CalibratePaces", paceShiftSeconds: 8, benchmarkId: hard))));
        var after = await Plan(owner.Client, owner.PlanId.Value);
        On(after, "2026-11-07", "Race").GetRawText().ShouldBe(On(original, "2026-11-07", "Race").GetRawText());
        On(after, "2026-10-08", "Easy").GetRawText().ShouldBe(On(original, "2026-10-08", "Easy").GetRawText());
    }

    [Fact]
    public async Task Editing_existing_feedback_invalidates_an_assistant_preview_even_when_the_date_stays_protected()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Json(await Consent(owner.Client, true, assistantApply: true));
        var path = Url($"{Plans}/{owner.PlanId}/check-ins/2026-10-08/Easy");
        await Json(await owner.Client.PutAsJsonAsync(path, new { status = "Done", effort = 4 }));
        var preview = await AsAssistant(factory, owner, p => p.PreviewAsync(new(PilotChangeKind.EaseWeek, "Synthetic fatigue"), true, default));
        await Json(await owner.Client.PutAsJsonAsync(path, new { status = "Done", effort = 5 }));
        await Should.ThrowAsync<ConflictException>(() => AsAssistant(factory, owner, p => p.ApplyAsync(new(preview.Token), true, default)));
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Automatic_review_works_without_Garmin_from_two_fresh_feedback_days_once_per_week()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        factory.Services.GetRequiredService<StartLine.Application.Features.PersonalCoach.IPersonalCoachSettings>().Enabled.ShouldBeFalse();
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 8));
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 11), SessionType.LongRun);
        (await AutoReview(factory)).ShouldBeFalse();
        await Json(await Consent(owner.Client, false, true));
        (await AutoReview(factory)).ShouldBeTrue();
        (await AutoReview(factory)).ShouldBeFalse();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.SingleAsync(p => p.Id == owner.PlanId);
            saved.PilotRevisions.Count.ShouldBe(1); saved.PilotRevisions[0].Automatic.ShouldBeTrue();
            saved.PilotRevisions[0].EvidenceIds.Count.ShouldBe(2);
            saved.Prescription!.Sessions.Single(s => s.Date == new DateOnly(2026, 10, 15) && s.Type != SessionType.Strength).Type.ShouldBe(SessionType.Easy);
        }
        factory.Time.Advance(TimeSpan.FromDays(5));
        (await AutoReview(factory)).ShouldBeFalse();
    }

    private static async Task<JsonElement> QualityFeedback(Runner owner, string date, bool? met, int? effort = 5) =>
        await Json(await owner.Client.PutAsJsonAsync(Url($"{Plans}/{owner.PlanId}/check-ins/{date}/Tempo"),
            new { status = "Done", effort, targetsMet = met }));

    [Fact]
    public async Task Comfortable_target_success_progresses_then_later_missed_targets_reduce_intensity_on_the_same_plan_without_Garmin()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory, progressEvidence: true); factory.Allow(owner.RunnerId);
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await Json(await Consent(owner.Client, false, true, autoProgress: true));
        (await QualityFeedback(owner, "2026-10-08", true)).GetProperty("targetsMet").GetBoolean().ShouldBeTrue();
        await QualityFeedback(owner, "2026-10-11", true);
        var original = await Plan(owner.Client, owner.PlanId!.Value);
        var assessment = (await Context(owner.Client)).GetProperty("assessment");
        assessment.GetProperty("verdict").GetString().ShouldBe("Progress");
        assessment.GetProperty("automaticAllowed").GetBoolean().ShouldBeTrue();
        (await AutoReview(factory)).ShouldBeTrue();
        (await AutoReview(factory)).ShouldBeFalse();
        var progressed = await Plan(owner.Client, owner.PlanId.Value);
        On(progressed, "2026-10-15").GetProperty("steps")[0].GetProperty("fastestSecondsPerKm").GetDouble().ShouldBe(312);
        On(progressed, "2026-10-08").GetRawText().ShouldBe(On(original, "2026-10-08").GetRawText());
        progressed.GetProperty("paces").GetRawText().ShouldBe(original.GetProperty("paces").GetRawText());
        var context = await Context(owner.Client); context.GetProperty("planId").GetGuid().ShouldBe(owner.PlanId.Value);
        context.GetProperty("revisions")[0].GetProperty("kind").GetString().ShouldBe("ProgressSession");
        context.GetProperty("assessment").GetProperty("verdict").GetString().ShouldBe("Hold");
        var calendar = await owner.Client.GetStringAsync(Url($"/api/v1/me/private-prescriptions/plans/{owner.PlanId}/calendar.ics"));
        calendar.ShouldContain("5:12");
        var fit = await owner.Client.GetAsync(Url($"{Plans}/{owner.PlanId}/sessions/2026-10-15/Tempo/workout.fit"));
        fit.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var stream = new MemoryStream(await fit.Content.ReadAsByteArrayAsync()))
        {
            var decoder = new Decode(); decoder.CheckIntegrity(stream).ShouldBeTrue(); stream.Position = 0;
            var broadcaster = new MesgBroadcaster(); var stages = new List<WorkoutStepMesg>();
            broadcaster.WorkoutStepMesgEvent += (_, e) => stages.Add((WorkoutStepMesg)e.mesg);
            decoder.MesgEvent += broadcaster.OnMesg; decoder.MesgDefinitionEvent += broadcaster.OnMesgDefinition;
            decoder.Read(stream).ShouldBeTrue();
            stages[0].GetCustomTargetSpeedHigh()!.Value.ShouldBe(1000f / 312, .001f);
        }
        var export = await GetJson(owner.Client, "/api/v1/me/export");
        export.GetProperty("checkIns").EnumerateArray().All(c => c.GetProperty("checkIn").GetProperty("targetsMet").GetBoolean()).ShouldBeTrue();

        factory.Time.Advance(TimeSpan.FromDays(5));
        (await AutoReview(factory)).ShouldBeFalse(); // Consumed successes cannot ratchet the next workout again.
        await QualityFeedback(owner, "2026-10-15", false, 7);
        await QualityFeedback(owner, "2026-10-18", false, 7);
        (await Context(owner.Client)).GetProperty("assessment").GetProperty("verdict").GetString().ShouldBe("Ease");
        (await AutoReview(factory)).ShouldBeTrue();
        var eased = await Plan(owner.Client, owner.PlanId.Value);
        On(eased, "2026-10-20").GetProperty("type").GetString().ShouldBe("Tempo");
        On(eased, "2026-10-20").GetProperty("steps")[0].GetProperty("fastestSecondsPerKm").GetDouble().ShouldBe(318);
        eased.GetProperty("paces").GetRawText().ShouldBe(original.GetProperty("paces").GetRawText());
        (await Context(owner.Client)).GetProperty("revisions")[0].GetProperty("kind").GetString().ShouldBe("EaseIntensity");
    }

    [Fact]
    public async Task Assistant_progression_needs_separate_permission_and_fresh_target_confirmation_then_retries_and_undo_keep_the_plan_identity()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory, progressEvidence: true); factory.Allow(owner.RunnerId);
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await Json(await Consent(owner.Client, true, true, assistantApply: true));
        await QualityFeedback(owner, "2026-10-08", true); await QualityFeedback(owner, "2026-10-11", true);
        var original = await Plan(owner.Client, owner.PlanId!.Value);
        var sessionId = On(original, "2026-10-15").GetProperty("prescriptionId").GetGuid();
        var request = new PrivateCoachPilotPreviewRequest(PilotChangeKind.ProgressSession, "Synthetic comfortable workout pattern", sessionId);
        var preview = await AsAssistant(factory, owner, p => p.PreviewAsync(request, true, default));
        preview.ReviewRequired.ShouldBeTrue();
        var denied = await AsAssistant(factory, owner, p => p.ApplyAsync(new(preview.Token), true, default));
        denied.Applied.ShouldBeFalse(); denied.ReviewRequired.ShouldBeTrue();
        await Json(await Consent(owner.Client, true, true, assistantApply: true, autoProgress: true));
        preview = await AsAssistant(factory, owner, p => p.PreviewAsync(request, true, default)); preview.ReviewRequired.ShouldBeFalse();
        await Json(await Consent(owner.Client, true, true, assistantApply: true));
        await Should.ThrowAsync<ConflictException>(() => AsAssistant(factory, owner, p => p.ApplyAsync(new(preview.Token), true, default)));
        await Json(await Consent(owner.Client, true, true, assistantApply: true, autoProgress: true));
        preview = await AsAssistant(factory, owner, p => p.PreviewAsync(request, true, default));
        await QualityFeedback(owner, "2026-10-11", false);
        await Should.ThrowAsync<ConflictException>(() => AsAssistant(factory, owner, p => p.ApplyAsync(new(preview.Token), true, default)));
        await QualityFeedback(owner, "2026-10-11", true);
        preview = await AsAssistant(factory, owner, p => p.PreviewAsync(request, true, default));
        var saved = await AsAssistant(factory, owner, p => p.ApplyAsync(new(preview.Token), true, default)); saved.Applied.ShouldBeTrue();
        var retry = await AsAssistant(factory, owner, p => p.ApplyAsync(new(preview.Token), true, default)); retry.RevisionId.ShouldBe(saved.RevisionId);
        (await AutoReview(factory)).ShouldBeFalse();
        (await AsAssistant(factory, owner, p => p.ReadContextAsync(true, default))).Revisions.Count.ShouldBe(1);
        await Json(await owner.Client.PostAsJsonAsync(Url(Pilot + "/undo"), new { revisionId = saved.RevisionId }));
        On(await Plan(owner.Client, owner.PlanId.Value), "2026-10-15").GetRawText().ShouldBe(On(original, "2026-10-15").GetRawText());
        (await AutoReview(factory)).ShouldBeFalse();
        factory.Time.Advance(TimeSpan.FromDays(5));
        (await AutoReview(factory)).ShouldBeFalse();
        (await Context(owner.Client)).GetProperty("planId").GetGuid().ShouldBe(owner.PlanId.Value);
    }

    [Fact]
    public async Task Old_easing_permission_alone_cannot_increase_intensity_and_unknown_work_targets_are_not_failures()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory, progressEvidence: true); factory.Allow(owner.RunnerId);
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await Json(await Consent(owner.Client, false, true));
        await QualityFeedback(owner, "2026-10-08", true); await QualityFeedback(owner, "2026-10-11", true);
        (await AutoReview(factory)).ShouldBeFalse();
        var consent = (await Context(owner.Client)).GetProperty("consent"); consent.GetProperty("autoProgress").GetBoolean().ShouldBeFalse();
        await Json(await Consent(owner.Client, false, true, autoProgress: true));
        await QualityFeedback(owner, "2026-10-11", null);
        (await Context(owner.Client)).GetProperty("assessment").GetProperty("verdict").GetString().ShouldBe("Hold");
        (await AutoReview(factory)).ShouldBeFalse();
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Owner_feedback_does_not_need_optional_watch_corroboration()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Json(await Consent(owner.Client, true, true));
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 8));
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 11), SessionType.LongRun);
        // An optional watch review does not invalidate the owner's own experience.
        await AddWatchReview(factory, owner, new DateOnly(2026, 10, 5), PersonalVerdict.Hold,
            [Outcome(new(2026, 10, 8), shareAboveCap: 0.05), Outcome(new(2026, 10, 11), shareAboveCap: 0.05)]);
        (await AutoReview(factory)).ShouldBeTrue();
        (await Context(owner.Client)).GetProperty("revisions")[0].GetProperty("reason").GetString()!.ShouldContain("recorded feedback");
    }

    [Fact]
    public async Task One_hard_feedback_day_and_taper_cannot_trigger_automatic_easing()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Json(await Consent(owner.Client, true, true));
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 11), SessionType.LongRun);
        (await AutoReview(factory)).ShouldBeFalse();
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 24, 9, 0, 0, TimeSpan.Zero));
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 18), SessionType.LongRun);
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 20));
        (await AutoReview(factory)).ShouldBeFalse();
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(0);
    }


    [Fact]
    public async Task Automatic_watch_review_ignores_future_weeks_and_never_reuses_a_consumed_review()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Json(await Consent(owner.Client, true, true));
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await AddWatchReview(factory, owner, new DateOnly(2026, 10, 19));
        (await AutoReview(factory)).ShouldBeFalse();
        // Replace the deliberately future row with a legitimate current-week review.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            db.PersonalCoachWeeks.RemoveRange(db.PersonalCoachWeeks.Where(w => w.RunnerId == owner.RunnerId));
            await db.SaveChangesAsync();
        }
        await AddWatchReview(factory, owner, new DateOnly(2026, 10, 12));
        (await AutoReview(factory)).ShouldBeTrue();
        factory.Time.Advance(TimeSpan.FromDays(5));
        (await AutoReview(factory)).ShouldBeFalse(); // Still within the watch window, but already consumed.
    }

    [Fact]
    public async Task Revoked_pilot_or_outdated_privacy_consent_blocks_background_writes()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Json(await Consent(owner.Client, true, true));
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 8));
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 11), SessionType.LongRun);
        await AddWatchReview(factory, owner, new DateOnly(2026, 10, 5), PersonalVerdict.Hold, HardOn(new(2026, 10, 8), new(2026, 10, 11)));
        await Json(await Consent(owner.Client, false));
        (await AutoReview(factory)).ShouldBeFalse();
        await Json(await Consent(owner.Client, true, true));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            (await db.Runners.SingleAsync(r => r.Id == owner.RunnerId)).AcceptPrivacyNotice("outdated-synthetic-notice", factory.Time.GetUtcNow());
            await db.SaveChangesAsync();
        }
        (await AutoReview(factory)).ShouldBeFalse();
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(0);
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Automatic_review_skips_an_unsafe_short_quality_and_eases_a_later_quality_or_the_week(bool laterQuality)
    {
        await using var factory = new PilotFactory();
        var owner = await SignedUp(factory, shortFirstQuality: true, laterQuality: laterQuality); factory.Allow(owner.RunnerId);
        await Json(await Consent(owner.Client, true, true));
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 8));
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 11), SessionType.LongRun);
        await AddWatchReview(factory, owner, new DateOnly(2026, 10, 5), PersonalVerdict.Hold, HardOn(new(2026, 10, 8), new(2026, 10, 11)));
        var before = await Plan(owner.Client, owner.PlanId!.Value);
        (await AutoReview(factory)).ShouldBeTrue();
        var after = await Plan(owner.Client, owner.PlanId.Value);
        On(after, "2026-10-15", "Tempo").GetRawText().ShouldBe(On(before, "2026-10-15", "Tempo").GetRawText());
        if (laterQuality)
        {
            On(after, "2026-10-20", "Easy").GetProperty("distanceKm").GetDouble().ShouldBeGreaterThanOrEqualTo(7 * .85 - .001);
            On(after, "2026-10-18", "LongRun").GetRawText().ShouldBe(On(before, "2026-10-18", "LongRun").GetRawText());
        }
        else On(after, "2026-10-18", "LongRun").GetProperty("distanceKm").GetDouble().ShouldBeLessThan(6);
    }

    [Fact]
    public async Task Assistant_context_withholds_the_Garmin_review_while_owner_context_retains_it()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        await Json(await Consent(owner.Client, true));
        await AddWatchReview(factory, owner, new DateOnly(2026, 10, 5));
        (await Context(owner.Client)).GetProperty("latestReview").ValueKind.ShouldBe(JsonValueKind.Object);
        var context = await AsAssistant(factory, owner, p => p.ReadContextAsync(true, default));
        context.LatestReview.ShouldBeNull();
        context.PlanId.ShouldBe(owner.PlanId!.Value);
    }

    [Fact]
    public async Task Assistant_access_is_only_for_the_configured_owners_active_private_plan_with_live_consent()
    {
        await using var factory = new PilotFactory();
        var owner = await SignedUp(factory); var other = await SignedUp(factory); factory.Allow(owner.RunnerId);
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await Json(await Consent(owner.Client, true));
        await AsAssistant(factory, owner, async p => { await p.EnsureAssistantAccessAsync(default); return true; });

        // Another account, even with its own private plan, never reaches the pilot as an assistant.
        await Should.ThrowAsync<NotFoundException>(() => AsAssistant(factory, other, async p => { await p.EnsureAssistantAccessAsync(default); return true; }));
        await Should.ThrowAsync<NotFoundException>(() => AsAssistant(factory, other, p => p.ReadContextAsync(true, default)));
        (await Consent(other.Client, true)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // The owner's assistant cannot point a proposal at a session in someone else's private plan.
        Guid Tempo(SavedPlan plan) => plan.Prescription!.Sessions.Single(s => s.Date == new DateOnly(2026, 10, 15) && s.Type == SessionType.Tempo).Id;
        Guid ownSession, foreignSession;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            ownSession = Tempo(await db.SavedPlans.AsNoTracking().SingleAsync(p => p.Id == owner.PlanId));
            foreignSession = Tempo(await db.SavedPlans.AsNoTracking().SingleAsync(p => p.Id == other.PlanId));
        }
        (await AsAssistant(factory, owner, p => p.PreviewAsync(new(PilotChangeKind.EaseSession, "Synthetic own session", SessionId: ownSession), true, default)))
            .Token.ShouldNotBeNullOrWhiteSpace();
        await Should.ThrowAsync<Exception>(() => AsAssistant(factory, owner,
            p => p.PreviewAsync(new(PilotChangeKind.EaseSession, "Synthetic foreign session", SessionId: foreignSession), true, default)));

        // Revoked consent closes the assistant path at once; the owner's own app keeps working.
        await Json(await Consent(owner.Client, false));
        await Should.ThrowAsync<ForbiddenException>(() => AsAssistant(factory, owner, async p => { await p.EnsureAssistantAccessAsync(default); return true; }));
        await Should.ThrowAsync<ForbiddenException>(() => AsAssistant(factory, owner,
            p => p.PreviewAsync(new(PilotChangeKind.EaseWeek, "Synthetic after revocation"), true, default)));
        (await Context(owner.Client)).GetProperty("planId").GetGuid().ShouldBe(owner.PlanId!.Value);
        await Json(await Consent(owner.Client, true));

        // An archived private plan is out of scope, and so is a generated plan that becomes current afterwards.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            (await db.SavedPlans.SingleAsync(p => p.Id == owner.PlanId)).Archive();
            await db.SaveChangesAsync();
        }
        await Should.ThrowAsync<NotFoundException>(() => AsAssistant(factory, owner, async p => { await p.EnsureAssistantAccessAsync(default); return true; }));
        await Json(await owner.Client.PostAsJsonAsync(Url(Plans), new { plan = PrivatePrescriptionTests.Payload()["baseline"] }));
        await Should.ThrowAsync<NotFoundException>(() => AsAssistant(factory, owner, async p => { await p.EnsureAssistantAccessAsync(default); return true; }));
        await Should.ThrowAsync<NotFoundException>(() => AsAssistant(factory, owner, p => p.ReadContextAsync(true, default)));
        (await owner.Client.GetAsync(Url(Pilot))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.Client.GetAsync(Url(Pilot))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await using (var scope = factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.AsNoTracking().SingleAsync(p => p.Id == owner.PlanId))
                .PilotRevisions.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_assistant_proposal_opens_for_the_owner_to_review_and_changes_nothing_until_they_apply_it()
    {
        await using var factory = new PilotFactory();
        var owner = await SignedUp(factory); var other = await SignedUp(factory); factory.Allow(owner.RunnerId);
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await Json(await Consent(owner.Client, true));
        Task<HttpResponseMessage> Review(HttpClient client, string token) => client.PostAsJsonAsync(Url(Pilot + "/review"), new { token });
        Task<PrivateCoachPilotPreviewDto> Propose(string reason) =>
            AsAssistant(factory, owner, p => p.PreviewAsync(new(PilotChangeKind.EaseWeek, reason, WeekStart: new DateOnly(2026, 10, 12)), true, default));

        var proposal = await Propose("Synthetic assistant easing");
        (await Review(other.Client, proposal.Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Review(factory.CreateClient(), proposal.Token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Review(owner.Client, proposal.Token[..^4] + "AAAA")).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var reviewed = await Json(await Review(owner.Client, proposal.Token));
        reviewed.GetProperty("token").GetString().ShouldBe(proposal.Token);
        reviewed.GetProperty("reason").GetString().ShouldBe("Synthetic assistant easing");
        reviewed.GetProperty("fromAssistant").GetBoolean().ShouldBeTrue();
        reviewed.GetProperty("proposed").GetProperty("weeks").EnumerateArray().Select(w => w.GetProperty("plannedKm").GetDouble())
            .ShouldBe(proposal.Proposed.Weeks.Select(w => w.PlannedKm));
        proposal.Proposed.Weeks.Select(w => w.PlannedKm).ShouldNotBe(proposal.Before.Weeks.Select(w => w.PlannedKm));
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(0);   // opening it is not approval

        var applied = await Json(await Apply(owner.Client, reviewed));
        applied.GetProperty("applied").GetBoolean().ShouldBeTrue();
        (await Json(await Apply(owner.Client, reviewed))).GetProperty("applied").GetBoolean().ShouldBeTrue();   // a lost response can retry
        var history = (await Context(owner.Client)).GetProperty("revisions");
        history.GetArrayLength().ShouldBe(1);
        history[0].GetProperty("assistant").GetBoolean().ShouldBeTrue();
        var reopened = await Review(owner.Client, proposal.Token);
        reopened.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await reopened.Content.ReadAsStringAsync()).ShouldContain("pilot_proposal_applied");
        var undone = await Json(await owner.Client.PostAsJsonAsync(Url(Pilot + "/undo"), new { revisionId = history[0].GetProperty("id").GetGuid() }));
        undone.GetProperty("applied").GetBoolean().ShouldBeTrue();

        // New evidence, a new local day or the 15 minutes running out each make a proposal stale.
        var stale = await Propose("Synthetic stale proposal");
        await AddFeedback(factory, owner, new DateOnly(2026, 10, 13));
        (await Review(owner.Client, stale.Token)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var expired = await Propose("Synthetic expiring proposal");
        factory.Time.Advance(TimeSpan.FromMinutes(16));
        (await Review(owner.Client, expired.Token)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Apply(owner.Client, JsonDocument.Parse(JsonSerializer.Serialize(new { token = expired.Token })).RootElement)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Context(owner.Client)).GetProperty("revisions").GetArrayLength().ShouldBe(2);
    }

    private static async Task AddWatchReview(PilotFactory factory, Runner owner, DateOnly week,
        PersonalVerdict verdict = PersonalVerdict.Ease, IReadOnlyList<SessionOutcome>? outcomes = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var review = PersonalCoachWeek.Claim(owner.RunnerId, week, factory.Time.GetUtcNow());
        review.Complete(owner.PlanId!.Value, new(week, verdict, verdict == PersonalVerdict.Ease ? ["Synthetic recovery signal"] : [], [], [],
            new(0, 0, 0, 0, 0, 0, null, null, 0, null, null, null), outcomes ?? [], CoachChange.None, null), factory.Time.GetUtcNow());
        db.PersonalCoachWeeks.Add(review); await db.SaveChangesAsync();
    }

    private static async Task ReplaceWatchReview(PilotFactory factory, Runner owner, DateOnly week, IReadOnlyList<SessionOutcome> outcomes)
    {
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            db.PersonalCoachWeeks.RemoveRange(db.PersonalCoachWeeks.Where(w => w.RunnerId == owner.RunnerId));
            await db.SaveChangesAsync();
        }
        await AddWatchReview(factory, owner, week, PersonalVerdict.Hold, outcomes);
    }

    /// <summary>A synthetic watch result for the session on a day: heart rate above the easy cap, or work pace held.</summary>
    private static SessionOutcome Outcome(DateOnly date, double? shareAboveCap = null, double? workPlanned = null, double? workAtPace = null) =>
        new(Guid.NewGuid(), date, "Synthetic session", 6, 6, null, shareAboveCap, workPlanned, workAtPace);

    private static SessionOutcome[] HardOn(params DateOnly[] dates) => [.. dates.Select(d => Outcome(d, shareAboveCap: 0.4))];

    private static async Task AddFeedback(PilotFactory factory, Runner owner, DateOnly date, SessionType type = SessionType.Easy)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        db.SessionCheckIns.Add(SessionCheckIn.Create(owner.PlanId!.Value, date, type, new(CheckInStatus.Done, 8)));
        await db.SaveChangesAsync();
    }

    private static async Task<bool> AutoReview(PilotFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPrivateCoachPilotAutoReview>().RunDueAsync(factory.Time.GetUtcNow(), default);
    }

    private static async Task<T> AsAssistant<T>(PilotFactory factory, Runner owner, Func<IPrivateCoachPilot, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        accessor.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", owner.Subject)], "Synthetic service caller")) };
        try { return await action(scope.ServiceProvider.GetRequiredService<IPrivateCoachPilot>()); }
        finally { accessor.HttpContext = previous; }
    }

    private sealed class UpdateFailure : DbCommandInterceptor
    {
        public bool FailNextPlanUpdate { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (FailNextPlanUpdate && command.CommandText.Contains("UPDATE [SavedPlans]", StringComparison.Ordinal))
            {
                FailNextPlanUpdate = false;
                throw new InvalidOperationException("Synthetic private pilot save failure.");
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class PilotFactory : StartLineApiFactory
    {
        public UpdateFailure Failure { get; } = new();
        protected override void ConfigureServices(IServiceCollection services)
        {
            services.AddDbContext<StartLineDbContext>(options => options.AddInterceptors(Failure));
        }

        public void Allow(Guid runnerId)
        {
            var options = Services.GetRequiredService<IOptions<PrivateCoachPilotOptions>>().Value;
            options.Enabled = true;
            options.RunnerId = runnerId;
        }
    }
}
