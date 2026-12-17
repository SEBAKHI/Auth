using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.AccountDeletion.RecoverAccountExternal;
using Auth.Application.Features.Authentication.ExternalLogin;
using Auth.Domain.Errors;
using Auth_API.Common;
using Auth_API.Modules.Authentication.Contracts;
using Auth_API.Modules.Authentication.Controllers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// S10 T-2: a successful provider sign-in or recovery spends its nonce, so the response
/// expires <c>auth_extnonce</c>; every error keeps it, because the pending-deletion and
/// two-step answers send the person back with the same token and nonce.
/// </summary>
/// <remarks>
/// Deliberate breaks, verified red: <c>Clear</c> removed from a success arm; <c>Clear</c>
/// called on an error arm; <c>Path = "/api"</c> in the options <c>Clear</c> uses.
/// </remarks>
public class ExternalNonceCookieClearTests
{
    private const string IssuedHash = "hash:issued-nonce";

    private readonly Mock<ISender> _sender = new();
    private readonly DefaultHttpContext _http = new() { RequestServices = GatewayForwarding.ResolverOnly() };

    private AuthController Controller()
    {
        var settings = new Mock<IOptionsSnapshot<IdentityProviderSettings>>();
        settings.Setup(s => s.Value).Returns(new IdentityProviderSettings());
        _http.Request.Headers.Cookie = $"{ExternalNonceCookie.Name}={IssuedHash}";
        return new AuthController(_sender.Object, settings.Object, NullLogger<AuthController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = _http },
            ProblemDetailsFactory = new StubProblemDetailsFactory(),
        };
    }

    private void ExternalLoginAnswers(ErrorOr<LoginResponse> answer) =>
        _sender.Setup(s => s.Send(It.IsAny<ExternalLoginCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(answer);

    private void RecoveryAnswers(ErrorOr<LoginResponse> answer) =>
        _sender.Setup(s => s.Send(It.IsAny<RecoverAccountExternalCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(answer);

    private static LoginResponse Signed() => new()
    {
        Token = new TokenResponse { AccessToken = "access", RefreshToken = "refresh", ExpiresIn = 900, RefreshExpiresIn = 86400 },
    };

    private static ExternalLoginRequest LoginRequest() =>
        new() { Provider = "google", IdToken = "id-token", Nonce = "issued-nonce" };

    private static RecoverAccountExternalRequest RecoveryRequest() =>
        new() { Provider = "google", IdToken = "id-token", Nonce = "issued-nonce" };

    /// <summary>The Set-Cookie line for the nonce cookie, or null when the response wrote none.</summary>
    private string? NonceSetCookie() =>
        _http.Response.Headers.SetCookie
            .Where(value => value is not null)
            .Select(value => value!)
            .SingleOrDefault(value => value.StartsWith(ExternalNonceCookie.Name + "=", StringComparison.Ordinal));

    private void ShouldHaveExpiredTheCookie()
    {
        var line = NonceSetCookie();
        line.Should().NotBeNull("a successful exit must expire the spent nonce");
        line.Should().StartWith(ExternalNonceCookie.Name + "=;")
            .And.Contain("expires=Thu, 01 Jan 1970", "an expired, empty cookie is how a browser is told to drop it");
    }

    [Fact]
    public async Task ExternalLogin_Success_ClearsNonceCookie()
    {
        ExternalLoginAnswers(Signed());

        var result = await Controller().ExternalLogin(LoginRequest(), CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>();
        ShouldHaveExpiredTheCookie();
    }

    [Fact]
    public async Task ExternalLogin_TwoFactorChallenge_ClearsNonceCookie()
    {
        // The challenge is a 200 too: the provider part of the sign-in is done, and the
        // second step never presents the nonce again.
        ExternalLoginAnswers(new LoginResponse { RequiresTwoFactor = true, TwoFactorChallengeToken = "challenge" });

        var result = await Controller().ExternalLogin(LoginRequest(), CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>();
        ShouldHaveExpiredTheCookie();
    }

    [Fact]
    public async Task ExternalLogin_PendingDeletion_KeepsNonceCookie()
    {
        // The recovery page resubmits this very token and nonce: the cookie must survive.
        ExternalLoginAnswers(UserErrors.AccountPendingDeletion(DateTime.UtcNow.AddDays(10)));

        var result = await Controller().ExternalLogin(LoginRequest(), CancellationToken.None);

        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        NonceSetCookie().Should().BeNull();
    }

    [Fact]
    public async Task ExternalLogin_NonceRejected_KeepsNonceCookie()
    {
        ExternalLoginAnswers(ExternalAuthErrors.NonceRequired);

        await Controller().ExternalLogin(LoginRequest(), CancellationToken.None);

        NonceSetCookie().Should().BeNull();
    }

    [Fact]
    public async Task RecoverExternal_Success_ClearsNonceCookie()
    {
        RecoveryAnswers(Signed());

        var result = await Controller().RecoverAccountExternal(RecoveryRequest(), CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>();
        ShouldHaveExpiredTheCookie();
    }

    [Fact]
    public async Task RecoverExternal_TwoFactorRequired_KeepsNonceCookie()
    {
        // The page asks for the code and sends the same token and nonce with it.
        RecoveryAnswers(UserErrors.TwoFactorRequired);

        var result = await Controller().RecoverAccountExternal(RecoveryRequest(), CancellationToken.None);

        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        NonceSetCookie().Should().BeNull();
    }

    /// <summary>
    /// A deletion that names another path or flag expires a different cookie and leaves
    /// the issued one alive. Everything but the value and its lifetime must match.
    /// </summary>
    [Fact]
    public void ExternalNonceCookie_Clear_MatchesAppendAttributes()
    {
        var issued = new DefaultHttpContext();
        ExternalNonceCookie.Apply(issued.Response, IssuedHash);
        var cleared = new DefaultHttpContext();
        ExternalNonceCookie.Clear(cleared.Response);

        var issuedAttributes = Attributes(issued.Response.Headers.SetCookie.Single()!);
        var clearedAttributes = Attributes(cleared.Response.Headers.SetCookie.Single()!);

        issuedAttributes.Should().Contain(["path=/", "secure", "samesite=lax", "httponly"]);
        clearedAttributes.Should().BeEquivalentTo(issuedAttributes);
    }

    private static List<string> Attributes(string setCookie) =>
        setCookie.Split(';', StringSplitOptions.TrimEntries)
            .Skip(1) // name=value
            .Where(part => !part.StartsWith("expires=", StringComparison.OrdinalIgnoreCase)
                && !part.StartsWith("max-age=", StringComparison.OrdinalIgnoreCase))
            .Select(part => part.ToLowerInvariant())
            .ToList();

    private sealed class StubProblemDetailsFactory : ProblemDetailsFactory
    {
        public override ProblemDetails CreateProblemDetails(
            HttpContext httpContext, int? statusCode = null, string? title = null, string? type = null,
            string? detail = null, string? instance = null) => new() { Status = statusCode };

        public override ValidationProblemDetails CreateValidationProblemDetails(
            HttpContext httpContext, Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary modelStateDictionary,
            int? statusCode = null, string? title = null, string? type = null, string? detail = null,
            string? instance = null) => new() { Status = statusCode };
    }
}
