using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Auth.Sdk.Authorization;

/// <summary>
/// Refuses the endpoint, with 403, to every caller whose token carries <c>act</c>: a person's
/// token that another application's server (an actor, such as an MCP server) obtained through
/// the AuthSystem's token-exchange grant to act for that person (SDK 2.3). The same person's own
/// token passes, with whatever else the endpoint requires.
/// </summary>
/// <remarks>
/// <para>
/// A delegated token carries the person's own permissions in this application, so
/// <see cref="RequirePermissionAttribute"/> alone lets an actor do everything the person may.
/// Mark with this attribute every endpoint that must never run for an actor, whatever the person
/// may do there. On a controller class it covers every action; with other authorization attributes
/// every one must pass.
/// </para>
/// <para>
/// Mark first every endpoint that hands the caller a credential or a session (an API key, a personal
/// access token, an app password, a cookie sign-in), or that changes how the account signs in or is
/// recovered. Left unmarked, one of them lets an actor trade its delegated token for a credential
/// that carries no <c>act</c>, which no mark then refuses and which closing the application to the
/// actor does not take back.
/// </para>
/// <para>
/// It is an <see cref="AuthorizeAttribute"/> too: the host's default policy applies (an
/// authenticated caller), so an anonymous request is challenged (401). As with every
/// <see cref="AuthorizeAttribute"/>, an <see cref="AllowAnonymousAttribute"/> on the endpoint
/// switches it off. It needs no registration beyond <c>AddAuthorization()</c>: its requirement
/// handles itself.
/// </para>
/// <para>
/// For a minimal-API endpoint or a route group, pass an instance:
/// <c>group.RequireAuthorization(new DenyDelegatedAttribute())</c>.
/// </para>
/// <para>
/// Its refusal is enforced by ASP.NET Core's authorization middleware, the one that reads
/// <see cref="IAuthorizationRequirementData"/>: on controllers and their actions, minimal-API
/// endpoints and route groups, under endpoint routing. Where ASP.NET Core authorizes from
/// <see cref="IAuthorizeData"/> alone (a SignalR hub method, a Blazor component, MVC with endpoint
/// routing turned off) only the <see cref="AuthorizeAttribute"/> half applies and a delegated caller
/// passes: refuse there with <see cref="DelegationClaims.IsDelegated"/>. On a Razor Page, put it on
/// the page model class: ASP.NET Core does not apply authorization attributes on a page handler
/// method. A host that rebuilds the principal (a claims transformation, a token-validated event) must
/// carry <c>act</c> over, or no caller is delegated.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class DenyDelegatedAttribute : AuthorizeAttribute, IAuthorizationRequirementData
{
    private readonly DenyDelegatedRequirement _requirement = new();

    /// <inheritdoc />
    public IEnumerable<IAuthorizationRequirement> GetRequirements()
    {
        yield return _requirement;
    }
}

/// <summary>
/// The requirement behind <see cref="DenyDelegatedAttribute"/>: met when the caller carries no
/// <c>act</c> claim (<see cref="DelegationClaims.IsDelegated"/>). It handles itself, so the
/// framework runs it with no handler registered.
/// </summary>
/// <remarks>
/// It answers one question and does not require an authenticated caller: the attribute's
/// <see cref="AuthorizeAttribute"/> half does. A policy built by hand that adds this requirement adds
/// <c>RequireAuthenticatedUser()</c> too. A refusal fails the authorization with an
/// <see cref="AuthorizationFailureReason"/> whose <see cref="AuthorizationFailureReason.Handler"/> is
/// this requirement, so a host's <c>IAuthorizationMiddlewareResultHandler</c> can tell it from a
/// missing permission; the answer itself is the ordinary 403, with no body and no header added.
/// </remarks>
public sealed class DenyDelegatedRequirement : AuthorizationHandler<DenyDelegatedRequirement>, IAuthorizationRequirement
{
    /// <summary>The message of the failure reason a refusal records.</summary>
    internal const string FailureMessage =
        "The caller acts for the person through another application (its token carries act); this endpoint refuses delegated calls.";

    /// <inheritdoc />
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        DenyDelegatedRequirement requirement)
    {
        // Every instance in a policy is run by the framework, and each run visits every instance of
        // this type: answering for itself only keeps one decision, and one log line, per attribute.
        if (!ReferenceEquals(requirement, this))
        {
            return Task.CompletedTask;
        }

        if (!context.User.IsDelegated())
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        // The decision first, then the log line: nothing the logging does comes before the refusal.
        context.Fail(new AuthorizationFailureReason(this, FailureMessage));
        LogRefusal(context);
        return Task.CompletedTask;
    }

    /// <summary>
    /// One Information line naming the endpoint and the actor's application code, never the token.
    /// The logger comes from the request's services, since a requirement is built by its attribute,
    /// not by the container; outside a request nothing is logged.
    /// </summary>
    private static void LogRefusal(AuthorizationHandlerContext context)
    {
        if (context.Resource is not HttpContext httpContext)
        {
            return;
        }

        var logger = httpContext.RequestServices?.GetService<ILoggerFactory>()?.CreateLogger<DenyDelegatedRequirement>();
        logger?.LogInformation(
            "Delegated call refused at {Endpoint}: the actor is {Actor}",
            httpContext.GetEndpoint()?.DisplayName,
            context.User.GetActor() ?? "(not named)");
    }
}
