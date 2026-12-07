namespace StartLine.API.Mcp;

/// <summary>Independent, opt-in transport settings. All ownership and consent checks remain in the application.</summary>
internal sealed class PrivateCoachMcpOptions
{
    public const string SectionName = "PrivateCoachPilot:Mcp";
    public const string EndpointPath = "/mcp/coach";
    public const string MetadataPath = "/.well-known/oauth-protected-resource/mcp/coach";
    public const string DefaultScope = "Coach.Mcp";

    public bool Enabled { get; set; }
    public string ResourceUri { get; set; } = "";
    public string AuthorizationServer { get; set; } = "";
    public string Scope { get; set; } = DefaultScope;
    public string AuthorizationScope { get; set; } = "";
    public string[] AllowedOrigins { get; set; } = [];

    /// <summary>The owner app's origin, for the review link an assistant hands back. The proposal goes in the fragment,
    /// which browsers never send to a server, so it stays out of request logs.</summary>
    public string AppOrigin { get; set; } = "https://taperday.run";

    public Uri Resource => new(ResourceUri, UriKind.Absolute);
    public Uri MetadataUri => new(Resource, MetadataPath);

    public void Validate(IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(AuthorizationScope))
            AuthorizationScope = $"api://{configuration["AzureAd:ClientId"]}/{Scope}";
        if (!Uri.TryCreate(AuthorizationScope, UriKind.Absolute, out var scopeUri)
            || scopeUri.Scheme is not ("api" or "https") || !string.IsNullOrEmpty(scopeUri.UserInfo)
            || !string.IsNullOrEmpty(scopeUri.Query) || !string.IsNullOrEmpty(scopeUri.Fragment)
            || !AuthorizationScope.EndsWith($"/{Scope}", StringComparison.Ordinal)
            || AuthorizationScope.Any(char.IsWhiteSpace) || AuthorizationScope.Any(c => c < '!' || c > '~' || c is '"' or '\\'))
            throw new InvalidOperationException("MCP authorisation requires one API-qualified delegated scope.");
        if (!configuration.GetValue<bool>("PrivateCoachPilot:Enabled")
            || !Guid.TryParse(configuration["PrivateCoachPilot:RunnerId"], out var runnerId) || runnerId == Guid.Empty)
        {
            throw new InvalidOperationException("MCP requires the single-owner PrivateCoachPilot and its configured RunnerId.");
        }

        if (string.IsNullOrWhiteSpace(configuration["AzureAd:ClientId"]))
        {
            throw new InvalidOperationException("MCP requires the API's configured Entra bearer authentication.");
        }

        if (!IsHttpsUri(ResourceUri, out var resource) || resource.AbsolutePath != EndpointPath)
        {
            throw new InvalidOperationException($"{SectionName}:ResourceUri must be the canonical HTTPS URL ending in {EndpointPath}.");
        }

        if (!IsHttpsUri(AuthorizationServer, out _))
        {
            throw new InvalidOperationException($"{SectionName}:AuthorizationServer must be the trusted Entra issuer's HTTPS URL.");
        }

        if (string.IsNullOrWhiteSpace(Scope) || Scope.Any(c => c < '!' || c > '~' || c is '"' or '\\')
            || string.Equals(Scope, configuration["AzureAd:Scope"] ?? PresentationDependencyInjection.DefaultScope, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{SectionName}:Scope must be one scope distinct from the runner application's scope.");
        }

        if (!IsHttpsUri(AppOrigin, out var app) || !string.Equals(AppOrigin, app.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{SectionName}:AppOrigin must be the owner app's exact HTTPS origin without a path.");
        }

        if (AllowedOrigins.Any(origin => !IsHttpsUri(origin, out var uri) || !string.Equals(origin, uri.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"{SectionName}:AllowedOrigins must contain exact HTTPS origins without paths.");
        }
    }

    private static bool IsHttpsUri(string value, out Uri uri) =>
        Uri.TryCreate(value, UriKind.Absolute, out uri!) && uri.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);
}
