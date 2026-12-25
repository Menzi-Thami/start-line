using System.Net;
using System.Net.Http.Json;
using Shouldly;
using StartLine.Application.Common.Exceptions;
using StartLine.Domain.Plans;

namespace StartLine.Integration.Tests;

/// <summary>The owner pilot and its MCP tools read the weekly coach's verdict and never contradict its holds.</summary>
public partial class PrivateCoachPilotTests
{
    [Fact]
    public async Task Pilot_and_MCP_see_the_weekly_coach_and_cannot_quicken_paces_during_its_hold()
    {
        await using var factory = new PilotFactory(); var owner = await SignedUp(factory); factory.Allow(owner.RunnerId);
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
        await Json(await Consent(owner.Client, true));
        await Json(await Benchmark(owner.Client));
        var benchmark = (await Context(owner.Client)).GetProperty("benchmarks")[0].GetProperty("id").GetGuid();

        var context = await Context(owner.Client);
        var weekly = context.GetProperty("weeklyCoach");
        weekly.GetProperty("increasesPaused").GetBoolean().ShouldBeFalse();
        weekly.GetProperty("recommendation").GetString().ShouldBe("None");
        (await Preview(owner.Client, "CalibratePaces", paceShiftSeconds: 8, benchmarkId: benchmark)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await owner.Client.PutAsJsonAsync(Url($"{Plans}/{owner.PlanId}/check-ins/2026-10-11/LongRun"),
            new { status = "Done", effort = 5, pain = "ChangedRunning", painArea = "Calf" })).EnsureSuccessStatusCode();

        context = await Context(owner.Client);
        context.GetProperty("weeklyCoach").GetProperty("increasesPaused").GetBoolean().ShouldBeTrue();
        context.GetProperty("weeklyCoach").GetProperty("verdict").GetString().ShouldBe("Hold");
        var held = await Preview(owner.Client, "CalibratePaces", paceShiftSeconds: 8, benchmarkId: benchmark);
        held.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await held.Content.ReadAsStringAsync()).ShouldContain("weekly_coach_hold");
        var assistant = await AsAssistant(factory, owner, p => p.ReadContextAsync(true, default));
        assistant.WeeklyCoach.ShouldNotBeNull().IncreasesPaused.ShouldBeTrue();
        await Should.ThrowAsync<ConflictException>(() => AsAssistant(factory, owner,
            p => p.PreviewAsync(new(PilotChangeKind.CalibratePaces, "Synthetic pace evidence", PaceShiftSeconds: 8, BenchmarkId: benchmark), true, default)));
        (await Preview(owner.Client, "EaseWeek")).StatusCode.ShouldBe(HttpStatusCode.OK);   // easing stays allowed
    }
}
