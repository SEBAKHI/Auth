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
using ErrorOr;
using Microsoft.Extensions.Logging.Abstractions;
using AppEntity = Auth.Domain.Entities.Application;
using RefreshTokenEntity = Auth.Domain.Entities.RefreshToken;

namespace Auth_API.Tests.Authentication.Queries;

/// <summary>
/// Introspection answers an application's own server about its own tokens only (OI-128 PR B,
/// owner decision D-128-6 (a)): an access token issued to the caller, validated by the userinfo
/// scheme's own parameters and reached by no revocation, or a refresh token of the caller's. Every
/// other token, a platform token included, is inactive. Real tokens from the real token service,
/// validated by the real <see cref="ApplicationAccessTokenValidator"/> over the userinfo profile.
/// </summary>
public sealed class IntrospectOwnTokensTests : IDisposable
{
    private readonly UserInfoTokens _tokens = new();
    private readonly Mock<ITokenBlacklistService> _blacklist = new();
    private readonly Mock<IRefreshTokenRepository> _refreshTokens = new();
    private readonly Mock<IUserSessionRepository> _sessions = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly IntrospectTokenQueryHandler _handler;

    private readonly Auth.Domain.Entities.User _user = TestHelpers.CreateUser();
    private readonly AppEntity _caller = TestHelpers.CreateApplication(code: UserInfoTokens.Application.ToUpperInvariant());
    private readonly AppEntity _other = TestHelpers.CreateApplication(code: "OTHER");

    public IntrospectOwnTokensTests()
    {
        _applications
            .Setup(r => r.GetByCodeAsync(_caller.Code, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_caller);

        _handler = new IntrospectTokenQueryHandler(
            new ApplicationAccessTokenValidator(_tokens.UserInfoParameters),
            _applications.Object,
            new AccessTokenRevocationCheck(_blacklist.Object),
            _refreshTokens.Object,
            _sessions.Object,
            new FakeCredentialHasher(),
            NullLogger<IntrospectTokenQueryHandler>.Instance);
    }

    public void Dispose() => _tokens.Dispose();

    private async Task<ErrorOr<IntrospectTokenResponse>> Introspect(
        string token,
        TokenTypeHint? hint = TokenTypeHint.AccessToken,
        string? scope = MachineClients.Scopes.TokensIntrospect) =>
        await _handler.Handle(
            new IntrospectTokenQuery(new MachineCredentialCaller(_caller.Code, scope), token, hint),
            CancellationToken.None);

    [Fact]
    public async Task Handle_OwnApplicationsAccessToken_IsActive_WithWhatTheTokenCarries()
    {
        var response = (await Introspect(_tokens.ForApplication(_user, "openid profile"))).Value;

        response.Active.Should().BeTrue();
        response.Sub.Should().Be(_user.Id.ToString());
        response.Aud.Should().Be(UserInfoTokens.Application);
        response.ClientId.Should().Be(UserInfoTokens.Application);
        response.Scope.Should().Be("openid profile");
        response.Jti.Should().NotBeNullOrEmpty();
        response.Exp.Should().NotBeNull();
        response.Roles.Should().Equal("customer");
        response.Permissions.Should().Equal("shop:customers:read");
    }

    [Fact]
    public async Task Handle_AnotherApplicationsAccessToken_IsInactive()
    {
        var response = (await Introspect(_tokens.ForApplication(_user, "openid", audience: "other"))).Value;

        response.Active.Should().BeFalse("a token issued to another application is not the caller's business");
        response.Sub.Should().BeNull("an inactive answer carries nothing else (RFC 7662 §2.2)");
    }

    [Fact]
    public async Task Handle_APlatformAccessToken_IsInactive()
    {
        (await Introspect(_tokens.ForPlatform(_user))).Value.Active.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_OwnAccessToken_AfterItsSessionEnded_IsInactive()
    {
        var sessionId = Guid.NewGuid();
        var token = _tokens.ForApplication(_user, "openid", sessionId: sessionId);
        (await Introspect(token)).Value.Active.Should().BeTrue();

        _blacklist.Setup(b => b.IsSessionBlacklisted(sessionId.ToString())).Returns(true);

        (await Introspect(token)).Value.Active.Should().BeFalse("the platform's own API refuses it from the sign-out on");
    }

    [Fact]
    public async Task Handle_OwnAccessToken_AfterTheUsersSignOutOfEverything_IsInactive()
    {
        var token = _tokens.ForApplication(_user, "openid");
        _blacklist.Setup(b => b.AreUserTokensBlacklisted(_user.Id, It.IsAny<DateTime>())).Returns(true);

        (await Introspect(token)).Value.Active.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_OwnAccessToken_WhoseJtiIsBlacklisted_IsInactive()
    {
        _blacklist.Setup(b => b.IsTokenBlacklisted(It.IsAny<string>())).Returns(true);

        (await Introspect(_tokens.ForApplication(_user, "openid"))).Value.Active.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_OwnRefreshToken_IsActive_AndAnotherClientsIsNot()
    {
        var live = LiveSession();
        var own = TestHelpers.CreateRefreshToken(userId: _user.Id, applicationId: _caller.Id, sessionId: live);
        var other = TestHelpers.CreateRefreshToken(applicationId: _other.Id, sessionId: live);
        var platform = TestHelpers.CreateRefreshToken(applicationId: null, sessionId: live);
        var revoked = TestHelpers.CreateRefreshToken(applicationId: _caller.Id, revokedAt: DateTime.UtcNow.AddMinutes(-1), sessionId: live);
        var expired = TestHelpers.CreateRefreshToken(applicationId: _caller.Id, expiresAt: DateTime.UtcNow.AddMinutes(-1), sessionId: live);
        Stored(new()
        {
            ["own"] = own, ["other"] = other, ["platform"] = platform, ["revoked"] = revoked, ["expired"] = expired,
        });

        var active = (await Introspect("own", TokenTypeHint.RefreshToken)).Value;
        active.Active.Should().BeTrue();
        active.Sub.Should().Be(_user.Id.ToString());
        active.ClientId.Should().Be(_caller.Code);

        foreach (var token in new[] { "other", "platform", "revoked", "expired", "unknown" })
        {
            (await Introspect(token, TokenTypeHint.RefreshToken)).Value.Active.Should().BeFalse(token);
        }
    }

    /// <summary>
    /// OI-114 T15: a refresh token whose session has ended renews nothing, so it is not active either, although the
    /// token itself is still neither revoked nor expired. The same for one whose session has no row, and one that names
    /// none: the refresh grant refuses all three.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the session not asked.</remarks>
    [Theory]
    [InlineData("ended")]
    [InlineData("without a row")]
    [InlineData("not named")]
    public async Task Handle_OwnRefreshToken_WhoseSessionCannotRenew_IsInactive(string session)
    {
        Guid? sessionId = session switch
        {
            "ended" => LiveSession(isActive: false),
            "without a row" => Guid.NewGuid(),
            _ => null,
        };
        var token = TestHelpers.CreateRefreshToken(userId: _user.Id, applicationId: _caller.Id, sessionId: sessionId);
        token.IsRevoked.Should().BeFalse();
        Stored(new() { ["own"] = token });

        var response = (await Introspect("own", TokenTypeHint.RefreshToken)).Value;

        response.Active.Should().BeFalse();
        response.Sub.Should().BeNull("an inactive answer says nothing more");
    }

    private Guid LiveSession(bool isActive = true)
    {
        var session = TestHelpers.CreateUserSession(userId: _user.Id, isActive: isActive);
        _sessions.Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        return session.Id;
    }

    private void Stored(Dictionary<string, RefreshTokenEntity> byToken) =>
        _refreshTokens
            .Setup(r => r.GetByTokenHashAsync(It.IsAny<Auth.Domain.ValueObjects.CredentialHashCandidates>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Auth.Domain.ValueObjects.CredentialHashCandidates candidates, CancellationToken _) =>
                byToken.FirstOrDefault(pair => candidates.ValuesFor(CredentialPurpose.RefreshToken)
                    .Contains(new FakeCredentialHasher().Hash(CredentialPurpose.RefreshToken, pair.Key))).Value);

    [Fact]
    public async Task Handle_EmptyToken_IsInactive()
    {
        (await Introspect(string.Empty, hint: null)).Value.Active.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_OwnAccessToken_PastItsExpiry_IsInactive()
    {
        string Own(DateTime expires) => _tokens.Custom(_user.Id, descriptor =>
        {
            descriptor.TokenType = "at+jwt";
            descriptor.IssuedAt = expires.AddMinutes(-15);
            descriptor.NotBefore = expires.AddMinutes(-15);
            descriptor.Expires = expires;
        });

        // The same token, still alive, is active: only its lifetime differs.
        (await Introspect(Own(DateTime.UtcNow.AddMinutes(10)))).Value.Active.Should().BeTrue();
        (await Introspect(Own(DateTime.UtcNow.AddMinutes(-10)))).Value.Active.Should().BeFalse();
    }

    [Theory]
    [InlineData("not-a-token")]
    [InlineData("a.b.c")]
    [InlineData("eyJhbGciOiJub25lIn0.eyJzdWIiOiJ4In0.")]
    public async Task Handle_MalformedToken_IsInactive_WhateverTheHint(string token)
    {
        (await Introspect(token)).Value.Active.Should().BeFalse();
        (await Introspect(token, hint: null)).Value.Active.Should().BeFalse();
        (await Introspect(token, TokenTypeHint.RefreshToken)).Value.Active.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_CallerWithoutTheScope_IsRefused_BeforeTheTokenIsRead()
    {
        var result = await Introspect(_tokens.ForApplication(_user, "openid"), scope: MachineClients.Scopes.ApiKeysValidate);

        result.FirstError.Code.Should().Be("Http.Forbidden");
        _blacklist.VerifyNoOtherCalls();
        _refreshTokens.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_CallerWhoseApplicationIsInactive_IsTheRevokedTokenAnswer()
    {
        _applications
            .Setup(r => r.GetByCodeAsync(_caller.Code, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateApplication(code: _caller.Code, isActive: false));

        (await Introspect(_tokens.ForApplication(_user, "openid"))).FirstError.Code.Should().Be("Http.TokenRevoked");
    }
}
