using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using StartLine.Application.Features.Notifications;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Notifications;
using StartLine.Domain.Plans;
using StartLine.Infrastructure.Persistence;

namespace StartLine.Integration.Tests;

/// <summary>
/// The personal coach end to end on a disposable local database: synthetic runners, a synthetic private plan and a fake
/// watch account. Never Garmin, never a real runner.
/// </summary>
[Collection(RemindersInSeries.Name)]
public class PersonalCoachTests
{
    private static readonly DateTimeOffset MondayMorning = new(2026, 10, 19, 7, 0, 0, TimeSpan.Zero);
    private static string Url(string path) => "https://localhost" + path;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue(body);
        return JsonDocument.Parse(body).RootElement;
    }

    private static async Task<(HttpClient Client, Guid RunnerId, Guid PlanId)> RunnerWithPrivatePlan(PersonalCoachFactory factory)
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

        var preview = await Json(await client.PostAsJsonAsync(Url("/api/v1/me/private-prescriptions/preview"), PrivatePrescriptionTests.Payload()));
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

    private static async Task<bool> RunDue(PersonalCoachFactory factory, CancellationToken cancellationToken = default)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPersonalCoach>().RunDueAsync(factory.Time.GetUtcNow(), cancellationToken);
    }

    [Fact]
    public async Task A_hard_week_suggests_a_lighter_week_that_changes_the_plan_only_when_accepted_and_only_once()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        var (other, _, otherPlanId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);

        (await RunDue(factory)).ShouldBeTrue();
        (await RunDue(factory)).ShouldBeFalse();   // claimed: once a week, however often it runs

        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);                 // suggested, not applied
        var coach = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("latest").GetProperty("verdict").GetString().ShouldBe("Ease");
        coach.GetProperty("latest").GetProperty("change").GetProperty("kind").GetString().ShouldBe("LighterWeek");
        coach.GetProperty("changes").GetArrayLength().ShouldBe(0);
        var suggestion = coach.GetProperty("suggestion");
        suggestion.GetProperty("status").GetString().ShouldBe("Pending");
        suggestion.GetProperty("forWeek").GetString().ShouldBe("2026-10-19");
        var weekStart = suggestion.GetProperty("weekStart").GetString();
        (await other.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{weekStart}/accept"), null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        coach = await Json(await owner.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{weekStart}/accept"), null));
        coach.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Accepted");
        coach.GetProperty("changes").GetArrayLength().ShouldBe(1);
        (await owner.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{weekStart}/accept"), null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await owner.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{weekStart}/decline"), null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await Km(owner, planId, "2026-10-20")).ShouldBe(5.1, 0.001);        // accepted: made once
        (await Km(owner, planId, "2026-10-18")).ShouldBe(6);                 // already run: unchanged
        (await Km(other, otherPlanId, "2026-10-20")).ShouldBe(6);            // someone else's plan: untouched
        (await other.GetAsync(Url("/api/v1/me/personal-coach"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var export = await Json(await owner.GetAsync(Url("/api/v1/me/export")));
        export.GetProperty("personalCoach").GetArrayLength().ShouldBe(1);
        export.GetProperty("plans").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == planId)
            .GetProperty("prescriptionChanges").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task A_high_effort_check_in_holds_a_well_recovered_week_without_editing_the_private_plan()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Data.WellRecovered = true;
        factory.Time.SetUtcNow(MondayMorning);
        string before;
        await using (var scope = factory.Services.CreateAsyncScope())
            before = JsonSerializer.Serialize((await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.AsNoTracking().SingleAsync(p => p.Id == planId)).Prescription);
        (await owner.PutAsJsonAsync(Url($"/api/v1/me/plans/{planId}/check-ins/2026-10-15/Easy"), new { status = "Done", effort = 8 })).EnsureSuccessStatusCode();

        (await RunDue(factory)).ShouldBeTrue();
        var coach = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("latest").GetProperty("verdict").GetString().ShouldBe("Hold");
        coach.GetProperty("latest").GetProperty("flags").EnumerateArray().ShouldContain(f => f.GetString()!.StartsWith("Effort on", StringComparison.Ordinal));
        coach.GetProperty("latest").GetProperty("change").GetProperty("kind").GetString().ShouldBe("None");
        coach.GetProperty("suggestion").ValueKind.ShouldBe(JsonValueKind.Null);
        await using var check = factory.Services.CreateAsyncScope();
        var saved = await check.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.AsNoTracking().SingleAsync(p => p.Id == planId);
        JsonSerializer.Serialize(saved.Prescription).ShouldBe(before);
        saved.PrescriptionChanges.ShouldBeEmpty();
        saved.PilotRevisions.ShouldBeEmpty();
    }

    private static async Task SeedFasterSuggestion(PersonalCoachFactory factory, Guid ownerId, Guid planId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var week = new DateOnly(2026, 10, 12);
        var row = PersonalCoachWeek.Claim(ownerId, week, factory.Time.GetUtcNow());
        row.Complete(planId, new PersonalWeekReview(week, PersonalVerdict.Progress, [], [], ["Synthetic work pace achieved."],
            new(18, 18, 3, 3, 200, 200, 1, 0, 0, 7, null, null), [],
            new(CoachChangeKind.Paces, week.AddDays(7), PaceShiftSeconds: 3, Summary: "Try work paces 3 s/km quicker."), null)
        { Suggestion = CoachSuggestionStatus.Pending }, factory.Time.GetUtcNow());
        db.PersonalCoachWeeks.Add(row);
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData(CoachChangeKind.Paces)]
    [InlineData(CoachChangeKind.MarathonGoal)]
    public async Task A_suggestion_shows_what_a_new_target_changes_and_one_for_the_old_target_is_not_added_to_it(CoachChangeKind kind)
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        var today = DateOnly.FromDateTime(MondayMorning.UtcDateTime);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            db.SavedPlans.Remove(await db.SavedPlans.SingleAsync(p => p.Id == planId));
            await db.SaveChangesAsync();
            var plan = PrivateCoachPilotTests.SyntheticMarathon(ownerId, today);
            db.SavedPlans.Add(plan);
            await db.SaveChangesAsync();
            planId = plan.Id;
            var week = today.AddDays(-7);
            var row = PersonalCoachWeek.Claim(ownerId, week, factory.Time.GetUtcNow());
            row.Complete(planId, new PersonalWeekReview(week, PersonalVerdict.Progress, [], [], [], new(18, 18, 3, 3, 200, 200, 1, 0, 0, 7, null, null), [],
                kind == CoachChangeKind.Paces ? new(kind, today, PaceShiftSeconds: 3, Summary: "Try quicker.") { GoalSeconds = 14400 } : new(kind, today, Summary: "Set the race target.") { GoalSeconds = 14100 }, null)
            { Suggestion = CoachSuggestionStatus.Pending }, factory.Time.GetUtcNow());
            db.PersonalCoachWeeks.Add(row);
            await db.SaveChangesAsync();
        }

        var pending = (await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")))).GetProperty("suggestion");
        pending.GetProperty("status").GetString().ShouldBe("Pending");
        if (kind == CoachChangeKind.MarathonGoal)
        {
            pending.GetProperty("summary").GetString()!.ShouldContain("Tempo runs and intervals get");
            pending.GetProperty("edits").GetArrayLength().ShouldBe(3);
            return;
        }

        (await owner.PutAsJsonAsync(Url($"/api/v1/me/plans/{planId}/race-aim"), new { aim = "03:45:01", trainFrom = "04:00:00" })).EnsureSuccessStatusCode();
        (await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")))).GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("NeedsReview");
        var refused = await owner.PostAsync(Url($"/api/v1/me/personal-coach/suggestions/{today.AddDays(-7):yyyy-MM-dd}/accept"), null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await refused.Content.ReadAsStringAsync()).ShouldContain("suggestion_changed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task New_effort_or_pain_feedback_invalidates_an_older_faster_suggestion_but_the_owner_can_keep_the_plan(bool pain)
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        await SeedFasterSuggestion(factory, ownerId, planId);
        var before = await Km(owner, planId, "2026-10-20");
        var pending = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        pending.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Pending");
        (await owner.PutAsJsonAsync(Url($"/api/v1/me/plans/{planId}/check-ins/2026-10-15/Easy"),
            new { status = "Done", effort = pain ? (int?)null : 8, pain = pain ? "ChangedRunning" : "None" })).EnsureSuccessStatusCode();

        var rejected = await owner.PostAsync(Url("/api/v1/me/personal-coach/suggestions/2026-10-12/accept"), null);
        rejected.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await rejected.Content.ReadAsStringAsync()).ShouldContain("suggestion_feedback_changed");
        var current = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        current.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("NeedsReview");
        current.GetProperty("latest").GetProperty("verdict").GetString().ShouldBe("Hold");
        current.GetProperty("latest").GetProperty("change").GetProperty("kind").GetString().ShouldBe("None");
        (await Km(owner, planId, "2026-10-20")).ShouldBe(before);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            var stored = await db.PersonalCoachWeeks.AsNoTracking().SingleAsync(w => w.RunnerId == ownerId);
            stored.Review!.Suggestion.ShouldBe(CoachSuggestionStatus.Pending);
            stored.Review.Change.PaceShiftSeconds.ShouldBe(3); // display projection never rewrites the saved review
            (await db.SavedPlans.AsNoTracking().SingleAsync(p => p.Id == planId)).PrescriptionChanges.ShouldBeEmpty();
        }
        var kept = await Json(await owner.PostAsync(Url("/api/v1/me/personal-coach/suggestions/2026-10-12/decline"), null));
        kept.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Declined");
        (await Km(owner, planId, "2026-10-20")).ShouldBe(before);
    }

    [Fact]
    public async Task Correcting_an_effort_rating_rechecks_the_suggestion_and_only_acceptance_changes_paces()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        await SeedFasterSuggestion(factory, ownerId, planId);
        var endpoint = Url($"/api/v1/me/plans/{planId}/check-ins/2026-10-15/Easy");
        (await owner.PutAsJsonAsync(endpoint, new { status = "Done", effort = 8 })).EnsureSuccessStatusCode();
        var held = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        held.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("NeedsReview");
        (await owner.PutAsJsonAsync(endpoint, new { status = "Done", effort = 3 })).EnsureSuccessStatusCode();
        var pending = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        pending.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Pending");
        pending.GetProperty("changes").GetArrayLength().ShouldBe(0);
        var accepted = await Json(await owner.PostAsync(Url("/api/v1/me/personal-coach/suggestions/2026-10-12/accept"), null));
        accepted.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Accepted");
        accepted.GetProperty("changes").GetArrayLength().ShouldBe(1);
        (await owner.PostAsync(Url("/api/v1/me/personal-coach/suggestions/2026-10-12/accept"), null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Sunday_evening_waits_for_the_last_run_to_sync_and_a_declined_suggestion_keeps_the_plan()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 18, 21, 30, 0, TimeSpan.Zero));
        (await RunDue(factory)).ShouldBeFalse();                             // before 22:00

        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 18, 22, 30, 0, TimeSpan.Zero));
        factory.Data.Missing = new DateOnly(2026, 10, 18);
        (await RunDue(factory)).ShouldBeFalse();                             // Sunday's long run hasn't synced: wait
        await using (var scope = factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().PersonalCoachWeeks.AnyAsync(w => w.RunnerId == ownerId)).ShouldBeFalse();

        factory.Data.Missing = null;
        (await RunDue(factory)).ShouldBeTrue();
        var coach = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("latest").GetProperty("weekStart").GetString().ShouldBe("2026-10-12");
        coach.GetProperty("suggestion").GetProperty("forWeek").GetString().ShouldBe("2026-10-19");

        coach = await Json(await owner.PostAsync(Url("/api/v1/me/personal-coach/suggestions/2026-10-12/decline"), null));
        coach.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Declined");
        coach.GetProperty("changes").GetArrayLength().ShouldBe(0);
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);

        factory.Time.SetUtcNow(MondayMorning);
        (await RunDue(factory)).ShouldBeFalse();                             // Monday's catch-up finds it done
    }

    [Fact]
    public async Task A_suggestion_left_unanswered_expires_with_its_week()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        (await RunDue(factory)).ShouldBeTrue();

        factory.Time.SetUtcNow(MondayMorning.AddDays(7));
        var coach = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Expired");
        (await owner.PostAsync(Url("/api/v1/me/personal-coach/suggestions/2026-10-12/accept"), null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Km(owner, planId, "2026-10-27")).ShouldBe(6);
    }

    [Fact]
    public async Task Stored_unreliable_feedback_is_reconciled_on_read_without_rewriting_history_or_the_plan()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        string originalFlag;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            var plan = await db.SavedPlans.SingleAsync(p => p.Id == planId);
            var first = plan.Prescription!.Sessions.OrderBy(s => s.Date).First(s => s.Type != SessionType.Strength);
            var week = first.Date.AddDays(-(((int)first.Date.DayOfWeek + 6) % 7));
            var title = "Today: " + first.Title;
            originalFlag = title + " (reviewed run): 100% of it above 150 bpm. Easy should stay under.";
            var review = new PersonalWeekReview(week, PersonalVerdict.Hold, [], [originalFlag], [],
                new(first.DistanceKm, 20, 1, 1, 0, 0, null, null, 0, null, null, null),
                [new(first.Id, first.Date, title, first.DistanceKm, first.DistanceKm, first.Date.AddDays(-1), 1, null, null)], CoachChange.None, null);
            var saved = PersonalCoachWeek.Claim(ownerId, week, factory.Time.GetUtcNow());
            saved.Complete(planId, review, factory.Time.GetUtcNow());
            db.PersonalCoachWeeks.Add(saved);
            await db.SaveChangesAsync();
        }

        var response = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        var latest = response.GetProperty("latest");
        latest.GetProperty("signals").GetProperty("doneKm").GetDouble().ShouldBe(20);
        latest.GetProperty("signals").GetProperty("runsDone").GetInt32().ShouldBe(0);
        latest.GetProperty("signals").GetProperty("runsMatched").GetInt32().ShouldBe(0);
        latest.GetProperty("flags").GetArrayLength().ShouldBe(0);
        latest.GetProperty("evidenceNotes").GetArrayLength().ShouldBeGreaterThan(0);
        latest.GetProperty("sessions")[0].GetProperty("title").GetString()!.ShouldNotStartWith("Today:");

        await using var check = factory.Services.CreateAsyncScope();
        var stored = check.ServiceProvider.GetRequiredService<StartLineDbContext>();
        (await stored.PersonalCoachWeeks.SingleAsync(w => w.RunnerId == ownerId)).Review!.Flags.ShouldBe([originalFlag]);
        (await stored.SavedPlans.SingleAsync(p => p.Id == planId)).PrescriptionChanges.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_old_plans_weekly_review_is_not_shown_after_archiving_or_replacing_the_plan()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        (await RunDue(factory)).ShouldBeTrue();
        (await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")))).GetProperty("latest").ValueKind.ShouldBe(JsonValueKind.Object);
        SavedPlan replacement;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            var plan = await db.SavedPlans.SingleAsync(p => p.Id == planId);
            replacement = SavedPlan.CreatePrivate(ownerId, "Synthetic replacement", plan.Inputs, plan.Prescription!);
            plan.Archive(); await db.SaveChangesAsync();
        }
        (await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")))).GetProperty("latest").ValueKind.ShouldBe(JsonValueKind.Null);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            db.SavedPlans.Add(replacement); await db.SaveChangesAsync();
        }
        var next = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        next.GetProperty("latest").ValueKind.ShouldBe(JsonValueKind.Null);
        next.GetProperty("changes").GetArrayLength().ShouldBe(0);
    }

    [Theory]
    [InlineData(20, 3)]   // replaced after the Sunday run: the whole week was run on the first plan
    [InlineData(6, 2)]    // replaced before it: Sunday belongs to the new plan, which starts on Monday
    public async Task A_week_is_compared_with_the_plan_of_each_day_when_the_plan_was_replaced(int replacedAtHour, int planned)
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Data.WellRecovered = true;
        var sunday = new DateTimeOffset(2026, 10, 18, 0, 0, 0, TimeSpan.Zero);
        factory.Data.Originals = [new ActivityRecording(sunday.AddHours(8), ActivityKind.Run,
            [.. Enumerable.Range(0, 201).Select(i => new ActivitySample(TimeSpan.FromSeconds(i * 10), i * 30, null, 140))], DeviceTotals.None)];
        factory.Time.SetUtcNow(sunday.AddDays(-3).AddHours(20));   // the evening of that Thursday run
        (await owner.PutAsJsonAsync(Url($"/api/v1/me/plans/{planId}/check-ins/2026-10-15/Easy"), new { status = "Done", effort = 8 })).EnsureSuccessStatusCode();

        factory.Time.SetUtcNow(sunday.AddHours(replacedAtHour));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            var plan = await db.SavedPlans.SingleAsync(p => p.Id == planId);
            var monday = new DateOnly(2026, 10, 19);
            var later = SavedPlan.CreatePrivate(ownerId, "Synthetic replacement", plan.Inputs with { PlanFrom = monday },
                plan.Prescription! with { Sessions = [.. plan.Prescription!.Sessions.Where(s => s.Date >= monday)] });
            plan.Archive();
            await db.SaveChangesAsync();
            db.SavedPlans.Add(later);
            await db.SaveChangesAsync();
        }

        factory.Time.SetUtcNow(MondayMorning);
        (await RunDue(factory)).ShouldBeTrue();
        var latest = (await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")))).GetProperty("latest");
        latest.GetProperty("signals").GetProperty("runsPlanned").GetInt32().ShouldBe(planned);
        latest.GetProperty("signals").GetProperty("runsDone").GetInt32().ShouldBe(planned);
        latest.GetProperty("signals").GetProperty("doneKm").GetDouble().ShouldBe(18);
        latest.GetProperty("evidenceNotes").EnumerateArray().ShouldContain(n => n.GetString()!.StartsWith("You changed plans during this week.", StringComparison.Ordinal));
        latest.GetProperty("evidenceNotes").EnumerateArray().ShouldNotContain(n => n.GetString()!.StartsWith("This plan covers only part", StringComparison.Ordinal));
        // The effort logged on the first plan still counts.
        latest.GetProperty("flags").EnumerateArray().ShouldContain(f => f.GetString()!.StartsWith("Effort on Thu 15 Oct", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_run_matched_to_another_day_is_read_there_with_its_rating_and_the_prescription_stays_as_written()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Data.WellRecovered = true;
        (factory.Data.Missing, factory.Data.Extra) = (new DateOnly(2026, 10, 13), new DateOnly(2026, 10, 14));
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 20, 0, 0, TimeSpan.Zero));
        using var form = new MultipartFormDataContent { { new ByteArrayContent(FitFiles.Run(new DateTime(2026, 10, 14, 6, 0, 0, DateTimeKind.Utc), 6000, 400)), "file", "run.fit" } };
        var run = (await Json(await owner.PostAsync(Url("/api/v1/me/activities"), form))).GetProperty("id").GetGuid();

        await Json(await owner.PostAsJsonAsync(Url($"/api/v1/me/plans/{planId}/check-ins/matches"), new { activityId = run, date = "2026-10-13", sessionType = "Easy" }));
        await Json(await owner.PutAsJsonAsync(Url($"/api/v1/me/plans/{planId}/check-ins/2026-10-14/Easy"), new { status = "Done", effort = 8, activityId = run }));

        factory.Time.SetUtcNow(MondayMorning);
        (await RunDue(factory)).ShouldBeTrue();
        var latest = (await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")))).GetProperty("latest");
        latest.GetProperty("signals").GetProperty("runsPlanned").GetInt32().ShouldBe(3);
        latest.GetProperty("signals").GetProperty("runsDone").GetInt32().ShouldBe(3);
        latest.GetProperty("flags").EnumerateArray().ShouldContain(f => f.GetString()!.StartsWith("Effort on Wed 14 Oct", StringComparison.Ordinal));
        latest.GetRawText().ShouldNotContain("planned Tue");

        await using var scope = factory.Services.CreateAsyncScope();
        var plan = await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().SavedPlans.AsNoTracking().SingleAsync(p => p.Id == planId);
        plan.Prescription!.Sessions.ShouldContain(s => s.Date == new DateOnly(2026, 10, 13) && s.Type == SessionType.Easy);
        plan.Prescription.Sessions.ShouldNotContain(s => s.Date == new DateOnly(2026, 10, 14) && s.Type == SessionType.Easy);
    }

    [Fact]
    public async Task Off_unless_switched_on_and_outside_sunday_evening_and_monday_morning_it_does_nothing()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;

        factory.Time.SetUtcNow(MondayMorning.AddHours(-11));  // Sunday 20:00: too early
        (await RunDue(factory)).ShouldBeFalse();
        factory.Coach.Enabled = false;
        factory.Time.SetUtcNow(MondayMorning);
        (await RunDue(factory)).ShouldBeFalse();
        (await owner.GetAsync(Url("/api/v1/me/personal-coach"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        factory.Coach.Enabled = true;
        factory.Time.SetUtcNow(MondayMorning.AddHours(5));    // Monday 12:00: past the catch-up
        (await RunDue(factory)).ShouldBeFalse();
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);
    }

    [Fact]
    public async Task When_the_watch_account_is_down_the_week_is_retried_and_the_plan_stays_as_it_was()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        factory.Data.Down = true;

        (await RunDue(factory)).ShouldBeFalse();
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);

        factory.Data.Down = false;
        (await RunDue(factory)).ShouldBeTrue();
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);   // suggested, not applied
    }

    [Fact]
    public async Task A_provider_timeout_marks_the_attempt_failed_and_can_retry_without_waiting_for_the_lease()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        factory.Data.BeforeRead = () => Task.FromException(new TaskCanceledException(
            "Synthetic provider request timed out.", new TimeoutException("Synthetic HTTP timeout.")));

        (await RunDue(factory)).ShouldBeFalse();
        var failed = await Claim(factory, ownerId);
        failed.Status.ShouldBe(PersonalCoachWeekStatus.Failed);
        failed.Attempts.ShouldBe(1);
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);

        factory.Data.BeforeRead = null;
        (await RunDue(factory)).ShouldBeTrue();
        var recovered = await Claim(factory, ownerId);
        recovered.Status.ShouldBe(PersonalCoachWeekStatus.Done);
        recovered.Attempts.ShouldBe(2);
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);   // suggested, not applied
        var coach = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Pending");
    }

    [Fact]
    public async Task Requested_cancellation_propagates_without_failing_the_claim_or_changing_the_plan()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Data.BeforeRead = () => { started.TrySetResult(); return release.Task; };
        using var shutdown = new CancellationTokenSource();
        var review = RunDue(factory, shutdown.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await shutdown.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => review);

            var interrupted = await Claim(factory, ownerId);
            interrupted.Status.ShouldBe(PersonalCoachWeekStatus.Reviewing);
            interrupted.Attempts.ShouldBe(1);
            (await Km(owner, planId, "2026-10-20")).ShouldBe(6);
        }
        finally
        {
            await shutdown.CancelAsync();
            release.TrySetResult();
        }
    }

    private static async Task<PersonalCoachWeek> Claim(PersonalCoachFactory factory, Guid runnerId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<StartLineDbContext>().PersonalCoachWeeks.AsNoTracking()
            .SingleAsync(w => w.RunnerId == runnerId);
    }

    [Fact]
    public async Task A_fresh_claim_is_left_alone_and_an_abandoned_claim_is_recovered_within_Monday()
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        var abandoned = PersonalCoachWeek.Claim(ownerId, DateOnly.FromDateTime(MondayMorning.UtcDateTime).AddDays(-7), MondayMorning);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            db.PersonalCoachWeeks.Add(abandoned);
            await db.SaveChangesAsync();
        }

        factory.Time.Advance(TimeSpan.FromMinutes(29));
        (await RunDue(factory)).ShouldBeFalse();
        (await Claim(factory, ownerId)).Attempts.ShouldBe(1);
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);

        factory.Time.Advance(TimeSpan.FromMinutes(2));
        (await RunDue(factory)).ShouldBeTrue();
        var recovered = await Claim(factory, ownerId);
        recovered.Id.ShouldBe(abandoned.Id);
        recovered.Attempts.ShouldBe(2);
        recovered.Status.ShouldBe(PersonalCoachWeekStatus.Done);
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);   // suggested, not applied
        (await RunDue(factory)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_displaced_worker_cannot_finish_or_fail_its_successors_claim(bool lateFailure)
    {
        await using var factory = new PersonalCoachFactory();
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        factory.Data.BeforeRead = async () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task;
                if (lateFailure) throw new HttpRequestException("Synthetic late watch failure");
            }
            else
            {
                secondStarted.TrySetResult();
                await releaseSecond.Task;
            }
        };

        var timeout = TimeSpan.FromSeconds(15);
        var displaced = RunDue(factory);
        Task<bool>? successor = null;
        try
        {
            await firstStarted.Task.WaitAsync(timeout);
            factory.Time.Advance(TimeSpan.FromMinutes(31));
            successor = RunDue(factory);
            await secondStarted.Task.WaitAsync(timeout);

            releaseFirst.TrySetResult();
            (await displaced.WaitAsync(timeout)).ShouldBeFalse();
            var inProgress = await Claim(factory, ownerId);
            inProgress.Attempts.ShouldBe(2);
            inProgress.Status.ShouldBe(PersonalCoachWeekStatus.Reviewing);
            (await Km(owner, planId, "2026-10-20")).ShouldBe(6);

            releaseSecond.TrySetResult();
            (await successor.WaitAsync(timeout)).ShouldBeTrue();
            (await Claim(factory, ownerId)).Status.ShouldBe(PersonalCoachWeekStatus.Done);
            (await Km(owner, planId, "2026-10-20")).ShouldBe(6);   // suggested, not applied
            var coach = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
            coach.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Pending");
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseSecond.TrySetResult();
            if (successor is not null) await successor.WaitAsync(timeout);
            await displaced.WaitAsync(timeout);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_push_queue_error_keeps_the_saved_review_visible_and_never_reruns_coaching(bool timeout)
    {
        await using var factory = new PersonalCoachFactory { TestPush = true };
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        (await owner.TurnOn(RemindersFactory.NewEndpoint())).EnsureSuccessStatusCode();
        var reads = 0;
        factory.Data.BeforeRead = () => { Interlocked.Increment(ref reads); return Task.CompletedTask; };
        factory.QueueFailure.Armed = true;
        factory.QueueFailure.Timeout = timeout;

        (await RunDue(factory)).ShouldBeTrue();
        factory.QueueFailure.Armed.ShouldBeFalse();
        var persisted = await Claim(factory, ownerId);
        persisted.Status.ShouldBe(PersonalCoachWeekStatus.Done);
        persisted.Attempts.ShouldBe(1);
        var coach = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("latest").GetProperty("change").GetProperty("kind").GetString().ShouldBe("LighterWeek");
        coach.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Pending");
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);   // suggested, not applied

        factory.Time.Advance(TimeSpan.FromMinutes(15));
        (await RunDue(factory)).ShouldBeFalse();
        (await RunDue(factory)).ShouldBeFalse();
        reads.ShouldBe(1);
        (await Claim(factory, ownerId)).Status.ShouldBe(PersonalCoachWeekStatus.Done);
        (await Claim(factory, ownerId)).Attempts.ShouldBe(1);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var deviceIds = db.PushSubscriptions.Where(d => d.RunnerId == ownerId).Select(d => d.Id);
        (await db.NotificationDeliveries.CountAsync(d => deviceIds.Contains(d.DeviceId) && d.Kind == NotificationKind.CoachReview)).ShouldBe(1);
    }

    [Fact]
    public async Task A_push_sender_timeout_keeps_the_review_done_and_does_not_repeat_the_claimed_delivery()
    {
        await using var factory = new PersonalCoachFactory { TestPush = true };
        var (owner, ownerId, planId) = await RunnerWithPrivatePlan(factory);
        factory.Coach.RunnerId = ownerId;
        factory.Time.SetUtcNow(MondayMorning);
        (await owner.TurnOn(RemindersFactory.NewEndpoint())).EnsureSuccessStatusCode();
        var reads = 0;
        factory.Data.BeforeRead = () => { Interlocked.Increment(ref reads); return Task.CompletedTask; };
        factory.Push.Timeout = true;

        (await RunDue(factory)).ShouldBeTrue();
        factory.Push.Attempts.ShouldBe(1);
        (await Claim(factory, ownerId)).Status.ShouldBe(PersonalCoachWeekStatus.Done);

        factory.Time.Advance(TimeSpan.FromMinutes(15));
        factory.Push.Timeout = false;
        (await RunDue(factory)).ShouldBeFalse();
        (await RunDue(factory)).ShouldBeFalse();
        reads.ShouldBe(1);
        factory.Push.Attempts.ShouldBe(1);
        (await Claim(factory, ownerId)).Attempts.ShouldBe(1);
        (await Km(owner, planId, "2026-10-20")).ShouldBe(6);   // suggested, not applied
        var coach = await Json(await owner.GetAsync(Url("/api/v1/me/personal-coach")));
        coach.GetProperty("suggestion").GetProperty("status").GetString().ShouldBe("Pending");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var deviceIds = db.PushSubscriptions.Where(d => d.RunnerId == ownerId).Select(d => d.Id);
        var delivery = await db.NotificationDeliveries.SingleAsync(d => deviceIds.Contains(d.DeviceId) && d.Kind == NotificationKind.CoachReview);
        delivery.ClaimedAt.ShouldNotBeNull();
    }
}

public sealed class FakePersonalCoachSettings : IPersonalCoachSettings
{
    public bool Enabled { get; set; } = true;

    public Guid? RunnerId { get; set; }

    public int? MaxHeartRate { get; set; } = 196;

    public bool WeeklyPlans { get; set; }
}

/// <summary>A made-up watch account: four easy weeks, then a week with three times the load and five-hour nights.</summary>
public sealed class FakePersonalTrainingData : IPersonalTrainingData
{
    public IReadOnlyList<ActivityRecording> Originals { get; set; } = [];

    public bool WellRecovered { get; set; }

    public bool Down { get; set; }

    public Func<Task>? BeforeRead { get; set; }

    /// <summary>A day whose run hasn't synced yet.</summary>
    public DateOnly? Missing { get; set; }

    /// <summary>A day without a planned run that has one.</summary>
    public DateOnly? Extra { get; set; }

    public async Task<PersonalTrainingData> ReadAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        if (BeforeRead is { } beforeRead) await beforeRead().WaitAsync(cancellationToken);
        if (Down) throw new HttpRequestException("Synthetic outage");
        var reviewed = last.AddDays(-6);
        var runs = new List<PersonalRun>();
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            if ((day.DayOfWeek is not (DayOfWeek.Tuesday or DayOfWeek.Thursday or DayOfWeek.Sunday) || day == Missing) && day != Extra) continue;
            runs.Add(new PersonalRun(day, 6, day >= reviewed && !WellRecovered ? 300 : 70, Easy(6)));
        }

        var recovery = Enumerable.Range(0, last.DayNumber - first.DayNumber + 1).Select(i => first.AddDays(i))
            .Select(d => new PersonalRecovery(d, 54, true, d >= reviewed && !WellRecovered ? 5 : 7)).ToList();
        return new PersonalTrainingData(runs, recovery) { Originals = Originals };
    }

    private static List<ActivitySample> Easy(double km)
    {
        var samples = new List<ActivitySample>();
        for (var t = 0; t * 1000.0 / 420 <= km * 1000; t += 5) samples.Add(new ActivitySample(TimeSpan.FromSeconds(t), t * 1000.0 / 420, null, 140));
        return samples;
    }
}

public sealed class PersonalCoachFactory : StartLineApiFactory
{
    public FakePersonalCoachSettings Coach { get; } = new();

    public FakePersonalTrainingData Data { get; } = new();

    public bool TestPush { get; init; }

    internal PushQueueFailure QueueFailure { get; } = new();

    internal PilotSaveFailure PilotFailure { get; } = new();

    internal CoachPushSender Push { get; } = new();

    protected override IDictionary<string, string?> Settings => !TestPush ? base.Settings : new Dictionary<string, string?>
    {
        ["Push:PublicKey"] = Base64Url.EncodeToString([0x04, .. Enumerable.Repeat((byte)7, 64)]),
        ["Push:PrivateKey"] = Base64Url.EncodeToString([.. Enumerable.Repeat((byte)9, 32)]),
        ["Push:Subject"] = "mailto:reminders@taperday.test",
    };

    internal sealed class PushQueueFailure : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public bool Timeout { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed && eventData.Context!.ChangeTracker.Entries<NotificationDelivery>()
                .Any(e => e.State == EntityState.Added && e.Entity.Kind == NotificationKind.CoachReview))
            {
                Armed = false;
                if (Timeout) throw new TaskCanceledException("Synthetic push queue timeout.", new TimeoutException("Synthetic SQL timeout."));
                throw new InvalidOperationException("Synthetic coach notification queue failure.");
            }
            return ValueTask.FromResult(result);
        }
    }

    internal sealed class CoachPushSender : IPushSender
    {
        public bool Timeout { get; set; }

        public int Attempts { get; private set; }

        public Task<bool> SendAsync(PushAddress device, PushMessage message, CancellationToken cancellationToken)
        {
            Attempts++;
            if (Timeout) throw new TaskCanceledException("Synthetic push request timed out.", new TimeoutException("Synthetic HTTP timeout."));
            return Task.FromResult(true);
        }
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.RemoveAll<IPersonalCoachSettings>();
        services.AddSingleton<IPersonalCoachSettings>(Coach);
        services.RemoveAll<IPersonalTrainingData>();
        services.AddSingleton<IPersonalTrainingData>(Data);
        // The test drives the runner itself, on the test clock.
        var worker = services.Single(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
            && d.ImplementationType?.Name == "PersonalCoachWorker");
        services.Remove(worker);
        if (TestPush)
        {
            services.RemoveAll<IPushSender>();
            services.AddSingleton<IPushSender>(Push);
            services.AddDbContext<StartLineDbContext>(options => options.AddInterceptors(QueueFailure, PilotFailure));
            var reminderWorker = services.Single(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
                && d.ImplementationType?.Name == "ReminderWorker");
            services.Remove(reminderWorker);
        }
    }
}
