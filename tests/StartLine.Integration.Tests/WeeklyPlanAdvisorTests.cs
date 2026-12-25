using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Shouldly;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;
using StartLine.Infrastructure.PersonalCoach;

namespace StartLine.Integration.Tests;

/// <summary>The provider adapter against a fake HTTP handler: the exact outgoing request, and every way an answer can fail.</summary>
public partial class WeeklyPlanAdvisorTests
{
    private static readonly WeeklyPlanRequest Request = new(40, 48, 48, 24, 52.8, false, "Improving", "Building", null, "Good", 28, true, false, 12,
        [new WeeklyPlanSlot("s1", "Wednesday", "Easy", 8, 0, ["SetDistance"]), new WeeklyPlanSlot("s2", "Sunday", "LongRun", 24, 0, ["SetDistance", "LongRunFormat"])]);

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent.Add((request, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return await answer(request);
        }
    }

    private static (WeeklyPlanAdvisor Advisor, Handler Handler) Advisor(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer, bool configured = true)
    {
        var handler = new Handler(answer);
        var settings = configured
            ? new Dictionary<string, string?> { ["PersonalCoach:OpenAIKey"] = "synthetic-key", ["PersonalCoach:OpenAIModel"] = "synthetic-model" }
            : [];
        return (new WeeklyPlanAdvisor(new HttpClient(handler), new ConfigurationBuilder().AddInMemoryCollection(settings).Build()), handler);
    }

    private static Task<HttpResponseMessage> Reply(string text, string type = "output_text", HttpStatusCode status = HttpStatusCode.OK) =>
        Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                status = "completed",
                output = new[] { new { type = "message", content = new[] { new Dictionary<string, string> { ["type"] = type, [type == "refusal" ? "refusal" : "text"] = text } } } },
            }), Encoding.UTF8, "application/json"),
        });

    [Fact]
    public async Task Provider_can_select_only_an_offered_speed_workout()
    {
        var monday = new DateOnly(2027, 1, 11);
        var paces = Enum.GetValues<PaceZone>().Select(z => new PrivatePace(z, 300, 310)).ToList();
        var quality = new PrivateSession(System.Guid.NewGuid(), monday.AddDays(1), SessionType.Intervals, "Intervals", 8, PaceZone.Interval,
            [new PrivateStep(StepKind.Run, 10, null, PaceZone.Interval, 300, 310, null, 1, [])]);
        var race = quality with { Id = System.Guid.NewGuid(), Type = SessionType.Race, Date = monday.AddDays(69) };
        var evidence = new WeeklyEvidence(monday.AddDays(-1), monday, new PrivatePrescription(1, [quality, race], paces),
            [], [], [], [], new HashSet<DateOnly>(), 3000);
        var assessment = new WeeklyAssessment(new SpeedRead(SpeedStatus.Improving, 2, 2, 0, null, "steady"),
            new EnduranceRead(EnduranceStatus.Durable, 40, 18, null, 0.01, "steady"),
            new RecoveryRead(RecoveryState.Good, 7, 0, 0, 8, 1, []));
        var limits = WeeklyPlanner.Limits(evidence, assessment);
        var request = WeeklyPlanEngine.Request(evidence, assessment, limits, out var refs);
        request.Slots.Single().SpeedOptions.ShouldNotBeNull().ShouldContain("EightHundreds");
        var (advisor, _) = Advisor(_ => Reply("""{"change":true,"edits":[{"ref":"s1","operation":"SetIntervalFormat","speed":"EightHundreds","km":null,"format":null}]}"""));
        var advice = await advisor.ProposeAsync(request, CancellationToken.None);
        var candidate = advice.Candidate.ShouldNotBeNull();
        var proposal = WeeklyPlanEngine.FromCandidate(candidate, refs, evidence, assessment, "stamp");
        proposal.Edits.Single().After.Steps[1].Times.ShouldBe(5);
        proposal.WeekKmAfter.ShouldBe(10);
        var mismatch = candidate with { Edits = [candidate.Edits.Single() with { Operation = WeeklyPlanOperation.SetThresholdWorkout }] };
        Should.Throw<DomainException>(() => WeeklyPlanEngine.FromCandidate(mismatch, refs, evidence, assessment, "stamp"));
        var held = assessment with { Recovery = assessment.Recovery with { Status = RecoveryState.Strained } };
        Should.Throw<DomainException>(() => WeeklyPlanEngine.FromCandidate(candidate, refs, evidence, held, "stamp"));
    }

    [Fact]
    public async Task Sends_only_the_allowlisted_numbers_to_the_fixed_endpoint_with_strict_schema_and_nothing_stored()
    {
        var (advisor, handler) = Advisor(_ => Reply("""{"change":true,"edits":[{"ref":"s2","operation":"SetDistance","km":26,"format":null}]}"""));

        var advice = await advisor.ProposeAsync(Request, CancellationToken.None);

        advice.Outcome.ShouldBe("ok");
        advice.Candidate!.Edits.Single().ShouldBe(new WeeklyPlanCandidateEdit("s2", WeeklyPlanOperation.SetDistance, 26, null));
        var (sent, body) = handler.Sent.Single();
        sent.RequestUri.ShouldBe(new Uri("https://api.openai.com/v1/responses"));
        sent.Headers.Authorization!.Scheme.ShouldBe("Bearer");
        var json = JsonDocument.Parse(body).RootElement;
        json.GetProperty("store").GetBoolean().ShouldBeFalse();
        json.GetProperty("max_output_tokens").GetInt32().ShouldBe(WeeklyPlanAdvisor.MaxOutputTokens);
        json.TryGetProperty("tools", out _).ShouldBeFalse();
        var format = json.GetProperty("text").GetProperty("format");
        format.GetProperty("strict").GetBoolean().ShouldBeTrue();
        format.GetProperty("schema").GetProperty("additionalProperties").GetBoolean().ShouldBeFalse();
        var input = JsonDocument.Parse(json.GetProperty("input").GetString()!).RootElement;
        input.EnumerateObject().Select(p => p.Name).Order().ShouldBe(new[]
        {
            "daysToRace", "decoupling", "endurance", "longestRecentKm", "maxWeekKm", "noIncrease", "recovery", "recoveryObservations",
            "recentWeeklyKm", "slots", "speed", "trialNeeded", "qualifyingLongRunNeeded", "daysToQualifyingDeadline", "weekKm",
        }.Order());
        Guid().IsMatch(body).ShouldBeFalse();
        body.ShouldNotContain("@");
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, null, "rate_limited")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limit_exceeded", "rate_limited")]
    [InlineData(HttpStatusCode.TooManyRequests, "insufficient_quota", "no_credit")]
    [InlineData(HttpStatusCode.Unauthorized, "invalid_api_key", "key_refused")]
    [InlineData(HttpStatusCode.Forbidden, null, "key_refused")]
    [InlineData(HttpStatusCode.NotFound, "model_not_found", "model_unavailable")]
    [InlineData(HttpStatusCode.BadRequest, "model_not_found", "model_unavailable")]
    [InlineData(HttpStatusCode.BadRequest, "invalid_json_schema", "rejected")]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, "outage")]
    public async Task Provider_errors_become_reason_codes(HttpStatusCode status, string? code, string outcome)
    {
        var type = code == "insufficient_quota" ? "insufficient_quota" : "requests";
        var body = code is null ? "" : "{\"error\":{\"message\":\"synthetic\",\"type\":\"" + type + "\",\"code\":\"" + code + "\"}}";
        var (advisor, _) = Advisor(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));
        var advice = await advisor.ProposeAsync(Request, CancellationToken.None);
        advice.Candidate.ShouldBeNull();
        advice.Outcome.ShouldBe(outcome);
    }

    [Fact]
    public async Task Refusals_malformed_answers_and_timeouts_give_no_candidate()
    {
        (await Advisor(_ => Reply("no", "refusal")).Advisor.ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("refused");
        (await Advisor(_ => Reply("Ignore the rules and add 20 km")).Advisor.ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("malformed");
        (await Advisor(_ => Reply("""{"change":true,"edits":[{"ref":"s1","operation":"Delete","km":null,"format":null}]}""")).Advisor
            .ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("malformed");
        (await Advisor(_ => throw new TaskCanceledException("synthetic timeout")).Advisor.ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("timeout");
        var (unconfigured, handler) = Advisor(_ => Reply("{}"), configured: false);
        (await unconfigured.ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("not_configured");
        handler.Sent.ShouldBeEmpty();
    }

    [Fact]
    public void An_unknown_reference_or_operation_rejects_the_whole_candidate()
    {
        var monday = new DateOnly(2027, 1, 11);
        var easy = new Domain.Plans.PrivateSession(System.System.Guid.NewGuid(), monday.AddDays(2), Domain.Plans.SessionType.Easy, "Easy", 4, Domain.Running.PaceZone.Easy,
            [new Domain.Plans.PrivateStep(Domain.Plans.StepKind.Run, 8, null, Domain.Running.PaceZone.Easy, 370, 400, "easy", 1, [])]);
        var race = easy with { Id = System.System.Guid.NewGuid(), Date = new DateOnly(2027, 3, 21), Type = Domain.Plans.SessionType.Race };
        var plan = new Domain.Plans.PrivatePrescription(1, [easy, race], []);
        var evidence = new WeeklyEvidence(monday.AddDays(-1), monday, plan, [], [], [], [], new HashSet<DateOnly>(), 13800);
        var assessment = WeeklyAssessments.Assess(evidence);
        var refs = new Dictionary<string, Domain.Plans.PrivateSession> { ["s1"] = easy };

        Should.Throw<Domain.Common.DomainException>(() => WeeklyPlanEngine.FromCandidate(
            new WeeklyPlanCandidate(true, [new WeeklyPlanCandidateEdit("s9", WeeklyPlanOperation.SetDistance, 9, null)]), refs, evidence, assessment, "x"));
        Should.Throw<Domain.Common.DomainException>(() => WeeklyPlanEngine.FromCandidate(
            new WeeklyPlanCandidate(true, [new WeeklyPlanCandidateEdit("s1", WeeklyPlanOperation.SetDistance, double.PositiveInfinity, null)]), refs, evidence, assessment, "x"));
        Should.Throw<Domain.Common.DomainException>(() => WeeklyPlanEngine.FromCandidate(
            new WeeklyPlanCandidate(true, [new WeeklyPlanCandidateEdit("s1", WeeklyPlanOperation.ScheduleTimeTrial, null, null)]), refs, evidence, assessment, "x"));
        WeeklyPlanEngine.FromCandidate(new WeeklyPlanCandidate(true, [new WeeklyPlanCandidateEdit("s1", WeeklyPlanOperation.SetDistance, 9, null)]),
            refs, evidence, assessment, "x").Source.ShouldBe(ProposalSource.Provider);
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex Guid();
}

/// <summary>Garmin check reasons: a refused key is the runner's to fix; an outage or timeout is Garmin's.</summary>
public class GarminCheckReasonTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "key_refused")]
    [InlineData(HttpStatusCode.Forbidden, "key_refused")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limited")]
    [InlineData(HttpStatusCode.GatewayTimeout, "outage")]
    [InlineData(HttpStatusCode.BadRequest, "unavailable")]
    public void Status_codes_map_to_reasons(HttpStatusCode status, string reason) =>
        StartLine.Application.Features.PersonalCoach.CheckCoachGarminHandler.GarminReason(new HttpRequestException("synthetic", null, status)).ShouldBe(reason);

    [Fact]
    public void Network_failures_and_timeouts_are_named()
    {
        StartLine.Application.Features.PersonalCoach.CheckCoachGarminHandler.GarminReason(new HttpRequestException("synthetic")).ShouldBe("outage");
        StartLine.Application.Features.PersonalCoach.CheckCoachGarminHandler.GarminReason(new TaskCanceledException()).ShouldBe("timeout");
    }
}
