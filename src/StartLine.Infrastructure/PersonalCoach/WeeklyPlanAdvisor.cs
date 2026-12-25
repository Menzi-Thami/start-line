using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Domain.Coaching;

namespace StartLine.Infrastructure.PersonalCoach;

/// <summary>
/// Asks the OpenAI Responses API to design next week inside the allowed operations, as strict structured output.
/// Fixed HTTPS endpoint, nothing stored by the provider, bounded time and output, no tools, no writes. It sends only the
/// numeric request (see <see cref="WeeklyPlanRequest"/>) and returns a candidate the domain rules still have to accept.
/// </summary>
internal sealed class WeeklyPlanAdvisor(HttpClient http, IConfiguration configuration) : IWeeklyPlanAdvisor
{
    internal static readonly Uri Endpoint = new("https://api.openai.com/v1/responses");
    internal const int MaxOutputTokens = 600;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    internal const string Instructions =
        "You plan one training week for a single runner preparing for a race. The input lists the sessions you may change, each "
        + "under a reference, with the operations allowed on it. Use only those references and operations. SetDistance sets a run's "
        + "total km. LongRunFormat changes a long run's structure at the same distance (Easy, Progression, MarathonPaceBlocks, "
        + "FastFinish, DressRehearsal). ScheduleTimeTrial turns a quality run into a 10 km time trial at the same distance: use it "
        + "when trialNeeded is true. When qualifyingLongRunNeeded is true, prefer MarathonPaceBlocks on a long run of 24 km or more. "
        + "For a speed edit return one edit only, km and format null, with speed from that slot's speedOptions. Otherwise set speed null. "
        + "SetIntervalFormat: SixtyOneTwenty (60 seconds on, 120 recovery), FourHundreds, EightHundreds or FourByFour (4 minutes). "
        + "SetThresholdWorkout: Threshold (20 minutes). AdjustTrainingPaces: Faster or Slower. AdjustRecoveryDuration: LongerRecovery. "
        + "Prefer longer recoveries or slower work for missed reps. Prioritise needed benchmarks over speed. "
        + "Keep the week within maxWeekKm. When "
        + "noIncrease is true, never add distance or intensity. Never raise distance and intensity together. Prefer recovery when "
        + "recovery is Strained or Stop. Treat missing values as unknown. Return change=false to keep the week as written.";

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
                        @ref = new { type = "string", pattern = "^s[0-9]{1,2}$" },
                        operation = new { type = "string", @enum = Enum.GetNames<WeeklyPlanOperation>() },
                        km = new { type = new[] { "number", "null" } },
                        speed = new { type = new[] { "string", "null" }, @enum = Enum.GetNames<SpeedWorkout>().Cast<string?>().Append(null).ToArray() },
                        format = new { type = new[] { "string", "null" }, @enum = Enum.GetNames<LongRunFormat>().Cast<string?>().Append(null).ToArray() },
                    },
                },
            },
        },
    };

    public async Task<WeeklyPlanAdvice> ProposeAsync(WeeklyPlanRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = configuration["PersonalCoach:OpenAIKey"];
        var model = configuration["PersonalCoach:OpenAIModel"];
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(model)) return new(null, "not_configured");
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, Endpoint);
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            message.Content = JsonContent.Create(Body(model, request));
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
            return new(null, "unavailable");
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is JsonException or InvalidOperationException
            or KeyNotFoundException or FormatException or NotSupportedException)
        {
            return new(null, "malformed");
        }
    }

    /// <summary>
    /// Why the provider said no, as a reason code. OpenAI answers 429 both for a real rate limit and for an account with
    /// no credit ("insufficient_quota"); only the error code in the body tells them apart. The body is read for its code
    /// and type only, and never logged or returned.
    /// </summary>
    internal static async Task<string> FailureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string? code = null, type = null;
        try
        {
            using var body = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken);
            if (body?.RootElement.TryGetProperty("error", out var error) == true && error.ValueKind == JsonValueKind.Object)
            {
                code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                type = error.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            }
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            // No readable body: the status code alone decides.
        }

        return (int)response.StatusCode switch
        {
            429 when code == "insufficient_quota" || type == "insufficient_quota" => "no_credit",
            429 => "rate_limited",
            401 or 403 => "key_refused",
            404 => "model_unavailable",
            400 when code is "model_not_found" or "unsupported_model" => "model_unavailable",
            400 => "rejected",
            >= 500 => "outage",
            _ => "unavailable",
        };
    }

    internal static object Body(string model, WeeklyPlanRequest request) => new
    {
        model,
        store = false,
        max_output_tokens = MaxOutputTokens,
        instructions = Instructions,
        input = RequestJson(request),
        text = new { format = new { type = "json_schema", name = "weekly_plan", strict = true, schema = Schema } },
    };

    internal static WeeklyPlanAdvice Read(JsonDocument? result)
    {
        if (result is null || result.RootElement.GetProperty("status").GetString() != "completed") return new(null, "malformed");
        var parts = result.RootElement.GetProperty("output").EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() == "message")
            .SelectMany(item => item.GetProperty("content").EnumerateArray()).ToList();
        if (parts.Any(part => part.GetProperty("type").GetString() == "refusal")) return new(null, "refused");
        var text = parts.Where(part => part.GetProperty("type").GetString() == "output_text").Select(part => part.GetProperty("text").GetString()).SingleOrDefault();
        return ParseCandidate(text);
    }

    /// <summary>The candidate week from a provider's JSON text; anything that doesn't match the schema exactly is malformed.</summary>
    internal static WeeklyPlanAdvice ParseCandidate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new(null, "malformed");
        var candidate = JsonSerializer.Deserialize<Candidate>(text, Json);
        if (candidate?.Edits is null) return new(null, "malformed");
        return new(new WeeklyPlanCandidate(candidate.Change, [.. candidate.Edits.Select(e => new WeeklyPlanCandidateEdit(e.Ref ?? "", e.Operation, e.Km, e.Format, e.Speed))]), "ok");
    }

    internal static string RequestJson(WeeklyPlanRequest request) => JsonSerializer.Serialize(request, Json);

    private sealed record Candidate(bool Change, IReadOnlyList<CandidateEdit>? Edits);

    private sealed record CandidateEdit(string? Ref, WeeklyPlanOperation Operation, double? Km, LongRunFormat? Format, SpeedWorkout? Speed);
}
