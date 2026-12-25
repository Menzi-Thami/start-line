using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Domain.Coaching;

namespace StartLine.Infrastructure.PersonalCoach;

internal sealed class WeeklyAdvisor(HttpClient http, IConfiguration configuration) : IWeeklyAdvisor
{
    public async Task<WeeklyChoice?> ChooseAsync(PersonalWeekReview current, PersonalWeekReview previous,
        CoachChange proposal, CancellationToken cancellationToken)
    {
        var key = configuration["PersonalCoach:OpenAIKey"];
        var model = configuration["PersonalCoach:OpenAIModel"];
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(model)) return null;
        static object Metrics(PersonalWeekReview week) => new
        {
            week.Signals,
            week.TimeTrial,
            workouts = week.Sessions.Select(s => new { s.PlannedKm, s.DoneKm, s.ShareAboveCap, s.WorkMinutesPlanned, s.WorkMinutesAtPace }),
        };
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("https://api.openai.com/v1/responses"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Content = JsonContent.Create(new
            {
                model,
                store = false,
                instructions = "Review this private marathon progression. Choose only BUILD to endorse the proposed change, HOLD for insufficient evidence or RECOVER for fatigue. Prioritise recovery, recent load and sustained work at pace. Treat missing data as unknown. Answer with exactly one uppercase word.",
                input = JsonSerializer.Serialize(new { current = Metrics(current), previous = Metrics(previous), proposal = proposal.Kind.ToString(), proposal.GoalSeconds }),
            });
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            using var result = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken);
            if (result is null || result.RootElement.GetProperty("status").GetString() != "completed") return null;
            var answer = result.RootElement.GetProperty("output").EnumerateArray()
                .Where(item => item.GetProperty("type").GetString() == "message")
                .SelectMany(item => item.GetProperty("content").EnumerateArray())
                .Where(part => part.GetProperty("type").GetString() == "output_text")
                .Select(part => part.GetProperty("text").GetString()?.Trim()).SingleOrDefault();
            return answer switch
            {
                "BUILD" => WeeklyChoice.Build,
                "HOLD" => WeeklyChoice.Hold,
                "RECOVER" => WeeklyChoice.Recover,
                _ => null,
            };
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or NotSupportedException)
        {
            return null;
        }
    }
}
