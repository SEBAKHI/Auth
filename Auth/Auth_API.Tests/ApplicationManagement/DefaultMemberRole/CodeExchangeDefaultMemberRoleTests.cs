using System.Security.Cryptography;
using System.Text;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.TokenExchange;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using ApplicationEntity = Auth.Domain.Entities.Application;

namespace Auth_API.Tests.ApplicationManagement.DefaultMemberRole;

/// <summary>
/// OI-293 P3, T4: the authorization code exchange is one of the two ways a person enters an
/// application, so it gives the default role there: after every refusal that decides whether the
/// person may enter (entitlement, the IdP session, the two-step requirement), and before the token
/// is built, so the token's claims already carry the role. A refused entry gives nothing.
/// </summary>
/// <remarks>Deliberate break B3: call the grant before the two-step gate; the two-step test turns red.</remarks>
public class CodeExchangeDefaultMemberRoleTests
{
    private const string ClientId = "SHOP";
    private const string RedirectUri = "https://shop.example.com/callback";
    private static readonly string Verifier = new('v', 43);

    private readonly Mock<IAuthorizationCodeRepository> _codes = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationAccessRepository> _access = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IIdpSessionRepository> _idpSessions = new();
    private readonly FakeCredentialHasher _hashes = new();
    private readonly Mock<ILoginResponseBuilder> _builder = new();
    private readonly Mock<IDefaultMemberRoleGranter> _granter = new();
    private readonly IdentityProviderSettings _settings = new()
    {
        ApplicationMfaEnforcement = nameof(ApplicationMfaEnforcementMode.Enforce)
    };
    private readonly List<string> _calls = [];
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _idpSessionId = Guid.NewGuid();
    private ApplicationEntity _application = null!;

    public CodeExchangeDefaultMemberRoleTests()
    {
        _access.Setup(r => r.IsUserEntitledAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _users.Setup(r => r.GetByIdAsync(_userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(id: _userId));
        _builder
            .Setup(b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(),
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<bool>(), It.IsAny<Guid?>(), It.IsAny<bool>()))
            .Callback(() => _calls.Add("build"))
            .ReturnsAsync(new LoginResponse
            {
                Token = new TokenResponse { AccessToken = "access-jwt", RefreshToken = "refresh", ExpiresIn = 900, RefreshExpiresIn = 604800 }
            });
        _granter
            .Setup(g => g.GrantOnEntryAsync(It.IsAny<ApplicationEntity>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add("grant"))
            .Returns(Task.CompletedTask);

        Arrange(AuthenticationMethods.Password.With(AuthenticationMethods.Totp), requireTwoFactor: true);
    }

    private static string S256(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private void Arrange(AuthenticationMethods methods, bool requireTwoFactor, bool idpSessionRevoked = false)
    {
        _application = new ApplicationEntity(
            Guid.NewGuid(), ClientId, "Shop", null, "https://shop.example.com", null, null,
            isActive: true, allowSelfRegistration: false, requireTwoFactor: requireTwoFactor,
            requireEmailVerification: false, sessionTimeoutMinutes: 60, maxConcurrentSessions: 5,
            DateTime.UtcNow, Guid.NewGuid(), null, null, ApplicationAccessMode.Everyone);
        _application.LoadDefaultMemberRole(Guid.NewGuid());
        _applications.Setup(r => r.GetByCodeAsync(ClientId, It.IsAny<CancellationToken>())).ReturnsAsync(_application);

        _idpSessions.Setup(r => r.GetByIdAsync(_idpSessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdpSession(
                _idpSessionId, _userId, "idp-hash", DateTime.UtcNow, DateTime.UtcNow.AddHours(10),
                idpSessionRevoked ? DateTime.UtcNow : null, null, null,
                authMethods: methods.ToStored()));

        _hashes.Map("plain-code", "code-hash");
        var code = AuthorizationCode.Create(
            _application.Id, _userId, "code-hash", RedirectUri, S256(Verifier), TimeSpan.FromSeconds(60),
            "127.0.0.1", ScopeSet.OpenIdOnly, idpSessionId: _idpSessionId);
        _codes.Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(code);
    }

    private Task<ErrorOr.ErrorOr<OAuthTokenResponse>> Exchange() =>
        new ExchangeAuthorizationCodeCommandHandler(
                _codes.Object, _applications.Object, _access.Object, _users.Object, _idpSessions.Object, _hashes,
                _builder.Object, new Mock<ICredentialRevocationService>().Object, Mock.Of<IClientAuthenticator>(),
                _granter.Object, TestHelpers.CreateOptions(_settings),
                NullLogger<ExchangeAuthorizationCodeCommandHandler>.Instance)
            .Handle(
                new ExchangeAuthorizationCodeCommand("plain-code", RedirectUri, ClientId, Verifier, "127.0.0.1", "agent"),
                CancellationToken.None);

    private void VerifyNoGrant() =>
        _granter.Verify(g => g.GrantOnEntryAsync(It.IsAny<ApplicationEntity>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never, "a refused entry gives nothing");

    [Fact]
    public async Task AnAdmittedEntry_GivesTheRole_BeforeTheTokenIsBuilt()
    {
        var result = await Exchange();

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        _granter.Verify(g => g.GrantOnEntryAsync(_application, _userId, It.IsAny<CancellationToken>()), Times.Once);
        _calls.Should().Equal(["grant", "build"], "the token's claims are read inside the build, so they carry the role");
    }

    [Fact]
    public async Task APersonNoLongerEntitled_IsRefused_AndGivenNothing()
    {
        _access.Setup(r => r.IsUserEntitledAsync(_userId, _application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await Exchange();

        result.FirstError.Code.Should().Be(ApplicationErrors.AccessDenied.Code);
        VerifyNoGrant();
    }

    [Fact]
    public async Task ACodeWhoseIdpSessionEnded_IsRefused_AndGivesNothing()
    {
        Arrange(AuthenticationMethods.Password.With(AuthenticationMethods.Totp), requireTwoFactor: true, idpSessionRevoked: true);

        var result = await Exchange();

        result.FirstError.Code.Should().Be(AuthErrors.AuthorizationCodeInvalid.Code);
        VerifyNoGrant();
    }

    [Fact]
    public async Task ASessionWithoutTheTwoStepsTheApplicationRequires_IsRefusedUnderEnforce_AndGivesNothing()
    {
        Arrange(AuthenticationMethods.Password, requireTwoFactor: true);

        var result = await Exchange();

        result.FirstError.Code.Should().Be(ApplicationErrors.TwoFactorRequired.Code);
        VerifyNoGrant();
        _calls.Should().BeEmpty("nothing is built either");
    }
}
