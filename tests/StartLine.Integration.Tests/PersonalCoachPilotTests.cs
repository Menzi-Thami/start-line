using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Domain.Coaching;
using StartLine.Domain.Notifications;
using StartLine.Domain.Plans;
using StartLine.Infrastructure.Persistence;
using StartLine.Infrastructure.PrivateCoachPilot;

namespace StartLine.Integration.Tests;

/// <summary>
/// The private pilot owner through the real weekly entry point: the coach saves its review and its suggestion, sends its
/// push, and never changes the plan itself, whatever the pilot's consent. Synthetic runner, synthetic watch data, disposable database.
/// </summary>
[Collection(RemindersInSeries.Name)]
public class PersonalCoachPilotTests
{
    private static readonly DateTimeOffset MondayMorning = new(2026, 10, 19, 7, 0, 0, TimeSpan.Zero);
    private static string Url(string path) => "https://localhost" + path;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue(body);
        return JsonDocument.Parse(body).RootElement;
    }

    private sealed record Owner(HttpClient Client, Guid RunnerId, Guid PlanId);

    private static async Task<Owner> PilotOwner(PersonalCoachFactory factory, bool autoEase = true, bool pilotIsSomeoneElse = false)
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
        var pilot = factory.Services.GetRequiredService<IOptions<PrivateCoachPilotOptions>>().Value;
        pilot.Enabled = true;
        pilot.RunnerId = runnerId;
        if (autoEase)
        {
            // Simulate a consent row saved before suggestion-only mode; it must never enable a background write.
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
            (await db.SavedPlans.SingleAsync(p => p.Id == activated.GetProperty("planId").GetGuid())).SetPilotConsent(false, true);
            await db.SaveChangesAsync();
        }
        if (pilotIsSomeoneElse) pilot.RunnerId = Guid.NewGuid();
        factory.Coach.RunnerId = runnerId;
        factory.Time.SetUtcNow(MondayMorning);
        (await client.TurnOn(RemindersFactory.NewEndpoint())).EnsureSuccessStatusCode();
        return new(client, runnerId, activated.GetProperty("planId").GetGuid());
    }

    private static async Task<bool> RunDue(PersonalCoachFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPersonalCoach>().RunDueAsync(factory.Time.GetUtcNow(), default);
    }

    private sealed record State(PersonalCoachWeek Review, SavedPlan Plan, int Pushes);

    private static async Task<State> Read(PersonalCoachFactory factory, Owner owner)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StartLineDbContext>();
        var review = await db.PersonalCoachWeeks.AsNoTracking().SingleAsync(w => w.RunnerId == owner.RunnerId);
        var plan = await db.SavedPlans.AsNoTracking().SingleAsync(p => p.Id == owner.PlanId);
        var devices = db.PushSubscriptions.Where(d => d.RunnerId == owner.RunnerId).Select(d => d.Id);
        var pushes = await db.NotificationDeliveries.CountAsync(d => devices.Contains(d.DeviceId) && d.Kind == NotificationKind.CoachReview);
        return new(review, plan, pushes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_weekly_review_only_suggests_even_with_easing_consent_and_retries_add_nothing(bool autoEase)
    {
        await using var factory = new PersonalCoachFactory { TestPush = true };
        var owner = await PilotOwner(factory, autoEase);
        var reads = 0;
        factory.Data.BeforeRead = () => { Interlocked.Increment(ref reads); return Task.CompletedTask; };

        (await RunDue(factory)).ShouldBeTrue();

        var state = await Read(factory, owner);
        state.Review.Status.ShouldBe(PersonalCoachWeekStatus.Done);
        state.Review.Review!.Verdict.ShouldBe(PersonalVerdict.Ease);
        state.Review.Review.Change.Kind.ShouldBe(CoachChangeKind.LighterWeek);
        state.Review.Review.Suggestion.ShouldBe(CoachSuggestionStatus.Pending);
        state.Plan.PrescriptionChanges.ShouldBeEmpty();
        state.Plan.PilotRevisions.ShouldBeEmpty();
        state.Pushes.ShouldBe(1);

        factory.Time.Advance(TimeSpan.FromMinutes(15));
        (await RunDue(factory)).ShouldBeFalse();
        (await RunDue(factory)).ShouldBeFalse();
        reads.ShouldBe(1);
        var after = await Read(factory, owner);
        after.Plan.PilotRevisions.ShouldBeEmpty();
        after.Plan.PrescriptionChanges.ShouldBeEmpty();
        after.Pushes.ShouldBe(1);
    }

    [Fact]
    public async Task A_pilot_pointed_at_another_runner_leaves_the_weekly_coach_suggesting_as_usual()
    {
        await using var factory = new PersonalCoachFactory { TestPush = true };
        var owner = await PilotOwner(factory, pilotIsSomeoneElse: true);

        (await RunDue(factory)).ShouldBeTrue();

        var state = await Read(factory, owner);
        state.Review.Review!.Change.Kind.ShouldBe(CoachChangeKind.LighterWeek);
        state.Review.Review.Suggestion.ShouldBe(CoachSuggestionStatus.Pending);
        state.Plan.PrescriptionChanges.ShouldBeEmpty();
        state.Plan.PilotRevisions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Missing_watch_data_saves_no_review_and_starts_no_pilot_change()
    {
        await using var factory = new PersonalCoachFactory { TestPush = true };
        var owner = await PilotOwner(factory);
        factory.Data.Down = true;

        (await RunDue(factory)).ShouldBeFalse();

        var state = await Read(factory, owner);
        state.Review.Status.ShouldBe(PersonalCoachWeekStatus.Failed);
        state.Plan.PilotRevisions.ShouldBeEmpty();
        state.Pushes.ShouldBe(0);
    }
}

/// <summary>Fails the next save that records a pilot revision, after the weekly review and its push are saved.</summary>
internal sealed class PilotSaveFailure : SaveChangesInterceptor
{
    public bool Armed { get; set; }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (!Armed) return ValueTask.FromResult(result);
        var tracker = eventData.Context!.ChangeTracker;
        tracker.DetectChanges();
        if (tracker.Entries<SavedPlan>().Any(e => e.State == EntityState.Modified && e.Property(p => p.PilotRevisions).IsModified))
        {
            Armed = false;
            throw new InvalidOperationException("Synthetic private pilot save failure.");
        }
        return ValueTask.FromResult(result);
    }
}
