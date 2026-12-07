namespace StartLine.API.Mcp;

/// <summary>Reject untrusted hosts and browser origins before authentication, metadata discovery or protocol parsing.</summary>
internal sealed class PrivateCoachMcpBoundaryMiddleware(RequestDelegate next, PrivateCoachMcpOptions options)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments(PrivateCoachMcpOptions.EndpointPath)
            && !context.Request.Path.StartsWithSegments(PrivateCoachMcpOptions.MetadataPath))
        {
            await next(context);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        if (!options.Enabled)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var resource = options.Resource;
        if (!string.Equals(context.Request.Scheme, resource.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(context.Request.Host.Host, resource.Host, StringComparison.OrdinalIgnoreCase)
            || (context.Request.Host.Port ?? 443) != resource.Port
            || context.Request.PathBase.HasValue)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var origins = context.Request.Headers.Origin;
        if (origins.Count > 0 && (origins.Count != 1 || origins[0] is not { } origin
            || !options.AllowedOrigins.Contains(origin, StringComparer.Ordinal)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        // Bearer credentials are accepted only in Authorization. The SDK's stateless transport never creates cookies
        // or an MCP session, and token-bearing query strings are rejected rather than silently ignored.
        if (context.Request.Query.ContainsKey("access_token"))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (context.Request.Path.Equals(new PathString(PrivateCoachMcpOptions.EndpointPath)))
        {
            context.Response.OnStarting(() =>
            {
                if (context.Response.StatusCode == StatusCodes.Status401Unauthorized)
                {
                    context.Response.Headers.WWWAuthenticate =
                        $"Bearer resource_metadata=\"{options.MetadataUri.AbsoluteUri}\", scope=\"{options.AuthorizationScope}\"";
                }

                return Task.CompletedTask;
            });
        }

        await next(context);
    }
}
