using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Domain.Coaching;

namespace StartLine.Infrastructure.PersonalCoach;

/// <summary>
/// The same weekly planner request, sent to Google's Gemini API (generateContent) with a JSON schema for the answer.
/// Usable on Gemini's free tier. Sends only the numeric request; the answer is parsed exactly as the OpenAI one and still
/// has to pass the domain rules. Free-tier requests may be used by Google to improve its products, which is why the
/// request never holds names, IDs, free text or Strava data.
/// </summary>
internal sealed partial class GeminiWeeklyPlanAdvisor(HttpClient http, IConfiguration configuration) : IWeeklyPlanAdvisor
{
    internal const string Host = "https://generativelanguage.googleapis.com/v1beta/models/";
    internal const string DefaultModel = "gemini-3.5-flash-lite";

    /// <summary>Room for the model's own thinking as well as the answer: both count against the output limit.</summary>
    internal const int MaxOutputTokens = 2048;

    /// <summary>The answer schema, in plain JSON Schema (no pattern: not every Gemini model accepts it; references are checked by the domain).</summary>
    internal static readonly object Schema = new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "change", "edits" },
        properties = new
        {
            change = new { type = "boolean" },
            edits = new
            {
                type = "array",
                maxItems = 7,
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[] { "ref", "operation", "km", "format", "speed" },
                    properties = new
                    {
                        @ref = new { type = "string" },
                        operation = new { type = "string", @enum = Enum.GetNames<WeeklyPlanOperation>() },
                        km = new { type = new[] { "number", "null" } },
                        speed = new { type = new[] { "string", "null" }, @enum = Enum.GetNames<SpeedWorkout>().Cast<string?>().Append(null).ToArray() },
                        format = new { type = new[] { "string", "null" }, @enum = Enum.GetNames<LongRunFormat>().Cast<string?>().Append(null).ToArray() },
                    },
                },
            },
        },
    };

    public static string? Model(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var model = configuration["PersonalCoach:GeminiModel"];
        model = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();
        // The model name goes into the URL path: letters, digits, dots and hyphens only.
        return ModelName().IsMatch(model) ? model : null;
    }

    public async Task<WeeklyPlanAdvice> ProposeAsync(WeeklyPlanRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = configuration["PersonalCoach:GeminiKey"];
        if (string.IsNullOrWhiteSpace(key) || Model(configuration) is not { } model) return new(null, "not_configured");
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(Host + model + ":generateContent"));
            message.Headers.Add("x-goog-api-key", key);
            message.Content = JsonContent.Create(Body(request));
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode) return new(null, await FailureAsync(response, cancellationToken));
            using var result = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken);
            return Read(result);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is TaskCanceledException or TimeoutException)
        {
            return new(null, "timeout");
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is HttpRequestException)
        {
            return new(null, "outage");
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is JsonException or InvalidOperationException
            or KeyNotFoundException or FormatException or NotSupportedException)
        {
            return new(null, "malformed");
        }
    }

    internal static object Body(WeeklyPlanRequest request) => new
    {
        systemInstruction = new { parts = new[] { new { text = WeeklyPlanAdvisor.Instructions } } },
        contents = new[] { new { role = "user", parts = new[] { new { text = WeeklyPlanAdvisor.RequestJson(request) } } } },
        generationConfig = new
        {
            responseMimeType = "application/json",
            responseJsonSchema = Schema,
            maxOutputTokens = MaxOutputTokens,
        },
    };

    internal static WeeklyPlanAdvice Read(JsonDocument? result)
    {
        if (result is null) return new(null, "malformed");
        var root = result.RootElement;
        if (root.TryGetProperty("promptFeedback", out var feedback) && feedback.TryGetProperty("blockReason", out _)) return new(null, "refused");
        if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0) return new(null, "malformed");
        var first = candidates[0];
        var finish = first.TryGetProperty("finishReason", out var reason) ? reason.GetString() : null;
        if (finish is "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "SPII" or "RECITATION") return new(null, "refused");
        if (finish is not (null or "STOP")) return new(null, "malformed");
        var text = string.Concat(first.GetProperty("content").GetProperty("parts").EnumerateArray()
            .Where(p => !(p.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True))
            .Select(p => p.TryGetProperty("text", out var t) ? t.GetString() : null));
        return WeeklyPlanAdvisor.ParseCandidate(text);
    }

    /// <summary>
    /// Why Gemini said no. Google errors carry a numeric code, a status (RESOURCE_EXHAUSTED, PERMISSION_DENIED, …) and
    /// sometimes a reason (API_KEY_INVALID); newer endpoints use string codes. Only these are read, never the message.
    /// </summary>
    internal static async Task<string> FailureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var words = new List<string>();
        try
        {
            using var body = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken);
            if (body?.RootElement.TryGetProperty("error", out var error) == true && error.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "status", "code" })
                    if (error.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String) words.Add(value.GetString()!);
                if (error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
                    foreach (var detail in details.EnumerateArray())
                        if (detail.ValueKind == JsonValueKind.Object && detail.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String)
                            words.Add(r.GetString()!);
            }
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            // No readable body: the status code alone decides.
        }

        bool Has(string word) => words.Any(w => w.Equals(word, StringComparison.OrdinalIgnoreCase));
        return (int)response.StatusCode switch
        {
            _ when Has("API_KEY_INVALID") || Has("authentication") => "key_refused",
            _ when Has("FREE_TIER_VERIFICATION_REQUIRED") => "verification_required",
            // Google answers 402 when the key's project is billed and has no credit left: the free tier doesn't apply to it.
            402 => "payment_required",
            429 => "rate_limited",
            401 or 403 => "key_refused",
            404 => "model_unavailable",
            400 => "rejected",
            >= 500 => "outage",
            _ => "unavailable",
        };
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{1,63}$", RegexOptions.CultureInvariant, 200)]
    private static partial Regex ModelName();
}

/// <summary>
/// Picks the weekly planner's provider from <c>PersonalCoach:AiProvider</c> ("Gemini" or "OpenAI"). Without that setting,
/// Gemini is used when its key is set, otherwise OpenAI.
/// </summary>
internal sealed class WeeklyPlanAdvisorSelector(WeeklyPlanAdvisor openAi, GeminiWeeklyPlanAdvisor gemini, IConfiguration configuration) : IWeeklyPlanAdvisor
{
    public static string Provider(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var chosen = configuration["PersonalCoach:AiProvider"];
        if (string.Equals(chosen, "Gemini", StringComparison.OrdinalIgnoreCase)) return "Gemini";
        if (string.Equals(chosen, "OpenAI", StringComparison.OrdinalIgnoreCase)) return "OpenAI";
        return string.IsNullOrWhiteSpace(configuration["PersonalCoach:GeminiKey"]) ? "OpenAI" : "Gemini";
    }

    public Task<WeeklyPlanAdvice> ProposeAsync(WeeklyPlanRequest request, CancellationToken cancellationToken) =>
        Provider(configuration) == "Gemini" ? gemini.ProposeAsync(request, cancellationToken) : openAi.ProposeAsync(request, cancellationToken);
}
