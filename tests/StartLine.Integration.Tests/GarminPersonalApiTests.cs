using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Activities;
using StartLine.Domain.Activities;
using StartLine.Infrastructure.PersonalCoach;

namespace StartLine.Integration.Tests;

public sealed class GarminPersonalApiTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 19, 7, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 10, 18);

    private sealed class Canned(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class FileReader : IActivityFileReader
    {
        public ActivityRecording Read(Stream file) => file.ReadByte() == 1
            ? new ActivityRecording(Now, ActivityKind.Run, [new ActivitySample(TimeSpan.FromSeconds(5), 20)], DeviceTotals.None)
            : throw new ValidationException(new Dictionary<string, string[]> { ["file"] = ["Not a recording."] });
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static GarminPersonalApi Api(HttpClient http) => new(http, Options.Create(new PersonalCoachOptions
    {
        GarminApiKey = Guid.NewGuid().ToString(),
        GarminBaseUrl = new Uri("https://garmin.test"),
    }), new FileReader(), new FakeTimeProvider(Now));

    private static HttpResponseMessage Response(HttpRequestMessage request, HttpStatusCode fileStatus, byte? marker, bool missingList = false) =>
        request.RequestUri!.AbsolutePath switch
        {
            GarminPersonalApi.TokenPath => Ok("header." + Convert.ToBase64String(Encoding.UTF8.GetBytes(
                "{\"exp\":" + Now.AddDays(1).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) + "}")) + ".signature"),
            "/activitylist-service/activities/search/activities" => missingList ? new(HttpStatusCode.NotFound) : Ok("""
                [
                  {"activityId":41,"startTimeLocal":"2026-10-18T06:00:00","distance":7200,"activityTrainingLoad":84,"activityType":{"typeKey":"running"}},
                  {"activityId":42,"startTimeLocal":"2026-10-18T07:00:00","distance":4500,"activityTrainingLoad":50,"activityType":{"typeKey":"running"}},
                  {"activityId":43,"startTimeLocal":"2026-10-18T18:00:00","duration":3780,"activityType":{"typeKey":"strength_training"}}
                ]
                """),
            "/download-service/files/activity/41" => new(fileStatus) { Content = new ByteArrayContent(marker is { } b ? [b] : []) },
            "/download-service/files/activity/42" => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) },
            "/usersummary-service/v2/dailysummaries" => Ok("""{"data":[{"calendarDate":"2026-10-18","heartRate":{"restingValue":52}}]}"""),
            "/hrv-service/hrv/daily/2026-10-18/2026-10-18" => Ok("{}"),
            "/sleep-service/sleep/dailySleepSummariesByDate" => Ok("[]"),
            _ => throw new InvalidOperationException("Unexpected Garmin endpoint."),
        };

    [Theory]
    [InlineData(HttpStatusCode.NotFound, null)]
    [InlineData(HttpStatusCode.Gone, null)]
    [InlineData(HttpStatusCode.NoContent, null)]
    [InlineData(HttpStatusCode.OK, null)]
    [InlineData(HttpStatusCode.OK, (byte)2)]
    public async Task An_unavailable_original_keeps_its_summary_and_does_not_stop_other_runs_or_recovery(HttpStatusCode status, byte? marker)
    {
        using var http = new HttpClient(new Canned(request => Response(request, status, marker)));
        var data = await Api(http).ReadAsync(Day, Day, CancellationToken.None);

        data.Runs.Count.ShouldBe(2);
        data.Gym.Single().ShouldBe(new StartLine.Domain.Coaching.PersonalGymSession(Day, 63));   // never downloaded: only its day and length
        data.Runs[0].Date.ShouldBe(Day);
        data.Runs[0].Kilometres.ShouldBe(7.2);
        data.Runs[0].TrainingLoad.ShouldBe(84);
        data.Runs[0].Samples.ShouldBeEmpty();
        data.Runs[1].Samples.Count.ShouldBe(1);
        data.Originals.Single().StartedAt.ShouldBe(Now);
        data.Recovery.Single().RestingHeartRate.ShouldBe(52);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Provider_and_auth_errors_are_not_treated_as_a_missing_recording(HttpStatusCode status)
    {
        using var http = new HttpClient(new Canned(request => Response(request, status, null)));
        var error = await Should.ThrowAsync<HttpRequestException>(() => Api(http).ReadAsync(Day, Day, CancellationToken.None));
        error.StatusCode.ShouldBe(status);
    }

    [Fact]
    public async Task A_missing_activity_list_is_not_treated_as_an_empty_week()
    {
        using var http = new HttpClient(new Canned(request => Response(request, HttpStatusCode.OK, null, missingList: true)));
        var error = await Should.ThrowAsync<HttpRequestException>(() => Api(http).ReadAsync(Day, Day, CancellationToken.None));
        error.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
