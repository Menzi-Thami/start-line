using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using StartLine.API;
using StartLine.API.Mcp;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Plans;
using StartLine.Application.Features.PrivateCoachPilot;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;

namespace StartLine.Integration.Tests.Mcp;

/// <summary>Real SDK Streamable HTTP requests and JWT validation against an isolated in-memory host; no SQL or provider calls.</summary>
public sealed class PrivateCoachMcpTests
{
    private const string Issuer = "https://identity.example.test/tenant/v2.0";
    private const string Audience = "private-coach-test-api";
    private const string Resource = "https://coach.example.test/mcp/coach";
    private const string Owner = "synthetic-pilot-owner";
    private static readonly SymmetricSecurityKey SigningKey = new(Encoding.UTF8.GetBytes(
        "Synthetic-private-coach-test-signing-key-at-least-sixty-four-characters-long"));

    [Fact]
    public async Task Missing_or_invalid_bearer_token_gets_resource_metadata_challenge()
    {
        await using var host = await McpHost.StartAsync();
        foreach (var token in new string?[]
                 {
                     null,
                     "not-a-token",
                     Token(audience: "another-api"),
                     Token(issuer: "https://untrusted.example.test"),
                     Token(expired: true),
                 })
        {
            using var response = await host.SendAsync("initialize", token: token);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            var challenge = response.Headers.WwwAuthenticate.ToString();
            challenge.ShouldContain("Bearer");
            challenge.ShouldContain("resource_metadata=\"https://coach.example.test/.well-known/oauth-protected-resource/mcp/coach\"");
            challenge.ShouldContain("scope=\"api://private-coach-test-api/Coach.Mcp\"");
        }

        host.Pilot.AccessChecks.ShouldBe(0);
        host.Pilot.ContextReads.ShouldBe(0);
    }

    [Fact]
    public async Task Metadata_uses_configured_resource_issuer_and_distinct_scope()
    {
        await using var host = await McpHost.StartAsync();
        using var response = await host.Client.GetAsync(new Uri(PrivateCoachMcpOptions.MetadataPath, UriKind.Relative));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl?.NoStore.ShouldBe(true);
        using var metadata = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        metadata.RootElement.GetProperty("resource").GetString().ShouldBe(Resource);
        metadata.RootElement.GetProperty("authorization_servers")[0].GetString().ShouldBe(Issuer);
        metadata.RootElement.GetProperty("scopes_supported")[0].GetString().ShouldBe("api://private-coach-test-api/Coach.Mcp");
        metadata.RootElement.GetProperty("bearer_methods_supported")[0].GetString().ShouldBe("header");
        host.Pilot.AccessChecks.ShouldBe(0);
        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }

    [Fact]
    public async Task Disabled_transport_exposes_neither_protocol_nor_resource_metadata()
    {
        await using var host = await McpHost.StartAsync(enabled: false);
        using var protocol = await host.SendAsync("initialize", token: Token());
        protocol.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var metadata = await host.Client.GetAsync(new Uri(PrivateCoachMcpOptions.MetadataPath, UriKind.Relative));
        metadata.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        host.Pilot.AccessChecks.ShouldBe(0);
    }

    [Fact]
    public async Task Owner_lists_context_preview_and_separately_gated_automation_tools()
    {
        await using var host = await McpHost.StartAsync();
        using var initialize = await host.SendAsync("initialize", token: Token());
        initialize.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var initialized = await ReadResultAsync(initialize);
        initialized.RootElement.GetProperty("result").GetProperty("capabilities").TryGetProperty("tools", out _).ShouldBeTrue();
        initialize.Headers.Contains("Mcp-Session-Id").ShouldBeFalse();
        initialize.Headers.Contains("Set-Cookie").ShouldBeFalse();

        using var list = await host.SendAsync("tools/list", token: Token());
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var listed = await ReadResultAsync(list);
        var tools = listed.RootElement.GetProperty("result").GetProperty("tools");
        tools.EnumerateArray().Select(tool => tool.GetProperty("name").GetString()).Order()
            .ShouldBe(["apply_plan_change", "get_coaching_context", "preview_plan_change", "set_training_availability"]);
        foreach (var tool in tools.EnumerateArray())
            tool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()
                .ShouldBe(tool.GetProperty("name").GetString() is "get_coaching_context" or "preview_plan_change");

        using var context = await host.SendAsync("tools/call", new { name = "get_coaching_context", arguments = new { } }, Token());
        context.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var contextResult = await ReadResultAsync(context);
        contextResult.RootElement.GetProperty("result").GetProperty("structuredContent")
            .GetProperty("planId").GetGuid().ShouldBe(FakePilot.PlanId);
        contextResult.RootElement.GetProperty("result").GetProperty("structuredContent")
            .GetProperty("plan").GetProperty("category").GetString().ShouldBe("TenK");
        using var preview = await host.SendAsync("tools/call", new
        {
            name = "preview_plan_change",
            arguments = new { kind = "EaseWeek", reason = "The owner reported hard effort.", weekStart = "2026-12-07" },
        }, Token());
        preview.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var previewResult = await ReadResultAsync(preview);
        previewResult.RootElement.GetProperty("result").GetProperty("structuredContent")
            .GetProperty("token").GetString().ShouldBe("opaque-preview-test-token");
        var structured = previewResult.RootElement.GetProperty("result").GetProperty("structuredContent");
        structured.GetProperty("reviewUrl").GetString().ShouldBe("https://taperday.run/?view=home#pilot-proposal=opaque-preview-test-token");
        structured.GetProperty("reviewRequired").GetBoolean().ShouldBeTrue();
        host.Pilot.ContextReads.ShouldBe(1);
        host.Pilot.Previews.ShouldBe(1);
        host.Pilot.Applies.ShouldBe(0);
        host.Pilot.AllCallsWereAssistant.ShouldBeTrue();
        host.Pilot.AccessChecks.ShouldBe(4);
    }

    [Theory]
    [InlineData("replace_plan")]
    [InlineData("undo_plan_change")]
    [InlineData("set_consent")]
    [InlineData("add_benchmark")]
    public async Task Mutating_tool_names_are_unknown_and_never_reach_application_writes(string name)
    {
        await using var host = await McpHost.StartAsync();
        using var response = await host.SendAsync("tools/call", new
        {
            name,
            arguments = new { token = "opaque-preview-test-token", approved = true },
        }, Token());
        using var result = await ReadResultAsync(response);
        var root = result.RootElement;
        var rejected = root.TryGetProperty("error", out _)
            || root.TryGetProperty("result", out var toolResult)
                && toolResult.TryGetProperty("isError", out var isError) && isError.GetBoolean();
        rejected.ShouldBeTrue();
        host.Pilot.Applies.ShouldBe(0);
        host.Pilot.Previews.ShouldBe(0);
        host.Pilot.ContextReads.ShouldBe(0);
    }

    [Fact]
    public async Task Apply_uses_the_assistant_path_and_cannot_treat_an_approved_flag_as_owner_consent()
    {
        await using var host = await McpHost.StartAsync();
        using var response = await host.SendAsync("tools/call", new
        {
            name = "apply_plan_change",
            arguments = new { token = "opaque-preview-test-token", approved = true },
        }, Token());
        using var result = await ReadResultAsync(response);
        var content = result.RootElement.GetProperty("result").GetProperty("structuredContent");
        content.GetProperty("applied").GetBoolean().ShouldBeFalse();
        content.GetProperty("reviewRequired").GetBoolean().ShouldBeTrue();
        host.Pilot.Applies.ShouldBe(1);
        host.Pilot.AllCallsWereAssistant.ShouldBeTrue();
    }

    [Theory]
    [InlineData("initialize")]
    [InlineData("tools/list")]
    [InlineData("tools/call")]
    public async Task Nonowners_and_revoked_consent_are_denied_before_protocol_disclosure(string method)
    {
        await using var host = await McpHost.StartAsync();
        using var stranger = await host.SendAsync(method, token: Token(subject: "another-synthetic-runner"));
        stranger.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        host.Pilot.AssistantConsent = false;
        using var revoked = await host.SendAsync(method, token: Token());
        revoked.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        host.Pilot.AssistantConsent = true;
        host.Pilot.PrivatePlan = false;
        using var publicPlan = await host.SendAsync(method, token: Token());
        publicPlan.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        host.Pilot.ContextReads.ShouldBe(0);
        host.Pilot.Previews.ShouldBe(0);
        host.Pilot.Applies.ShouldBe(0);
    }

    [Fact]
    public async Task App_scope_cannot_call_mcp_and_assistant_scope_cannot_call_owner_approval()
    {
        await using var host = await McpHost.StartAsync();
        using var mcp = await host.SendAsync("initialize", token: Token(scope: "Plans.ReadWrite"));
        mcp.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        host.Pilot.AccessChecks.ShouldBe(0);
        foreach (var scope in new[] { "Coach.Mcp", "Plans.ReadWrite Coach.Mcp" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/owner-approve");
            request.Headers.Authorization = new("Bearer", Token(scope: scope));
            using var response = await host.Client.SendAsync(request);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using var appRequest = new HttpRequestMessage(HttpMethod.Post, "/owner-approve");
        appRequest.Headers.Authorization = new("Bearer", Token(scope: "Plans.ReadWrite"));
        using var approved = await host.Client.SendAsync(appRequest);
        approved.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("https://evil.example.test", null, HttpStatusCode.Forbidden)]
    [InlineData("null", null, HttpStatusCode.Forbidden)]
    [InlineData(null, "evil.example.test", HttpStatusCode.BadRequest)]
    public async Task Untrusted_origin_or_host_is_rejected_before_authentication(
        string? origin, string? hostName, HttpStatusCode expected)
    {
        await using var host = await McpHost.StartAsync();
        using var response = await host.SendAsync("initialize", token: Token(), origin: origin, hostName: hostName);
        response.StatusCode.ShouldBe(expected);
        host.Pilot.AccessChecks.ShouldBe(0);
        using var request = new HttpRequestMessage(HttpMethod.Get, PrivateCoachMcpOptions.MetadataPath);
        if (hostName is not null) request.Headers.Host = hostName;
        if (origin is not null) request.Headers.Add("Origin", origin);
        using var metadata = await host.Client.SendAsync(request);
        metadata.StatusCode.ShouldBe(expected);
    }

    [Theory]
    [InlineData("ReplacePlan")]
    [InlineData("Undo")]
    [InlineData("2")]
    public async Task Arbitrary_changes_and_undo_cannot_reach_application_preview(string kind)
    {
        await using var host = await McpHost.StartAsync();
        using var response = await host.SendAsync("tools/call", new
        {
            name = "preview_plan_change",
            arguments = new { kind, reason = "Change my plan." },
        }, Token());
        using var result = await ReadResultAsync(response);
        result.RootElement.GetProperty("result").GetProperty("isError").GetBoolean().ShouldBeTrue();
        host.Pilot.Previews.ShouldBe(0);
        host.Pilot.Applies.ShouldBe(0);
    }

    [Fact]
    public async Task Overlong_reason_is_rejected_before_application_and_approved_origin_can_preflight()
    {
        await using var host = await McpHost.StartAsync();
        using var response = await host.SendAsync("tools/call", new
        {
            name = "preview_plan_change",
            arguments = new { kind = "EaseWeek", reason = new string('x', 281) },
        }, Token());
        using var result = await ReadResultAsync(response);
        result.RootElement.GetProperty("result").GetProperty("isError").GetBoolean().ShouldBeTrue();
        host.Pilot.Previews.ShouldBe(0);

        using var request = new HttpRequestMessage(HttpMethod.Options, PrivateCoachMcpOptions.EndpointPath);
        request.Headers.Add("Origin", "https://approved.example.test");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type,mcp-protocol-version");
        using var preflight = await host.Client.SendAsync(request);
        preflight.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        preflight.Headers.GetValues("Access-Control-Allow-Origin").Single().ShouldBe("https://approved.example.test");
    }

    [Fact]
    public async Task Query_bearer_credentials_and_wrong_scheme_are_rejected_before_authorization()
    {
        await using var host = await McpHost.StartAsync();
        using var query = await host.Client.GetAsync(new Uri("/mcp/coach?access_token=synthetic-token", UriKind.Relative));
        query.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var scheme = await host.Client.GetAsync(new Uri("http://coach.example.test/mcp/coach"));
        scheme.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        host.Pilot.AccessChecks.ShouldBe(0);
    }

    [Theory]
    [InlineData("Coach.Mcp")]
    [InlineData("api://test-api/Plans.ReadWrite")]
    [InlineData("api://test-api/Coach.Mcp?token=bad")]
    [InlineData("api://test-api/Coach.Mcp#bad")]
    [InlineData("api://test-api/Coach.Mcp another-scope")]
    public void Authorization_scope_must_be_a_single_qualified_api_scope_matching_the_token_scope(string authorizationScope)
    {
        var configuration = ValidConfiguration();
        var options = ValidOptions();
        options.AuthorizationScope = authorizationScope;
        Should.Throw<InvalidOperationException>(() => options.Validate(configuration));
    }

    [Theory]
    [InlineData("https://approved.example.test/")]
    [InlineData("https://approved.example.test/path")]
    [InlineData("http://approved.example.test")]
    [InlineData("https://approved.example.test?query=value")]
    public void Allowed_origin_must_be_an_exact_secure_browser_origin(string origin)
    {
        var options = ValidOptions();
        options.AllowedOrigins = [origin];
        Should.Throw<InvalidOperationException>(() => options.Validate(ValidConfiguration()));
    }

    private static PrivateCoachMcpOptions ValidOptions() => new()
    {
        Enabled = true,
        ResourceUri = Resource,
        AuthorizationServer = Issuer,
    };

    private static IConfiguration ValidConfiguration() => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?>
        {
            ["AzureAd:ClientId"] = Audience,
            ["PrivateCoachPilot:Enabled"] = "true",
            ["PrivateCoachPilot:RunnerId"] = "11111111-1111-1111-1111-111111111111",
        }).Build();

    private static async Task<JsonDocument> ReadResultAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var data = body.Split('\n').FirstOrDefault(line => line.StartsWith("data: ", StringComparison.Ordinal));
        return JsonDocument.Parse(data is null ? body : data[6..]);
    }

    private static string Token(string subject = Owner, string scope = "Coach.Mcp", string issuer = Issuer,
        string audience = Audience, bool expired = false) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity([new("oid", subject), new("scp", scope)]),
            NotBefore = DateTime.UtcNow.AddMinutes(-10),
            Expires = expired ? DateTime.UtcNow.AddMinutes(-1) : DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new(SigningKey, SecurityAlgorithms.HmacSha256),
        });

    private sealed class McpHost(WebApplication app, HttpClient client, FakePilot pilot) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;
        public FakePilot Pilot { get; } = pilot;

        public static async Task<McpHost> StartAsync(bool enabled = true)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AzureAd:ClientId"] = Audience,
                ["PrivateCoachPilot:Enabled"] = "true",
                ["PrivateCoachPilot:RunnerId"] = "11111111-1111-1111-1111-111111111111",
                ["PrivateCoachPilot:Mcp:Enabled"] = enabled.ToString(),
                ["PrivateCoachPilot:Mcp:ResourceUri"] = Resource,
                ["PrivateCoachPilot:Mcp:AuthorizationServer"] = Issuer,
                ["PrivateCoachPilot:Mcp:AllowedOrigins:0"] = "https://approved.example.test",
            });
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddCors();
            builder.Services.AddSingleton<FakePilot>();
            builder.Services.AddSingleton<IPrivateCoachPilot>(services => services.GetRequiredService<FakePilot>());
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new()
                {
                    ValidateIssuer = true,
                    ValidIssuer = Issuer,
                    ValidateAudience = true,
                    ValidAudience = Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = SigningKey,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero,
                };
            });
            builder.Services.AddAuthorizationBuilder().AddPolicy(PresentationDependencyInjection.RunnerPolicy,
                policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
                    PrivateCoachMcpAccessHandler.HasScope(context.User, "Plans.ReadWrite")));
            builder.Services.AddPrivateCoachMcp(builder.Configuration);
            var app = builder.Build();
            app.UsePrivateCoachMcpBoundary();
            app.UseCors();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapPrivateCoachMcp();
            app.MapPost("/owner-approve", () => Results.Ok()).RequireAuthorization(PresentationDependencyInjection.RunnerPolicy);
            await app.StartAsync();
            var client = app.GetTestClient();
            client.BaseAddress = new Uri(Resource);
            return new(app, client, app.Services.GetRequiredService<FakePilot>());
        }

        public Task<HttpResponseMessage> SendAsync(string method, object? parameters = null, string? token = null,
            string? origin = null, string? hostName = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, PrivateCoachMcpOptions.EndpointPath);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            request.Headers.Add("MCP-Protocol-Version", "2025-11-25");
            if (token is not null) request.Headers.Authorization = new("Bearer", token);
            if (origin is not null) request.Headers.Add("Origin", origin);
            if (hostName is not null) request.Headers.Host = hostName;
            parameters ??= method == "initialize"
                ? new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "isolated-test", version = "1.0" } }
                : new { };
            request.Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters }),
                Encoding.UTF8, "application/json");
            return Client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }

    private sealed class FakePilot(IHttpContextAccessor context) : IPrivateCoachPilot
    {
        public Task<PrivateCoachPilotDto> SetConsentAsync(PrivateCoachPilotConsentRequest input, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An MCP tool cannot call an owner permission endpoint.");
        public Task<PrivateCoachPilotDto> AddBenchmarkAsync(PrivateCoachPilotBenchmarkRequest input, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An MCP tool cannot author owner benchmark evidence.");
        public Task<PrivateCoachPilotDto> DeleteBenchmarkAsync(Guid id, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An MCP tool cannot delete owner benchmark evidence.");
        public Task<PrivateCoachPilotApplyDto> UndoAsync(PrivateCoachPilotUndoRequest input, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An MCP tool cannot approve an owner undo.");
        public Task<PrivateCoachPilotPreviewDto> ReviewAsync(PrivateCoachPilotApplyRequest input, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An MCP tool cannot open the owner's review.");
        internal static readonly Guid PlanId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        private static readonly TrainingPlanDto Plan = new(new(null, "Synthetic test race", new(2027, 2, 1), 10),
            DistanceCategory.TenK, TimeSpan.FromHours(1), 360, new(2026, 12, 7), [], [], [])
        { IsPrivate = true };
        private static readonly PrivateCoachPilotDto Context = new(PlanId, new(true, false), [],
            PrivateTrainingOutlook.Assess(10, 3600, new(2026, 12, 7), []), Plan, [], [], [], null);
        public bool AssistantConsent { get; set; } = true;
        public bool PrivatePlan { get; set; } = true;
        public int AccessChecks { get; private set; }
        public int ContextReads { get; private set; }
        public int Previews { get; private set; }
        public int Applies { get; private set; }
        public bool AllCallsWereAssistant { get; private set; } = true;

        public Task EnsureAssistantAccessAsync(CancellationToken cancellationToken)
        {
            AccessChecks++;
            if (context.HttpContext?.User.FindFirstValue("oid") != Owner || !PrivatePlan)
                throw new NotFoundException("pilot", "synthetic");
            if (!AssistantConsent) throw new ForbiddenException("assistant_consent_required", "Assistant access is off.");
            return Task.CompletedTask;
        }

        public Task<PrivateCoachPilotDto> ReadContextAsync(bool assistant, CancellationToken cancellationToken)
        {
            ContextReads++;
            AllCallsWereAssistant &= assistant;
            return Task.FromResult(Context);
        }

        public Task<PrivateCoachPilotPreviewDto> PreviewAsync(PrivateCoachPilotPreviewRequest input, bool assistant,
            CancellationToken cancellationToken)
        {
            Previews++;
            AllCallsWereAssistant &= assistant;
            return Task.FromResult(new PrivateCoachPilotPreviewDto("opaque-preview-test-token", new(2026, 12, 7, 10, 15, 0, TimeSpan.Zero), true, "Review this proposal.", Plan, Plan, input.Reason, true));
        }

        public Task<PrivateCoachPilotApplyDto> ApplyAsync(PrivateCoachPilotApplyRequest input, bool assistant,
            CancellationToken cancellationToken)
        {
            Applies++;
            AllCallsWereAssistant &= assistant;
            return Task.FromResult(new PrivateCoachPilotApplyDto(false, true, null, "Owner permission is required.", Context));
        }

        public Task<PrivateCoachPilotAvailabilityDto> ApplyAvailabilityAsync(PrivateCoachPilotAvailabilityRequest input,
            CancellationToken cancellationToken) =>
            throw new ForbiddenException("pilot_assistant_apply_required", "Bounded assistant changes are off.");
    }
}
