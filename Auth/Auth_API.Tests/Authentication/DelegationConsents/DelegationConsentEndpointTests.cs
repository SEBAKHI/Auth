using System.Net;
using System.Reflection;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Features.Authentication.DelegationConsents;
using Auth.Domain.Errors;
using Auth_API.Common.FirstParty;
using Auth_API.Modules.Authentication.Controllers;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using static Auth_API.Tests.Authentication.FirstParty.FirstPartyHost;

namespace Auth_API.Tests.Authentication.DelegationConsents;

/// <summary>
/// OI-293 P5 (C4, C5, C2's resume value): the consent page's two endpoints on the real controller,
/// and the resume's <c>deny_consent</c>. Cookie-authenticated like the organization step: anonymous
/// to the framework, behind the first-party Origin barrier, throttled.
/// </summary>
public class DelegationConsentEndpointTests
{
    private const string Path = "/api/v1/auth/delegation-consent";
    private static readonly string Handle = new('a', 64);
    private static readonly string Body = $$"""{"clientId":"MCP","authRequest":"{{Handle}}"}""";

    private static MethodInfo Action(string name) =>
        typeof(AuthController).GetMethod(name) ?? throw new InvalidOperationException(name);

    [Theory]
    [InlineData(nameof(AuthController.GetDelegationConsent), "sign-in-page")]
    [InlineData(nameof(AuthController.GrantDelegationConsent), "login")]
    public void BothActions_AreCookieAuthenticated_OriginGuarded_AndThrottled(string action, string policy)
    {
        var method = Action(action);

        method.GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull(
            "the browser arrives with the single sign-on cookie, not a bearer token");
        method.GetCustomAttribute<AuthorizeAttribute>().Should().BeNull();
        method.GetCustomAttribute<RequireFirstPartyOriginAttribute>().Should().NotBeNull(
            "a cookie credential needs the first-party Origin barrier");
        method.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName.Should().Be(policy);
    }

    [Theory]
    [InlineData(Sibling)]
    [InlineData(Apex)]
    [InlineData("null")]
    public async Task Post_FromAnOriginThatIsNotFirstParty_IsRefused_BeforeTheHandler(string origin)
    {
        await using var host = await StartAsync([ConsoleApp, AccountsApp], cookieEnabled: false);

        var response = await host.PostAsync(Path, Body, origin: origin, cookies: ["auth_idp=session-cookie"]);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ProblemCodeAsync(response)).Should().Be(AuthErrors.FirstPartyOriginRequired.Code);
        host.Sender.Verify(
            s => s.Send(It.IsAny<GrantDelegationConsentCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Post_ForwardsTheCookieTheClientAndTheHandle_Only_AndAnswers204()
    {
        await using var host = await StartAsync([ConsoleApp, AccountsApp], cookieEnabled: false);
        GrantDelegationConsentCommand? sent = null;
        host.Sender
            .Setup(s => s.Send(It.IsAny<GrantDelegationConsentCommand>(), It.IsAny<CancellationToken>()))
            .Callback((IRequest<ErrorOr<GrantDelegationConsentResult>> command, CancellationToken _) =>
                sent = (GrantDelegationConsentCommand)command)
            .ReturnsAsync((ErrorOr<GrantDelegationConsentResult>)GrantDelegationConsentResult.Granted);

        // Members the page has no business sending are ignored: nothing reads them.
        var response = await host.PostAsync(
            Path,
            $$"""{"clientId":"MCP","authRequest":"{{Handle}}","redirectOrigin":"https://evil.example.com","applicationId":"{{Guid.NewGuid()}}","userId":"{{Guid.NewGuid()}}"}""",
            origin: AccountsApp,
            cookies: ["auth_idp=session-cookie"]);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        sent.Should().NotBeNull();
        sent!.IdpSessionToken.Should().Be("session-cookie");
        sent.ClientId.Should().Be("MCP");
        sent.AuthorizationRequestHandle.Should().Be(Handle);
    }

    [Fact]
    public async Task Post_WhenTheHandlerSaysSignIn_Is401()
    {
        await using var host = await StartAsync([ConsoleApp, AccountsApp], cookieEnabled: false);
        host.Sender
            .Setup(s => s.Send(It.IsAny<GrantDelegationConsentCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<GrantDelegationConsentResult>)GrantDelegationConsentResult.SignIn);

        var response = await host.PostAsync(Path, Body, origin: AccountsApp, cookies: ["auth_idp=session-cookie"]);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ProblemCodeAsync(response)).Should().Be("Http.Unauthenticated");
    }

    [Fact]
    public async Task Get_ForwardsTheClientAndTheHandle_AndAnswersTheState_NotStored()
    {
        await using var host = await StartAsync([ConsoleApp, AccountsApp], cookieEnabled: false);
        GetDelegationConsentQuery? sent = null;
        host.Sender
            .Setup(s => s.Send(It.IsAny<GetDelegationConsentQuery>(), It.IsAny<CancellationToken>()))
            .Callback((IRequest<ErrorOr<DelegationConsentStateResult>> query, CancellationToken _) =>
                sent = (GetDelegationConsentQuery)query)
            .ReturnsAsync((ErrorOr<DelegationConsentStateResult>)new DelegationConsentStateResult(false,
                new DelegationConsentState("https://chat.example.com", "Assistant", "person@example.com",
                    [new DelegationConsentTarget("CRM", "Customers")])));

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Path}?clientId=MCP&authRequest={Handle}");
        request.Headers.TryAddWithoutValidation("Origin", AccountsApp);
        request.Headers.TryAddWithoutValidation("Cookie", "auth_idp=session-cookie");
        var response = await host.Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var json = await JsonAsync(response);
        json.GetProperty("programOrigin").GetString().Should().Be("https://chat.example.com");
        json.GetProperty("applications")[0].GetProperty("name").GetString().Should().Be("Customers");
        sent!.ClientId.Should().Be("MCP");
        sent.AuthorizationRequestHandle.Should().Be(Handle);
        sent.IdpSessionToken.Should().Be("session-cookie");
    }

    [Theory]
    [InlineData("&deny_consent=true", true)]
    [InlineData("&deny_consent=TRUE", false)]
    [InlineData("&deny_consent=1", false)]
    [InlineData("", false)]
    public async Task Resume_PassesTheConsentPagesNo_OnlyAsExactlyTrue(string query, bool expected)
    {
        await using var host = await StartAsync([ConsoleApp, AccountsApp], cookieEnabled: false);
        ResumeAuthorizationCommand? sent = null;
        host.Sender
            .Setup(s => s.Send(It.IsAny<ResumeAuthorizationCommand>(), It.IsAny<CancellationToken>()))
            .Callback((IRequest<ErrorOr<AuthorizeResult>> command, CancellationToken _) =>
                sent = (ResumeAuthorizationCommand)command)
            .ReturnsAsync((ErrorOr<AuthorizeResult>)new AuthorizeResult { RedirectUrl = "https://app.example.com/cb?error=access_denied" });

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"/api/v1/auth/authorize/resume?client_id=MCP&auth_request={Handle}{query}");
        await host.Client.SendAsync(request);

        sent.Should().NotBeNull();
        sent!.DenyConsent.Should().Be(expected);
        sent.Handle.Should().Be(Handle);
    }
}
