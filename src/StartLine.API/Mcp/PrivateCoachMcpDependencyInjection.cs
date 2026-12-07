using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.AspNetCore.Authentication;

namespace StartLine.API.Mcp;

internal static class PrivateCoachMcpDependencyInjection
{
    public const string PolicyName = "private-coach-mcp";
    private const string CorsPolicyName = "private-coach-mcp";

    public static IServiceCollection AddPrivateCoachMcp(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(PrivateCoachMcpOptions.SectionName).Get<PrivateCoachMcpOptions>() ?? new();
        services.AddSingleton(options);

        // A delegated assistant token can never use the browser application's owner approval endpoints, even if
        // an OAuth client mistakenly requests both scopes. This exclusion is useful even while MCP is disabled.
        services.PostConfigure<AuthorizationOptions>(authorization =>
        {
            var runnerPolicy = authorization.GetPolicy(PresentationDependencyInjection.RunnerPolicy);
            if (runnerPolicy is not null)
            {
                authorization.AddPolicy(PresentationDependencyInjection.RunnerPolicy,
                    new AuthorizationPolicyBuilder(runnerPolicy)
                        .RequireAssertion(context => !PrivateCoachMcpAccessHandler.HasScope(context.User, options.Scope))
                        .Build());
            }
        });

        if (!options.Enabled)
        {
            return services;
        }

        options.Validate(configuration);
        services.AddAuthentication().AddMcp(authentication =>
        {
            // Reuse the API's Microsoft.Identity.Web validator: the MCP SDK only supplies OAuth resource metadata
            // and challenges. It neither issues tokens nor accepts an arbitrary upstream assistant/provider token.
            authentication.ForwardAuthenticate = JwtBearerDefaults.AuthenticationScheme;
            authentication.ResourceMetadataUri = options.MetadataUri;
            authentication.ResourceMetadata = new()
            {
                Resource = options.ResourceUri,
                ResourceName = "Taperday private coaching pilot",
                AuthorizationServers = [options.AuthorizationServer],
                ScopesSupported = [options.AuthorizationScope],
                BearerMethodsSupported = ["header"],
            };
        });

        services.AddScoped<IAuthorizationHandler, PrivateCoachMcpAccessHandler>();
        services.AddAuthorizationBuilder().AddPolicy(PolicyName, policy => policy
            .AddAuthenticationSchemes(McpAuthenticationDefaults.AuthenticationScheme)
            .RequireAuthenticatedUser()
            .AddRequirements(new PrivateCoachMcpAccessRequirement()));
        services.AddCors(cors => cors.AddPolicy(CorsPolicyName, policy => policy
            .WithOrigins(options.AllowedOrigins)
            .WithMethods("POST")
            .WithHeaders("Content-Type", "Authorization", "MCP-Protocol-Version")
            .WithExposedHeaders("WWW-Authenticate")));

        // Prevent SDK diagnostic logging from including tool arguments/results. HTTP traces retain only their path.
        services.AddLogging(logging => logging.AddFilter("ModelContextProtocol", LogLevel.None));
        // Keep the assistant's context readable: workout types and coaching verdicts use the same enum names
        // as the owner API rather than unexplained numeric ordinals.
        var toolJson = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions);
        toolJson.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        services.AddMcpServer()
            .WithHttpTransport(transport => transport.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<PrivateCoachTools>(toolJson);
        return services;
    }

    public static IApplicationBuilder UsePrivateCoachMcpBoundary(this IApplicationBuilder app) =>
        app.UseMiddleware<PrivateCoachMcpBoundaryMiddleware>();

    public static IEndpointRouteBuilder MapPrivateCoachMcp(this IEndpointRouteBuilder endpoints)
    {
        if (endpoints.ServiceProvider.GetRequiredService<PrivateCoachMcpOptions>().Enabled)
        {
            endpoints.MapMcp(PrivateCoachMcpOptions.EndpointPath)
                .RequireAuthorization(PolicyName)
                .RequireCors(CorsPolicyName);
        }

        return endpoints;
    }
}
