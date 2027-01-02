using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using StartLine.Application.Features.Activities;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Domain.Coaching;

namespace StartLine.Infrastructure.PersonalCoach;

/// <summary>
/// The personal coach's switches. Off by default. It is one runner's own coach: <see cref="RunnerId"/> names their account
/// and <see cref="GarminApiKey"/> is the personal key they made in Garmin Connect for their own data. Both live only in
/// App Service settings, never in the repository.
/// </summary>
internal sealed class PersonalCoachOptions
{
    public const string Section = "PersonalCoach";

    public bool Enabled { get; set; }

    public Guid? RunnerId { get; set; }

    /// <summary>The runner's Garmin Connect Personal API key (Garmin Connect, Settings, Personal API token). A secret.</summary>
    public string GarminApiKey { get; set; } = "";

    public int? MaxHeartRate { get; set; }

    /// <summary>The coordinated weekly engine for this runner's private plan. Off unless set; turning it off is the kill switch.</summary>
    public bool WeeklyPlans { get; set; }

    /// <summary>OpenAI API key for the optional weekly planner. A secret: App Service settings only.</summary>
    public string OpenAIKey { get; set; } = "";

    public string OpenAIModel { get; set; } = "";

    /// <summary>Google Gemini API key (free tier works). A secret: App Service settings only.</summary>
    public string GeminiKey { get; set; } = "";

    public string GeminiModel { get; set; } = "";

    /// <summary>"Gemini" or "OpenAI"; empty picks Gemini when its key is set.</summary>
    public string AiProvider { get; set; } = "";

    public Uri GarminBaseUrl { get; set; } = new("https://personal.connectapi.garmin.com");

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);
}

internal sealed class PersonalCoachSettings(IOptions<PersonalCoachOptions> options) : IPersonalCoachSettings
{
    public bool Enabled => options.Value is { Enabled: true, RunnerId: not null, GarminApiKey.Length: > 0 };

    public Guid? RunnerId => options.Value.RunnerId;

    public int? MaxHeartRate => options.Value.MaxHeartRate;

    public bool WeeklyPlans => Enabled && options.Value.WeeklyPlans;

    private bool Gemini => string.Equals(options.Value.AiProvider, "Gemini", StringComparison.OrdinalIgnoreCase)
        || (string.IsNullOrWhiteSpace(options.Value.AiProvider) && !string.IsNullOrWhiteSpace(options.Value.GeminiKey));

    public bool AiConfigured => Gemini ? !string.IsNullOrWhiteSpace(options.Value.GeminiKey)
        : !string.IsNullOrWhiteSpace(options.Value.OpenAIKey) && !string.IsNullOrWhiteSpace(options.Value.OpenAIModel);

    public string? AiModel => Gemini
        ? $"Gemini, {(string.IsNullOrWhiteSpace(options.Value.GeminiModel) ? GeminiWeeklyPlanAdvisor.DefaultModel : options.Value.GeminiModel.Trim())}"
        : string.IsNullOrWhiteSpace(options.Value.OpenAIModel) ? null : $"OpenAI, {options.Value.OpenAIModel.Trim()}";
}

/// <summary>
/// Reads the runner's own runs, heart rate and recovery from Garmin's Personal API: the same calls as Garmin's own client
/// (github.com/garmin/connect-personal-api-python). The key is exchanged for a 24-hour bearer token, kept in memory only.
/// Each run's original file is read for its samples and then dropped; the weekly worker can retain a summary of the direct recording.
/// </summary>
internal sealed class GarminPersonalApi(HttpClient http, IOptions<PersonalCoachOptions> options, IActivityFileReader files, TimeProvider time)
    : IPersonalTrainingData
{
    internal const string TokenPath = "/personalapitoken-service/personal-api/personal-api-key/token";
    private const int PageSize = 100;
    private const int SliceDays = 28;
    private static readonly SemaphoreSlim TokenLock = new(1, 1);
    private static (string Token, DateTimeOffset Expires, string KeyHash)? cached;

    public async Task<PersonalTrainingData> ReadAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(cancellationToken);
        var runs = new List<PersonalRun>();
        var originals = new List<Domain.Activities.ActivityRecording>();
        var gym = new List<PersonalGymSession>();
        for (var start = 0; ; start += PageSize)
        {
            using var page = await GetJsonAsync(token, "/activitylist-service/activities/search/activities", cancellationToken,
                ("start", start.ToString(CultureInfo.InvariantCulture)), ("limit", PageSize.ToString(CultureInfo.InvariantCulture)),
                ("startDate", Iso(first)), ("endDate", Iso(last)));
            var items = page.RootElement.ValueKind == JsonValueKind.Array ? page.RootElement.EnumerateArray().ToList() : [];
            gym.AddRange(items.Where(i => TypeOf(i) == "strength_training" && Number(i, "duration") > 0).Select(i => new PersonalGymSession(Day(i), Math.Round(Number(i, "duration") / 60))));
            foreach (var item in items.Where(IsRun))
            {
                var id = item.GetProperty("activityId").GetInt64();
                var date = Day(item);
                var km = Number(item, "distance") / 1000;
                var load = Number(item, "activityTrainingLoad");
                var original = await RecordingAsync(token, id, cancellationToken);
                if (original is not null && date >= last.AddDays(-6) && date <= last) originals.Add(original);
                runs.Add(new PersonalRun(date, km, load, original?.Samples ?? []));
            }

            if (items.Count < PageSize) break;
        }

        var recovery = new Dictionary<DateOnly, PersonalRecovery>();
        PersonalRecovery On(DateOnly d) => recovery.TryGetValue(d, out var r) ? r : recovery[d] = new PersonalRecovery(d, null, null, null);
        for (var a = first; a <= last; a = a.AddDays(SliceDays))
        {
            var b = a.AddDays(SliceDays - 1) < last ? a.AddDays(SliceDays - 1) : last;
            using (var daily = await GetJsonAsync(token, "/usersummary-service/v2/dailysummaries", cancellationToken, ("startDate", Iso(a)), ("endDate", Iso(b))))
                foreach (var row in Array(daily.RootElement, "data"))
                    if (Date(row, "calendarDate") is { } d && row.TryGetProperty("heartRate", out var hr) && hr.TryGetProperty("restingValue", out var rest) && rest.ValueKind == JsonValueKind.Number)
                        recovery[d] = On(d) with { RestingHeartRate = rest.GetInt32() };
            using (var hrv = await GetJsonAsync(token, $"/hrv-service/hrv/daily/{Iso(a)}/{Iso(b)}", cancellationToken))
                foreach (var row in Array(hrv.RootElement, "hrvSummaries"))
                    if (Date(row, "calendarDate") is { } d && row.TryGetProperty("status", out var status) && status.GetString() is { } s)
                        recovery[d] = On(d) with { HrvBalanced = s == "BALANCED" ? true : s is "LOW" or "UNBALANCED" or "POOR" ? false : null };
            using (var sleep = await GetJsonAsync(token, "/sleep-service/sleep/dailySleepSummariesByDate", cancellationToken, ("startDate", Iso(a)), ("endDate", Iso(b))))
                foreach (var row in Array(sleep.RootElement, null))
                    if (Date(row, "calendarDate") is { } d && Number(row, "sleepTimeSeconds") is var seconds and > 0)
                        recovery[d] = On(d) with { SleepHours = seconds / 3600 };
        }

        return new PersonalTrainingData(runs, [.. recovery.Values.OrderBy(r => r.Date)]) { Originals = originals, Gym = gym };
    }

    private async Task<Domain.Activities.ActivityRecording?> RecordingAsync(string token, long id, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(options.Value.GarminBaseUrl, $"/download-service/files/activity/{id}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/zip, application/x-zip-compressed, application/octet-stream");
        using var response = await http.SendAsync(request, cancellationToken);
        // A missing original file does not invalidate the run's distance or load.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.NoContent)
            return null;

        response.EnsureSuccessStatusCode();
        await using var body = new MemoryStream();
        await response.Content.CopyToAsync(body, cancellationToken);
        if (body.Length == 0) return null;
        body.Position = 0;
        try
        {
            return files.Read(body);
        }
        catch (Application.Common.Exceptions.ValidationException)
        {
            // A file Taperday can't read (a manual entry has none): the run still counts by its distance and load.
            return null;
        }
    }

    private async Task<string> TokenAsync(CancellationToken cancellationToken)
    {
        var key = options.Value.GarminApiKey;
        var keyHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        await TokenLock.WaitAsync(cancellationToken);
        try
        {
            if (cached is { } c && c.KeyHash == keyHash && c.Expires - time.GetUtcNow() > TimeSpan.FromHours(1)) return c.Token;
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(options.Value.GarminBaseUrl, TokenPath));
            request.Headers.TryAddWithoutValidation("Authorization", $"ApiKey {key}");
            request.Headers.Accept.ParseAdd("*/*");
            using var response = await http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var token = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim().Trim('"');
            cached = (token, Expiry(token), keyHash);
            return token;
        }
        finally
        {
            TokenLock.Release();
        }
    }

    /// <summary>The JWT's exp claim (the token is Garmin's; Taperday only reads when it runs out).</summary>
    internal static DateTimeOffset Expiry(string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2) throw new InvalidOperationException("Garmin did not return a token.");
        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload += new string('=', (4 - (payload.Length % 4)) % 4);
        using var claims = JsonDocument.Parse(Convert.FromBase64String(payload));
        return DateTimeOffset.FromUnixTimeSeconds(claims.RootElement.GetProperty("exp").GetInt64());
    }

    private async Task<JsonDocument> GetJsonAsync(string token, string path, CancellationToken cancellationToken, params (string Name, string Value)[] query)
    {
        var uri = query.Length == 0 ? path : path + "?" + string.Join('&', query.Select(q => $"{q.Name}={Uri.EscapeDataString(q.Value)}"));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(options.Value.GarminBaseUrl, uri));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonDocument.Parse(text.Length == 0 ? "null" : text);
    }

    private static bool IsRun(JsonElement item) => TypeOf(item)?.Contains("running", StringComparison.Ordinal) == true;

    private static string? TypeOf(JsonElement item) =>
        item.TryGetProperty("activityType", out var type) && type.TryGetProperty("typeKey", out var key) ? key.GetString() : null;

    private static DateOnly Day(JsonElement item) =>
        DateOnly.ParseExact(item.GetProperty("startTimeLocal").GetString()![..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static List<JsonElement> Array(JsonElement root, string? property) =>
        property is null ? root.ValueKind == JsonValueKind.Array ? [.. root.EnumerateArray()] : []
        : root.ValueKind == JsonValueKind.Object && root.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray()] : [];

    private static DateOnly? Date(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.GetString() is { Length: >= 10 } s
            ? DateOnly.ParseExact(s[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

    private static double Number(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
