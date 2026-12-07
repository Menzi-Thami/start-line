using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.PrivateCoachPilot;

namespace StartLine.API.Mcp;

internal sealed class PrivateCoachMcpAccessRequirement : IAuthorizationRequirement;

internal sealed class PrivateCoachMcpAccessHandler(
    IPrivateCoachPilot pilot, PrivateCoachMcpOptions options)
    : AuthorizationHandler<PrivateCoachMcpAccessRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context, PrivateCoachMcpAccessRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true || !HasScope(context.User, options.Scope)
            || !string.Equals(context.User.FindFirstValue("iss"), options.AuthorizationServer, StringComparison.Ordinal))
        {
            return;
        }

        // The application checks the configured owner, current private plan and live assistant consent on every
        // request, including initialize and tools/list. No provider data is loaded just to authorize a request.
        try
        {
            var cancellationToken = (context.Resource as HttpContext)?.RequestAborted ?? CancellationToken.None;
            await pilot.EnsureAssistantAccessAsync(cancellationToken);
            context.Succeed(requirement);
        }
        catch (NotFoundException)
        {
            context.Fail();
        }
        catch (ForbiddenException)
        {
            context.Fail();
        }
    }

    internal static bool HasScope(ClaimsPrincipal principal, string scope) =>
        principal.FindAll("scp").Concat(principal.FindAll("http://schemas.microsoft.com/identity/claims/scope"))
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(scope, StringComparer.Ordinal);
}
