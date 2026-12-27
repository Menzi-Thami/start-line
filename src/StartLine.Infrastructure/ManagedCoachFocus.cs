using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StartLine.Application.Features.Coaching;

namespace StartLine.Infrastructure;

internal sealed class ManagedCoachFocus(HttpClient http, IConfiguration configuration) : ICoachFocus
{
    public bool UsesProvider => !string.IsNullOrWhiteSpace(configuration["StandardCoach:GeminiKey"]);

    public async Task<CoachFocusDto> ExplainAsync(CoachingProposalDto proposal, CancellationToken cancellationToken)
    {
        var options = WeeklyFocus.Options(proposal);
        var fallback = new CoachFocusDto(options.LastOrDefault() ?? "Review this week again for an up-to-date suggestion.", false);
        var key = configuration["StandardCoach:GeminiKey"];
        if (options.Length < 2 || string.IsNullOrWhiteSpace(key) || proposal.Review is not { } week) return fallback;

        // Only broad categories and approved copy leave the server. Never forward a runner's text or identifiers.
        var context = new
        {
            interrupted = week.Skipped > 0,
            modified = week.Substitutions > 0,
            volume = week.ReportedKm < week.PlannedKm * 0.9 ? "below" : week.ReportedKm > week.PlannedKm * 1.1 ? "above" : "near",
            choices = options
        };
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                new Uri(PersonalCoach.GeminiWeeklyPlanAdvisor.Host + PersonalCoach.GeminiWeeklyPlanAdvisor.DefaultModel + ":generateContent"));
            request.Headers.Add("x-goog-api-key", key);
            request.Content = JsonContent.Create(new
            {
                contents = new[] { new { parts = new[] { new { text = "Choose the single most useful running tip for this week. Prioritise consistency after interruptions and managing load above plan. Return only its zero-based integer index. " + JsonSerializer.Serialize(context) } } } },
                generationConfig = new { temperature = 0, maxOutputTokens = 1024, responseMimeType = "application/json", responseSchema = new { type = "INTEGER", minimum = 0, maximum = options.Length - 1 } }
            });
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return fallback;
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var answer = body.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString();
            return int.TryParse(answer, System.Globalization.CultureInfo.InvariantCulture, out var index) && index >= 0 && index < options.Length
                ? new(options[index], true) : fallback;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested &&
            e is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException or FormatException)
        {
            return fallback;
        }
    }
}
