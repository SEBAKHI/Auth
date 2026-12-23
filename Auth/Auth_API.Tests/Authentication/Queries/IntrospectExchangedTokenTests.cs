using System.Text.Json;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.IntrospectToken;
using Auth.Application.Features.MachineCredentialChecks;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Common.Authentication;
using Auth_API.Tests.Authentication.OidcUserInfo;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using AppEntity = Auth.Domain.Entities.Application;

namespace Auth_API.Tests.Authentication.Queries;

/// <summary>
/// OI-293 Part 3: introspection answers <c>act</c> for a token the token-exchange grant issued
/// (RFC 8693 §4.1), so an application that introspects sees that another application acts for
/// the person; and no <c>act</c> for any other token. Real tokens from the real token service.
/// </summary>
public sealed class IntrospectExchangedTokenTests : IDisposable
{
    private const string TargetCode = "CRM";

    private readonly UserInfoTokens _tokens = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly IntrospectTokenQueryHandler _handler;
    private readonly Auth.Domain.Entities.User _user = TestHelpers.CreateUser();
    private readonly AppEntity _caller = TestHelpers.CreateApplication(code: TargetCode);

    public IntrospectExchangedTokenTests()
    {
        _applications.Setup(r => r.GetByCodeAsync(_caller.Code, It.IsAny<CancellationToken>())).ReturnsAsync(_caller);
        _handler = new IntrospectTokenQueryHandler(
            new ApplicationAccessTokenValidator(_tokens.UserInfoParameters),
            _applications.Object,
            new AccessTokenRevocationCheck(new Mock<ITokenBlacklistService>().Object),
            new Mock<IRefreshTokenRepository>().Object,
            new Mock<IUserSessionRepository>().Object,
            new FakeCredentialHasher(),
            NullLogger<IntrospectTokenQueryHandler>.Instance);
    }

    public void Dispose() => _tokens.Dispose();

    private string Token(string? actor) => actor is null
        ? _tokens.Service.GenerateAccessToken(
            _user, ["crm:contacts:read"], ["crm-agent"], AccessTokenAuthentication.Unrecorded,
            sessionId: Guid.NewGuid(), audience: TargetCode, scope: "openid")
        : _tokens.Service.GenerateDelegatedAccessToken(
            _user, new TokenClaims(["crm-agent"], ["crm:contacts:read"], [], null), Guid.NewGuid(), TargetCode, "openid", actor,
            DateTime.UtcNow.AddMinutes(5), requestsPerMinutePerPerson: 60);

    private async Task<IntrospectTokenResponse> Introspect(string token) =>
        (await _handler.Handle(
            new IntrospectTokenQuery(new MachineCredentialCaller(_caller.Code, MachineClients.Scopes.TokensIntrospect), token, TokenTypeHint.AccessToken),
            CancellationToken.None)).Value;

    [Fact]
    public async Task Handle_AnExchangedToken_IsActive_AndNamesItsActor()
    {
        var response = await Introspect(Token(actor: "MCP"));

        response.Active.Should().BeTrue();
        response.Act.Should().NotBeNull();
        response.Act!.Sub.Should().Be("MCP");
        var json = JsonSerializer.SerializeToElement(response);
        json.GetProperty("act").ValueKind.Should().Be(JsonValueKind.Object);
        json.GetProperty("act").GetProperty("sub").GetString().Should().Be("MCP");
        json.TryGetProperty(JwtClaimNames.DelegatedRequestsPerMinute, out _).Should().BeFalse(
            "OI-309: introspection is unchanged; the rate limit is the actor's to read from the token");
    }

    [Fact]
    public async Task Handle_ATokenOfTheApplicationsOwnSignIn_IsActive_WithNoActor()
    {
        var response = await Introspect(Token(actor: null));

        response.Active.Should().BeTrue();
        response.Act.Should().BeNull();
        JsonSerializer.SerializeToElement(response).TryGetProperty("act", out _).Should().BeFalse("no act is written for a token without one");
    }

    [Theory]
    [InlineData("MCP")]
    // A string holding JSON text is still a string, not an object (REVIEW 194 F7).
    [InlineData("{\"sub\":\"MCP\"}")]
    public async Task Handle_ATokenWhoseActIsNotAnObject_IsActive_WithNoActorGuessed(string act)
    {
        var token = _tokens.Custom(_user.Id, descriptor =>
        {
            descriptor.Audience = TargetCode;
            descriptor.Claims["act"] = act;
        });

        var response = await Introspect(token);

        response.Active.Should().BeTrue();
        response.Act.Should().BeNull();
    }
}
