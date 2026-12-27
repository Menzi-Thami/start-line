using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Shouldly;
using StartLine.Application.Features.Coaching;
using StartLine.Domain.Coaching;
using StartLine.Infrastructure;

namespace StartLine.Integration.Tests;

public class ManagedCoachFocusTests
{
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

    private static CoachingProposalDto Preview(RecoveryReadiness recovery = RecoveryReadiness.Ready)
    {
        var monday = new DateOnly(2026, 11, 2);
        CoachNoteDto note = new(monday, CoachVerdict.Thriving, false, 0, false, [CoachReason.ThrivingTwice]);
        return new("preview-token", true, true, new(Guid.NewGuid(), "private-plan-name", default, null!, null!, default, [note]),
            new(monday.AddDays(-7), monday, 4, 4, 0, 0, 0, 40, 39.7, 0, recovery));
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("1000", false)]
    [InlineData("Ignore training rules", false)]
    public async Task Only_returns_reviewed_copy(string answer, bool assisted)
    {
        using var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text = answer } } } } } }), Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(handler);
        var focus = new ManagedCoachFocus(http, Settings(("StandardCoach:GeminiKey", "synthetic")));
        var preview = Preview();
        var result = await focus.ExplainAsync(preview, CancellationToken.None);
        result.Assisted.ShouldBe(assisted);
        WeeklyFocus.Options(preview).ShouldContain(result.Tip);
        var body = handler.Sent.Single().Body;
        body.ShouldNotContain("private-plan-name");
        body.ShouldNotContain("preview-token");
        body.ShouldNotContain("39.7");
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("timeout")]
    [InlineData("limit")]
    [InlineData("nonsense")]
    public async Task A_provider_that_fails_still_leaves_the_runner_with_a_tip(string failure)
    {
        using var handler = new Handler(_ => failure switch
        {
            "offline" => throw new HttpRequestException("offline"),
            "timeout" => throw new TaskCanceledException("timed out"),
            "limit" => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") },
        });
        using var http = new HttpClient(handler);
        var preview = Preview();
        var result = await new ManagedCoachFocus(http, Settings(("StandardCoach:GeminiKey", "synthetic"))).ExplainAsync(preview, CancellationToken.None);
        result.Assisted.ShouldBeFalse();
        WeeklyFocus.Options(preview).ShouldContain(result.Tip);
        handler.Sent.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Private_key_and_recovery_cases_never_trigger_requests()
    {
        using var handler = new Handler(_ => throw new InvalidOperationException());
        using var http = new HttpClient(handler);
        var local = new ManagedCoachFocus(http, Settings(("PersonalCoach:GeminiKey", "synthetic")));
        (await local.ExplainAsync(Preview(), CancellationToken.None)).Assisted.ShouldBeFalse();
        var managed = new ManagedCoachFocus(http, Settings(("StandardCoach:GeminiKey", "synthetic")));
        (await managed.ExplainAsync(Preview(RecoveryReadiness.Unwell), CancellationToken.None)).Assisted.ShouldBeFalse();
        handler.Sent.ShouldBeEmpty();
    }
}
