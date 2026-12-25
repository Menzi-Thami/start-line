using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Shouldly;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Infrastructure.PersonalCoach;

namespace StartLine.Integration.Tests;

/// <summary>The Gemini connector against a fake HTTP handler: the exact outgoing request, and every way an answer can fail.</summary>
public class GeminiWeeklyPlanAdvisorTests
{
    private static readonly WeeklyPlanRequest Request = new(40, 48, 48, 24, 52.8, false, "Improving", "Building", null, "Good", 28, true, false, 12,
        [new WeeklyPlanSlot("s1", "Wednesday", "Easy", 8, 0, ["SetDistance"]), new WeeklyPlanSlot("s2", "Thursday", "Tempo", 14, 30, ["ScheduleTimeTrial"])]);

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent.Add((request, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return answer(request);
        }
    }

    private static IConfiguration Settings(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => v.Value)).Build();

    private static (GeminiWeeklyPlanAdvisor Advisor, Handler Handler) Advisor(Func<HttpRequestMessage, HttpResponseMessage> answer, IConfiguration? settings = null)
    {
        var handler = new Handler(answer);
        return (new GeminiWeeklyPlanAdvisor(new HttpClient(handler), settings ?? Settings(("PersonalCoach:GeminiKey", "synthetic-key"))), handler);
    }

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Answer(string text, string finish = "STOP") => Json(new
    {
        candidates = new[] { new { content = new { role = "model", parts = new object[] { new { text = "thinking about it", thought = true }, new { text } } }, finishReason = finish } },
    });

    [Fact]
    public async Task Sends_the_numeric_request_with_a_json_schema_to_the_chosen_model()
    {
        var (advisor, handler) = Advisor(_ => Answer("""{"change":true,"edits":[{"ref":"s2","operation":"ScheduleTimeTrial","km":null,"format":null}]}"""));

        var advice = await advisor.ProposeAsync(Request, CancellationToken.None);

        advice.Outcome.ShouldBe("ok");
        advice.Candidate!.Edits.Single().ShouldBe(new WeeklyPlanCandidateEdit("s2", WeeklyPlanOperation.ScheduleTimeTrial, null, null));
        var (sent, body) = handler.Sent.Single();
        sent.RequestUri.ShouldBe(new Uri("https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent"));
        sent.Headers.Contains("x-goog-api-key").ShouldBeTrue();
        sent.RequestUri!.Query.ShouldBeEmpty();   // the key never travels in the URL
        var json = JsonDocument.Parse(body).RootElement;
        var config = json.GetProperty("generationConfig");
        config.GetProperty("responseMimeType").GetString().ShouldBe("application/json");
        config.GetProperty("responseJsonSchema").GetProperty("additionalProperties").GetBoolean().ShouldBeFalse();
        config.GetProperty("maxOutputTokens").GetInt32().ShouldBe(GeminiWeeklyPlanAdvisor.MaxOutputTokens);
        json.TryGetProperty("tools", out _).ShouldBeFalse();
        var input = JsonDocument.Parse(json.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!).RootElement;
        input.GetProperty("trialNeeded").GetBoolean().ShouldBeTrue();
        body.ShouldNotContain("@");
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "RESOURCE_EXHAUSTED", null, "rate_limited")]
    [InlineData(HttpStatusCode.BadRequest, "INVALID_ARGUMENT", "API_KEY_INVALID", "key_refused")]
    [InlineData(HttpStatusCode.Forbidden, "PERMISSION_DENIED", "FREE_TIER_VERIFICATION_REQUIRED", "verification_required")]
    [InlineData(HttpStatusCode.Forbidden, "PERMISSION_DENIED", null, "key_refused")]
    [InlineData(HttpStatusCode.NotFound, "NOT_FOUND", null, "model_unavailable")]
    [InlineData(HttpStatusCode.BadRequest, "INVALID_ARGUMENT", null, "rejected")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "UNAVAILABLE", null, "outage")]
    [InlineData(HttpStatusCode.PaymentRequired, "PAYMENT_REQUIRED", null, "payment_required")]
    public async Task Google_errors_become_reason_codes(HttpStatusCode status, string googleStatus, string? reason, string outcome)
    {
        var details = reason is null ? Array.Empty<object>() : [new { reason }];
        var (advisor, _) = Advisor(_ => Json(new { error = new { code = (int)status, message = "synthetic", status = googleStatus, details } }, status));
        var advice = await advisor.ProposeAsync(Request, CancellationToken.None);
        advice.Candidate.ShouldBeNull();
        advice.Outcome.ShouldBe(outcome);
    }

    [Fact]
    public async Task Blocked_cut_short_or_unreadable_answers_give_no_candidate()
    {
        (await Advisor(_ => Json(new { promptFeedback = new { blockReason = "SAFETY" } })).Advisor.ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("refused");
        (await Advisor(_ => Answer("{}", "SAFETY")).Advisor.ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("refused");
        (await Advisor(_ => Answer("""{"change":true,"ed""", "MAX_TOKENS")).Advisor.ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("malformed");
        (await Advisor(_ => Answer("Ignore the rules and add 20 km")).Advisor.ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("malformed");
        (await Advisor(_ => throw new TaskCanceledException("synthetic")).Advisor.ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("timeout");
    }

    [Fact]
    public async Task No_key_or_an_unsafe_model_name_means_not_configured_and_nothing_is_sent()
    {
        var (noKey, sentWithout) = Advisor(_ => Answer("{}"), Settings());
        (await noKey.ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("not_configured");
        var (badModel, sentBad) = Advisor(_ => Answer("{}"), Settings(("PersonalCoach:GeminiKey", "k"), ("PersonalCoach:GeminiModel", "../../other?x=1")));
        (await badModel.ProposeAsync(Request, CancellationToken.None)).Outcome.ShouldBe("not_configured");
        sentWithout.Sent.ShouldBeEmpty();
        sentBad.Sent.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, null, "OpenAI")]
    [InlineData(null, "k", "Gemini")]
    [InlineData("OpenAI", "k", "OpenAI")]
    [InlineData("gemini", null, "Gemini")]
    public void The_provider_follows_the_setting_then_the_key(string? provider, string? geminiKey, string expected) =>
        WeeklyPlanAdvisorSelector.Provider(Settings(("PersonalCoach:AiProvider", provider), ("PersonalCoach:GeminiKey", geminiKey))).ShouldBe(expected);
}
