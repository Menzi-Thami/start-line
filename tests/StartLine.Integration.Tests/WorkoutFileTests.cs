using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dynastream.Fit;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;
using StartLine.Infrastructure.Workouts;
using FitFile = Dynastream.Fit.File;

namespace StartLine.Integration.Tests;

/// <summary>A planned run downloads as a real .FIT workout that decodes back to the same stages, for its owner only.</summary>
public sealed class WorkoutFileTests(StartLineApiFactory factory) : IClassFixture<StartLineApiFactory>
{
    private static readonly object TenKPlan = new
    {
        distanceKm = 10,
        raceDate = "2027-03-28",
        raceName = "Synthetic 10K",
        goalTime = "00:50:00",
        runDays = new[] { "Tuesday", "Thursday", "Saturday", "Sunday" },
        longRunDay = "Sunday",
        currentWeeklyKm = 30,
        strengthDays = new[] { "Monday" },
    };

    private static Uri Url(string path) => new(path, UriKind.Relative);

    internal sealed record Decoded(FileIdMesg FileId, WorkoutMesg Workout, List<WorkoutStepMesg> Steps);

    internal static Decoded Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var decoder = new Decode();
        decoder.IsFIT(stream).ShouldBeTrue();
        stream.Position = 0;
        decoder.CheckIntegrity(stream).ShouldBeTrue("the file's CRC must check out");
        stream.Position = 0;
        var broadcaster = new MesgBroadcaster();
        FileIdMesg? fileId = null;
        WorkoutMesg? workout = null;
        var steps = new List<WorkoutStepMesg>();
        broadcaster.FileIdMesgEvent += (_, e) => fileId = (FileIdMesg)e.mesg;
        broadcaster.WorkoutMesgEvent += (_, e) => workout = (WorkoutMesg)e.mesg;
        broadcaster.WorkoutStepMesgEvent += (_, e) => steps.Add((WorkoutStepMesg)e.mesg);
        decoder.MesgEvent += broadcaster.OnMesg;
        decoder.MesgDefinitionEvent += broadcaster.OnMesgDefinition;
        decoder.Read(stream).ShouldBeTrue();
        return new Decoded(fileId.ShouldNotBeNull(), workout.ShouldNotBeNull(), steps);
    }

    private static PaceRange Paces(double fastest, double slowest) => new(Pace.FromSecondsPerKilometre(fastest), Pace.FromSecondsPerKilometre(slowest));

    [Fact]
    public void The_tempo_fixture_encodes_and_decodes_to_the_same_workout()
    {
        var easy = Paces(375, 415);
        var session = new PlannedSession(new DateOnly(2026, 12, 8), SessionType.Tempo, "3 × 6 min Tempo", "d", "p", 10, PaceZone.Tempo,
            Steps: new SessionSteps([
                new SessionStep(StepKind.WarmUp, DistanceKm: 2, Zone: PaceZone.Easy, Pace: easy),
                new SessionStep(StepKind.Repeat, Times: 3, Block: new SessionSteps([
                    new SessionStep(StepKind.Run, Duration: TimeSpan.FromSeconds(360), Zone: PaceZone.Tempo, Pace: Paces(300, 315)),
                    new SessionStep(StepKind.Recover, Duration: TimeSpan.FromSeconds(120), Zone: PaceZone.Easy, Pace: easy, Effort: "Easy jog"),
                ])),
                new SessionStep(StepKind.CoolDown, DistanceKm: 3.576, Zone: PaceZone.Easy, Pace: easy),
            ]));
        var workout = StructuredWorkout.From(session).Workout.ShouldNotBeNull();

        var file = Decode(new FitWorkoutFileWriter().Write(workout, new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero)));

        file.FileId.GetType().ShouldBe(FitFile.Workout);
        file.Workout.GetSport().ShouldBe(Sport.Running);
        file.Workout.GetNumValidSteps().ShouldBe((ushort)5);
        file.Workout.GetWktNameAsString().ShouldBe("3 × 6 min Tempo");
        file.Steps.Count.ShouldBe(5);
        file.Steps.Select(s => (int)s.GetMessageIndex()!.Value).ShouldBe([0, 1, 2, 3, 4]);

        var warm = file.Steps[0];
        warm.GetIntensity().ShouldBe(Intensity.Warmup);
        warm.GetDurationType().ShouldBe(WktStepDuration.Distance);
        warm.GetDurationDistance()!.Value.ShouldBe(2000f, 0.01f);
        warm.GetTargetType().ShouldBe(WktStepTarget.Speed);
        warm.GetCustomTargetSpeedLow()!.Value.ShouldBe(2.41f, 0.001f);
        warm.GetCustomTargetSpeedHigh()!.Value.ShouldBe(2.667f, 0.001f);

        var rep = file.Steps[1];
        rep.GetIntensity().ShouldBe(Intensity.Interval);
        rep.GetDurationType().ShouldBe(WktStepDuration.Time);
        rep.GetDurationTime()!.Value.ShouldBe(360f, 0.001f);
        rep.GetCustomTargetSpeedLow()!.Value.ShouldBe(3.175f, 0.001f);
        rep.GetCustomTargetSpeedHigh()!.Value.ShouldBe(3.333f, 0.001f);

        var jog = file.Steps[2];
        jog.GetIntensity().ShouldBe(Intensity.Recovery);
        jog.GetDurationTime()!.Value.ShouldBe(120f, 0.001f);

        var repeat = file.Steps[3];
        repeat.GetDurationType().ShouldBe(WktStepDuration.RepeatUntilStepsCmplt);
        repeat.GetDurationStep().ShouldBe(1u);
        repeat.GetRepeatSteps().ShouldBe(3u);

        var cool = file.Steps[4];
        cool.GetIntensity().ShouldBe(Intensity.Cooldown);
        cool.GetDurationDistance()!.Value.ShouldBe(3576f, 0.01f);
    }

    [Fact]
    public void An_open_recovery_and_a_target_free_climb_survive_the_round_trip()
    {
        var session = new PlannedSession(new DateOnly(2026, 12, 8), SessionType.Hills, "Hill repeats", "d", "p", 8, PaceZone.Interval,
            Steps: new SessionSteps([
                new SessionStep(StepKind.Repeat, Times: 8, Block: new SessionSteps([
                    new SessionStep(StepKind.Run, Duration: TimeSpan.FromSeconds(60), Zone: PaceZone.Interval, Effort: "Uphill, hard but controlled"),
                    new SessionStep(StepKind.Recover, Effort: "Jog back down"),
                ])),
            ]));

        var file = Decode(new FitWorkoutFileWriter().Write(StructuredWorkout.From(session).Workout!, DateTimeOffset.UnixEpoch.AddYears(40)));

        file.Steps[0].GetTargetType().ShouldBe(WktStepTarget.Open);
        file.Steps[0].GetNotesAsString().ShouldBe("Uphill, hard but controlled");
        file.Steps[1].GetDurationType().ShouldBe(WktStepDuration.Open);
        file.Steps[2].GetDurationStep().ShouldBe(0u);
        file.Steps[2].GetRepeatSteps().ShouldBe(8u);
    }

    private async Task<(HttpClient Client, Guid PlanId, JsonElement Plan)> RunnerWithPlan()
    {
        var client = factory.CreateClient().As(Guid.NewGuid().ToString());
        (await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "Synthetic runner", timeZone = "Africa/Johannesburg", units = "Kilometres", weeklyEmails = false, acceptPrivacyNotice = true }))
            .EnsureSuccessStatusCode();
        var saved = await client.PostAsJsonAsync(Url("/api/v1/me/plans"), new { plan = TenKPlan, replaceCurrent = true });
        saved.EnsureSuccessStatusCode();
        var json = JsonDocument.Parse(await saved.Content.ReadAsStringAsync()).RootElement;
        var id = json.GetProperty("id").GetGuid();
        var plan = JsonDocument.Parse(await client.GetStringAsync(Url($"/api/v1/me/plans/{id}"))).RootElement.GetProperty("plan");
        return (client, id, plan);
    }

    private static IEnumerable<JsonElement> Sessions(JsonElement plan) =>
        plan.GetProperty("weeks").EnumerateArray().SelectMany(w => w.GetProperty("sessions").EnumerateArray());

    private static int FitSteps(JsonElement steps) => steps.EnumerateArray().Sum(s =>
        s.GetProperty("kind").GetString() == "Repeat" ? s.GetProperty("steps").GetArrayLength() + 1 : 1);

    [Fact]
    public async Task The_owner_downloads_any_run_of_their_plan_and_it_matches_what_the_plan_shows()
    {
        var (client, id, plan) = await RunnerWithPlan();
        var session = Sessions(plan).First(s => s.GetProperty("steps").EnumerateArray().Any(step => step.GetProperty("kind").GetString() == "Repeat"));
        var (date, type) = (session.GetProperty("date").GetString(), session.GetProperty("type").GetString());

        var response = await client.GetAsync(Url($"/api/v1/me/plans/{id}/sessions/{date}/{type}/workout.fit"));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/vnd.ant.fit");
        response.Content.Headers.ContentDisposition!.FileName!.Trim('"').ShouldBe($"taperday-{date}-{type!.ToLowerInvariant()}.fit");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var file = Decode(await response.Content.ReadAsByteArrayAsync());
        file.Steps.Count.ShouldBe(FitSteps(session.GetProperty("steps")));
        file.Workout.GetWktNameAsString().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Another_runner_and_a_signed_out_caller_get_nothing()
    {
        var (_, id, plan) = await RunnerWithPlan();
        var session = Sessions(plan).First(s => s.GetProperty("type").GetString() != "Strength");
        var path = $"/api/v1/me/plans/{id}/sessions/{session.GetProperty("date").GetString()}/{session.GetProperty("type").GetString()}/workout.fit";
        var (stranger, _, _) = await RunnerWithPlan();

        (await stranger.GetAsync(Url(path))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await factory.CreateClient().GetAsync(Url(path))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Strength_and_dates_without_a_run_are_refused_plainly()
    {
        var (client, id, plan) = await RunnerWithPlan();
        var strength = Sessions(plan).First(s => s.GetProperty("type").GetString() == "Strength");

        var refused = await client.GetAsync(Url($"/api/v1/me/plans/{id}/sessions/{strength.GetProperty("date").GetString()}/Strength/workout.fit"));
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).ShouldContain("Only running sessions");

        (await client.GetAsync(Url($"/api/v1/me/plans/{id}/sessions/2020-01-01/Easy/workout.fit"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Sending_to_Garmin_is_reported_off_with_its_reason_and_the_file_stays_available()
    {
        var (client, _, _) = await RunnerWithPlan();

        var delivery = JsonDocument.Parse(await client.GetStringAsync(Url("/api/v1/me/workout-delivery"))).RootElement;

        delivery.GetProperty("fileDownload").GetBoolean().ShouldBeTrue();
        delivery.GetProperty("garminLive").GetBoolean().ShouldBeFalse();
        delivery.GetProperty("garminReason").GetString().ShouldBe(GarminTrainingProvider.NotApprovedReason);
    }
}
