using Auth.Domain.Constants;
using System.Security.Cryptography;
using System.Text;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.TokenExchange;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Authentication.Commands;

/// <summary>
/// Unit tests for ExchangeAuthorizationCodeCommandHandler.
/// </summary>
public class ExchangeAuthorizationCodeCommandHandlerTests
{
    private const string ClientId = "CRM";
    private const string RedirectUri = "https://app.example.com/callback";
    private static readonly string Verifier = new('v', 43);
    private static readonly string Challenge = ComputeS256(Verifier);

    private readonly Mock<IAuthorizationCodeRepository> _authorizationCodeRepositoryMock = new();
    private readonly Mock<IApplicationRepository> _applicationRepositoryMock = new();
    private readonly Mock<IApplicationAccessRepository> _applicationAccessRepositoryMock = new();
    private readonly Mock<IUserRepository> _userRepositoryMock = new();
    private readonly Mock<IIdpSessionRepository> _idpSessionRepositoryMock = new();
    private readonly FakeCredentialHasher _refreshTokenKeyServiceMock = new();
    private readonly Mock<ILoginResponseBuilder> _loginResponseBuilderMock = new();
    private readonly Mock<ICredentialRevocationService> _credentialRevocationMock = new();
    private readonly ExchangeAuthorizationCodeCommandHandler _handler;

    public ExchangeAuthorizationCodeCommandHandlerTests()
    {
        _applicationAccessRepositoryMock
            .Setup(r => r.IsUserEntitledAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // The IdP session a code was issued from still stands, unless a test ends it (OI-155).
        _idpSessionRepositoryMock
            .Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => new IdpSession(
                id, Guid.NewGuid(), "idp-hash", DateTime.UtcNow, DateTime.UtcNow.AddHours(10), null, null, null));

        _handler = new ExchangeAuthorizationCodeCommandHandler(
            _authorizationCodeRepositoryMock.Object,
            _applicationRepositoryMock.Object,
            _applicationAccessRepositoryMock.Object,
            _userRepositoryMock.Object,
            _idpSessionRepositoryMock.Object,
            _refreshTokenKeyServiceMock,
            _loginResponseBuilderMock.Object,
            _credentialRevocationMock.Object,
            Mock.Of<IClientAuthenticator>(), Mock.Of<Auth.Application.Interfaces.IDefaultMemberRoleGranter>(),
            TestAppMfa.Settings(),
            new Mock<ILogger<ExchangeAuthorizationCodeCommandHandler>>().Object);
    }

    private static string ComputeS256(string verifier)
    {
        return Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static ExchangeAuthorizationCodeCommand CreateCommand(
        string? code = "plain-code",
        string? redirectUri = RedirectUri,
        string? clientId = ClientId,
        string? codeVerifier = null)
    {
        return new ExchangeAuthorizationCodeCommand(
            code,
            redirectUri,
            clientId,
            codeVerifier ?? Verifier,
            "127.0.0.1",
            "TestAgent/1.0");
    }

    private (Auth.Domain.Entities.Application Application, AuthorizationCode Code, Guid UserId) SetupHappyPath(
        string codeChallenge,
        ScopeSet? grantedScopes = null)
    {
        var userId = Guid.NewGuid();
        var application = TestHelpers.CreateApplication(code: ClientId);

        _refreshTokenKeyServiceMock.Map("plain-code", "code-hash");

        var authorizationCode = AuthorizationCode.Create(
            application.Id, userId, "code-hash", RedirectUri, codeChallenge,
            TimeSpan.FromSeconds(60), "127.0.0.1", grantedScopes ?? ScopeSet.OpenIdOnly);

        _authorizationCodeRepositoryMock
            .Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(authorizationCode);
        _applicationRepositoryMock
            .Setup(r => r.GetByCodeAsync(ClientId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(application);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(id: userId));

        return (application, authorizationCode, userId);
    }

    [Fact]
    public async Task Handle_MissingCode_ReturnsAuthorizationCodeInvalid()
    {
        // Act
        var result = await _handler.Handle(CreateCommand(code: null), CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(AuthErrors.AuthorizationCodeInvalid);
    }

    [Fact]
    public async Task Handle_MalformedVerifier_ReturnsPkceVerificationFailed()
    {
        // Act — verifier below the RFC 7636 minimum length.
        var result = await _handler.Handle(CreateCommand(codeVerifier: "short"), CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(AuthErrors.PkceVerificationFailed);
    }

    [Fact]
    public async Task Handle_UnknownCode_ReturnsAuthorizationCodeInvalid()
    {
        // Arrange
        _refreshTokenKeyServiceMock.Map("plain-code", "code-hash");
        _authorizationCodeRepositoryMock
            .Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationCode?)null);
        _authorizationCodeRepositoryMock
            .Setup(r => r.GetByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationCode?)null);

        // Act
        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(AuthErrors.AuthorizationCodeInvalid);
    }

    [Fact]
    public async Task Handle_ReplayedCode_ReturnsAuthorizationCodeInvalid()
    {
        // Arrange — consume finds nothing, but the code exists as consumed.
        _refreshTokenKeyServiceMock.Map("plain-code", "code-hash");
        _authorizationCodeRepositoryMock
            .Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationCode?)null);

        var consumed = new AuthorizationCode(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "code-hash", RedirectUri,
            Challenge, DateTime.UtcNow.AddSeconds(-30), DateTime.UtcNow.AddSeconds(30),
            DateTime.UtcNow.AddSeconds(-5), "127.0.0.1");
        _authorizationCodeRepositoryMock
            .Setup(r => r.GetByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(consumed);

        // Act
        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(AuthErrors.AuthorizationCodeInvalid);
        // Every argument matched: an omitted optional one would match only its
        // default (null), and a call shaped like the exchange's would slip past.
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(),
                It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_ExpiredCode_ReturnsAuthorizationCodeInvalid()
    {
        // Arrange — the atomic consume can still return a row whose ExpiresAt
        // has passed; expiry is checked after consumption.
        _refreshTokenKeyServiceMock.Map("plain-code", "code-hash");

        var expired = new AuthorizationCode(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "code-hash", RedirectUri,
            Challenge, DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow.AddMinutes(-1),
            DateTime.UtcNow, "127.0.0.1");
        _authorizationCodeRepositoryMock
            .Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(expired);

        // Act
        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(AuthErrors.AuthorizationCodeInvalid);
    }

    [Fact]
    public async Task Handle_ClientMismatch_ReturnsInvalidClient()
    {
        // Arrange — the code belongs to a different application.
        SetupHappyPath(Challenge);
        var otherApplication = TestHelpers.CreateApplication(code: ClientId);
        _applicationRepositoryMock
            .Setup(r => r.GetByCodeAsync(ClientId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(otherApplication);

        // Act
        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(AuthErrors.InvalidClient);
    }

    [Fact]
    public async Task Handle_RedirectUriMismatch_ReturnsInvalidRedirectUri()
    {
        // Arrange
        SetupHappyPath(Challenge);

        // Act
        var result = await _handler.Handle(
            CreateCommand(redirectUri: "https://app.example.com/other"),
            CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(AuthErrors.InvalidRedirectUri);
    }

    [Fact]
    public async Task Handle_WrongVerifier_ReturnsPkceVerificationFailed()
    {
        // Arrange — well-formed verifier that does not hash to the challenge.
        SetupHappyPath(Challenge);

        // Act
        var result = await _handler.Handle(
            CreateCommand(codeVerifier: new string('w', 43)),
            CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(AuthErrors.PkceVerificationFailed);
    }

    [Theory]
    [InlineData(5, 15)]
    [InlineData(100, null)]
    public async Task Handle_AutomaticallyLockedUser_Exchanges(int failedLoginAttempts, int? lockedForMinutes)
    {
        // X12, LK2.5: the exchange renews a session the owner already holds, so a
        // lock raised by wrong passwords does not refuse it; and it lifts nothing
        // (passwordProven false, BuildAsyncCallersRepairGuardTests).
        var (_, _, userId) = SetupHappyPath(Challenge);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(
                id: userId,
                status: UserStatus.Locked,
                failedLoginAttempts: failedLoginAttempts,
                lockoutEnd: lockedForMinutes is { } minutes ? DateTime.UtcNow.AddMinutes(minutes) : null));
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                It.Is<User>(u => u.Id == userId), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(),
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(new LoginResponse
            {
                Token = new TokenResponse { AccessToken = "access-jwt", RefreshToken = "refresh-token", ExpiresIn = 900, RefreshExpiresIn = 604800 },
            });

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(
                It.Is<User>(u => u.Id == userId), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(), false, It.IsAny<CancellationToken>(),
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_LockedUser_ReturnsAccountLocked()
    {
        // Arrange
        var (_, code, userId) = SetupHappyPath(Challenge);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(id: userId, status: UserStatus.Locked));

        // Act
        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(UserErrors.AccountLocked);
    }

    [Fact]
    public async Task Handle_ValidExchange_ReturnsOAuthTokensWithoutIdpSession()
    {
        // Arrange
        var (_, _, userId) = SetupHappyPath(Challenge);

        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                It.Is<User>(u => u.Id == userId),
                "127.0.0.1",
                "TestAgent/1.0",
                // No device id: an OAuth token call has no browser storage to
                // have kept one in.
                null,
                It.IsAny<AuthenticationMethods>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>(),
                false,
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<bool>(),
                It.IsAny<Guid?>()))
            .ReturnsAsync(new LoginResponse
            {
                Token = new TokenResponse
                {
                    AccessToken = "access-jwt",
                    RefreshToken = "refresh-token",
                    ExpiresIn = 900,
                    RefreshExpiresIn = 604800
                },
                User = new UserInfo
                {
                    Id = userId,
                    Email = "u@test.com",
                    FirstName = "Test",
                    LastName = "User"
                }
            });

        // Act
        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.AccessToken.Should().Be("access-jwt");
        result.Value.TokenType.Should().Be("Bearer");
        result.Value.ExpiresIn.Should().Be(900);
        result.Value.RefreshToken.Should().Be("refresh-token");
        result.Value.RefreshExpiresIn.Should().Be(604800);

        // The token endpoint must never mint an IdP session (no browser there),
        // and the token must be scoped to THIS app (aud = client id) with the
        // app recorded on the refresh token so refreshes keep the same audience.
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(
                It.IsAny<User>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>(),
                false,
                ClientId,
                It.IsAny<Guid?>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<bool>(),
                It.IsAny<Guid?>()),
            Times.Once);
    }

    #region Entitlement gate

    [Fact]
    public async Task Handle_UnentitledUser_ReturnsAccessDenied()
    {
        // Arrange — entitlement was withdrawn between /authorize and /token.
        SetupHappyPath(Challenge);
        _applicationAccessRepositoryMock
            .Setup(r => r.IsUserEntitledAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(ApplicationErrors.AccessDenied);
    }

    [Fact]
    public async Task Handle_UnentitledUser_StillConsumesTheCode()
    {
        // Arrange
        SetupHappyPath(Challenge);
        _applicationAccessRepositoryMock
            .Setup(r => r.IsUserEntitledAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        await _handler.Handle(CreateCommand(), CancellationToken.None);

        // Assert — single-use means single-use. The code was spent before the
        // check, which is correct: the client must start a fresh round rather
        // than get a second chance at the same code.
        _authorizationCodeRepositoryMock.Verify(
            r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_UnentitledUser_MintsNoToken()
    {
        // Arrange
        SetupHappyPath(Challenge);
        _applicationAccessRepositoryMock
            .Setup(r => r.IsUserEntitledAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        await _handler.Handle(CreateCommand(), CancellationToken.None);

        // Assert
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(
                It.IsAny<User>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<bool>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<string?>(),
                It.IsAny<Guid?>(),
                It.IsAny<bool>(),
                It.IsAny<Guid?>()),
            Times.Never);
    }

    #endregion
    [Fact]
    public async Task Handle_ReplayedCode_RevokesTheSessionThatCodeIssued()
    {
        // The gap this closes. Detecting the replay and leaving the tokens alive
        // is the worst of both: the theft is recorded and the thief keeps working
        // access until the refresh token expires (RFC 6749 4.1.2).
        var sessionId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        _refreshTokenKeyServiceMock.Map("plain-code", "code-hash");
        _authorizationCodeRepositoryMock
            .Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationCode?)null);

        var consumed = new AuthorizationCode(
            Guid.NewGuid(), Guid.NewGuid(), userId, "code-hash", RedirectUri,
            Challenge, DateTime.UtcNow.AddSeconds(-30), DateTime.UtcNow.AddSeconds(30),
            DateTime.UtcNow.AddSeconds(-5), "127.0.0.1", sessionId);
        _authorizationCodeRepositoryMock
            .Setup(r => r.GetByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(consumed);

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.FirstError.Should().Be(AuthErrors.AuthorizationCodeInvalid);
        _credentialRevocationMock.Verify(
            s => s.TerminateSessionAsync(
                sessionId, consumed.UserId, null, TokenRevocationReasons.AuthorizationCodeReplay, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_ReplayedCode_WithNoIssuedSession_RevokesNothingAndStillRefuses()
    {
        // A code consumed before this column existed, or an exchange that died
        // between consuming and issuing. Nothing was minted, so there is nothing
        // to take back — and the caller must still be refused identically.
        _refreshTokenKeyServiceMock.Map("plain-code", "code-hash");
        _authorizationCodeRepositoryMock
            .Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationCode?)null);

        var consumed = new AuthorizationCode(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "code-hash", RedirectUri,
            Challenge, DateTime.UtcNow.AddSeconds(-30), DateTime.UtcNow.AddSeconds(30),
            DateTime.UtcNow.AddSeconds(-5), "127.0.0.1", issuedSessionId: null);
        _authorizationCodeRepositoryMock
            .Setup(r => r.GetByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(consumed);

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.FirstError.Should().Be(AuthErrors.AuthorizationCodeInvalid);
        _credentialRevocationMock.Verify(
            s => s.TerminateSessionAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _credentialRevocationMock.Verify(
            s => s.TerminateSessionAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<SessionEndOrigin>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_ReplayedCode_RevocationThrowing_StillAnswersInvalidCode()
    {
        // The response must not change shape because the revocation failed. A
        // caller probing with a stolen code learns nothing either way.
        var sessionId = Guid.NewGuid();
        _refreshTokenKeyServiceMock.Map("plain-code", "code-hash");
        _authorizationCodeRepositoryMock
            .Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationCode?)null);

        var consumed = new AuthorizationCode(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "code-hash", RedirectUri,
            Challenge, DateTime.UtcNow.AddSeconds(-30), DateTime.UtcNow.AddSeconds(30),
            DateTime.UtcNow.AddSeconds(-5), "127.0.0.1", sessionId);
        _authorizationCodeRepositoryMock
            .Setup(r => r.GetByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(consumed);
        _credentialRevocationMock
            .Setup(s => s.TerminateSessionAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database unreachable"));

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(AuthErrors.AuthorizationCodeInvalid);
    }
    [Fact]
    public async Task Handle_ValidExchange_BindsTheCodeToTheSessionItIssued()
    {
        // Without this stamp a replay has nothing to revoke — which is the state
        // every code was permanently in before. It is written after the tokens
        // exist, so it records something real rather than an intention.
        var (_, code, userId) = SetupHappyPath(Challenge);
        var sessionId = Guid.NewGuid();

        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>(), false, It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(new LoginResponse
            {
                Token = new TokenResponse
                {
                    AccessToken = "access-jwt",
                    RefreshToken = "refresh-token",
                    ExpiresIn = 900,
                    RefreshExpiresIn = 604800
                },
                SessionId = sessionId
            });

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _authorizationCodeRepositoryMock.Verify(
            r => r.RecordIssuedSessionAsync(code.Id, sessionId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_SessionIdIsNeverPutOnTheWire()
    {
        // It already travels inside the access token as "sid"; the response body
        // has no need of it, and a field on the wire becomes a field someone
        // depends on.
        var property = typeof(LoginResponse).GetProperty(nameof(LoginResponse.SessionId));

        property!.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), false)
            .Should().NotBeEmpty();
    }

    #region Granted scope (OI-58)

    private void SetupBuild() =>
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(new LoginResponse
            {
                Token = new TokenResponse
                {
                    AccessToken = "access-jwt",
                    RefreshToken = "refresh-token",
                    ExpiresIn = 900,
                    RefreshExpiresIn = 604800
                }
            });

    private void VerifyBuiltWithScope(string scope) =>
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>(), false, ClientId, It.IsAny<Guid?>(),
                scope, It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Once);

    [Fact]
    public async Task Handle_ApplicationNowAllowsLess_IssuesTheCodesGrantNarrowed()
    {
        // Arrange — an administrator removed profile and phone between authorize
        // and the exchange (a code lives up to 300 s). The exchange narrows the
        // code's grant to what the application is allowed now, like a refresh.
        var (application, _, _) = SetupHappyPath(
            Challenge, ScopeSet.FromStored("openid profile email phone"));
        application.LoadAllowedScopes("email");
        SetupBuild();

        // Act
        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.Scope.Should().Be("openid email");
        VerifyBuiltWithScope("openid email");
    }

    [Fact]
    public async Task Handle_ApplicationNowAllowsMore_NeverWidensTheCodesGrant()
    {
        // The code is the ceiling: what the user's sign-in was granted. A scope
        // the application gained since is not added at the exchange.
        var (application, _, _) = SetupHappyPath(Challenge, ScopeSet.FromStored("openid email"));
        application.LoadAllowedScopes("profile email phone");
        SetupBuild();

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.Value.Scope.Should().Be("openid email");
        VerifyBuiltWithScope("openid email");
    }

    [Fact]
    public async Task Handle_CodeWithoutGrant_IssuesOpenIdOnly()
    {
        // A code minted by the previous build during the deploy window has no Scope.
        var (application, _, userId) = SetupHappyPath(Challenge);
        application.LoadAllowedScopes("profile email phone");
        var legacyCode = new AuthorizationCode(
            Guid.NewGuid(), application.Id, userId, "code-hash", RedirectUri, Challenge,
            DateTime.UtcNow, DateTime.UtcNow.AddSeconds(60), DateTime.UtcNow, "127.0.0.1");
        _authorizationCodeRepositoryMock
            .Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(legacyCode);
        SetupBuild();

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        legacyCode.Scope.Should().BeNull();
        result.Value.Scope.Should().Be("openid");
        VerifyBuiltWithScope("openid");
    }

    [Fact]
    public void OAuthTokenResponse_SerializesTheGrantAsScope()
    {
        // The token endpoint's JSON as a client reads it (RFC 6749 §5.1), with the
        // API's own naming policy, which the attributes must override.
        var json = System.Text.Json.JsonSerializer.Serialize(
            new OAuthTokenResponse
            {
                AccessToken = "a",
                ExpiresIn = 900,
                RefreshToken = "r",
                RefreshExpiresIn = 604800,
                Scope = "openid profile email phone"
            },
            new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
            });

        json.Should().Be(
            """{"access_token":"a","token_type":"Bearer","expires_in":900,"refresh_token":"r","refresh_expires_in":604800,"scope":"openid profile email phone"}""");
    }

    #endregion

    [Fact]
    public async Task Handle_TheCodesIdpSession_IsCopiedOntoTheApplicationsRefreshToken()
    {
        // OI-154 (D-154-2 (b)): the application's refreshes then count as that
        // IdP session's use. The exchange mints no IdP session of its own.
        var (application, _, userId) = SetupHappyPath(Challenge);
        var idpSessionId = Guid.NewGuid();
        var linked = AuthorizationCode.Create(
            application.Id, userId, "code-hash", RedirectUri, Challenge,
            TimeSpan.FromSeconds(60), "127.0.0.1", ScopeSet.OpenIdOnly, idpSessionId);
        _authorizationCodeRepositoryMock
            .Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(linked);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(),
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(new LoginResponse
            {
                Token = new TokenResponse { AccessToken = "access-jwt", RefreshToken = "refresh-token", ExpiresIn = 900, RefreshExpiresIn = 604800 },
            });

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(
                It.Is<User>(u => u.Id == userId), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(),
                false, It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                false, idpSessionId),
            Times.Once);
    }

    #region A code redeemed after its browser signed out (OI-155 PR B1, D-84-1 (a))

    private void SetupCodeFrom(Guid idpSessionId)
    {
        var (application, _, userId) = SetupHappyPath(Challenge);
        var code = AuthorizationCode.Create(
            application.Id, userId, "code-hash", RedirectUri, Challenge,
            TimeSpan.FromSeconds(60), "127.0.0.1", ScopeSet.OpenIdOnly, idpSessionId);
        _authorizationCodeRepositoryMock
            .Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(code);
        SetupBuild();
    }

    private void VerifyNothingIssued()
    {
        _authorizationCodeRepositoryMock.Verify(
            r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()), Times.Once,
            "the code was spent and stays spent");
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(),
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<bool>(), It.IsAny<Guid?>(), It.IsAny<bool>()),
            Times.Never, "the builder writes the refresh token, the session row and the sign-in record");
        _authorizationCodeRepositoryMock.Verify(
            r => r.RecordIssuedSessionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTheCodesIdpSessionWasSignedOut_ReturnsAuthorizationCodeInvalid_AndIssuesNothing()
    {
        var idpSessionId = Guid.NewGuid();
        SetupCodeFrom(idpSessionId);
        _idpSessionRepositoryMock
            .Setup(r => r.GetByIdAsync(idpSessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdpSession(
                idpSessionId, Guid.NewGuid(), "idp-hash", DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddHours(10),
                revokedAt: DateTime.UtcNow.AddSeconds(-10), null, null));

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(AuthErrors.AuthorizationCodeInvalid.Code);
        result.FirstError.Type.Should().Be(ErrorOr.ErrorType.Validation);
        VerifyNothingIssued();
    }

    [Fact]
    public async Task Handle_WhenTheCodesIdpSessionIsGone_ReturnsAuthorizationCodeInvalid_AndIssuesNothing()
    {
        var idpSessionId = Guid.NewGuid();
        SetupCodeFrom(idpSessionId);
        _idpSessionRepositoryMock
            .Setup(r => r.GetByIdAsync(idpSessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdpSession?)null);

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(AuthErrors.AuthorizationCodeInvalid.Code);
        VerifyNothingIssued();
    }

    [Fact]
    public async Task Handle_WhenTheCodesIdpSessionStillStands_IssuesAsBefore()
    {
        var idpSessionId = Guid.NewGuid();
        SetupCodeFrom(idpSessionId);

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _idpSessionRepositoryMock.Verify(r => r.GetByIdAsync(idpSessionId, It.IsAny<CancellationToken>()), Times.Exactly(2),
            "once before the sign-in is written, once after");
    }

    [Fact]
    public async Task Handle_WhenTheCodesIdpSessionEndsWhileTheSignInIsWritten_EndsTheIssuedSession_AndReturnsNoTokens()
    {
        // REVIEW 88 F3: live at the first read, revoked at the read after the write.
        var idpSessionId = Guid.NewGuid();
        var (application, _, userId) = SetupHappyPath(Challenge);
        _authorizationCodeRepositoryMock
            .Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuthorizationCode.Create(
                application.Id, userId, "code-hash", RedirectUri, Challenge,
                TimeSpan.FromSeconds(60), "127.0.0.1", ScopeSet.OpenIdOnly, idpSessionId));
        _idpSessionRepositoryMock
            .SetupSequence(r => r.GetByIdAsync(idpSessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdpSession(
                idpSessionId, userId, "idp-hash", DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddHours(10), null, null, null))
            .ReturnsAsync(new IdpSession(
                idpSessionId, userId, "idp-hash", DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddHours(10),
                revokedAt: DateTime.UtcNow, null, null));
        var issued = Guid.NewGuid();
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(),
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<bool>(), It.IsAny<Guid?>(), It.IsAny<bool>()))
            .ReturnsAsync(new LoginResponse
            {
                SessionId = issued,
                Token = new TokenResponse { AccessToken = "access-jwt", RefreshToken = "refresh-token", ExpiresIn = 900, RefreshExpiresIn = 604800 },
            });

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeTrue("no tokens leave for a sign-in whose browser signed out meanwhile");
        result.FirstError.Code.Should().Be(AuthErrors.AuthorizationCodeInvalid.Code);
        _credentialRevocationMock.Verify(
            r => r.TerminateSessionAsync(issued, userId, userId, TokenRevocationReasons.SingleLogout, SessionEndOrigin.ThisApplication, CancellationToken.None), Times.Once);
        _authorizationCodeRepositoryMock.Verify(
            r => r.RecordIssuedSessionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_ACodeIssuedBeforeCodesRecordedTheirSession_IsRedeemedWithoutTheCheck()
    {
        // OI-154 added the link; a code without one names no browser session to check.
        SetupHappyPath(Challenge);
        SetupBuild();

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _idpSessionRepositoryMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    #endregion

    #region The resource the token is for (OI-293 P1, RFC 8707)

    private const string McpResource = "https://mcp.example.test/mcp";

    private void SetupResourcePath(string? resourceUri = McpResource)
    {
        var (application, _, _) = SetupHappyPath(Challenge);
        application.LoadResourceUri(resourceUri);
        SetupBuild();
    }

    private void VerifyConsumed(Times times) =>
        _authorizationCodeRepositoryMock.Verify(
            r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf("code-hash"), It.IsAny<CancellationToken>()), times);

    public static TheoryData<string, bool> RefusedResources => new()
    {
        { "https://evil.example.test/mcp", false },   // another server's address
        { McpResource + "/", false },                 // a trailing slash is another address
        { McpResource, true },                        // the address twice
    };

    [Fact]
    public void RefusedResources_HasCases() => RefusedResources.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(RefusedResources))]
    public async Task Handle_ApplicationWithAnAddress_AnotherResource_ReturnsInvalidTarget_AndTheCodeStaysUnspent(
        string resource, bool repeated)
    {
        SetupResourcePath();

        var refused = await _handler.Handle(
            CreateCommand() with { Resource = resource, ResourceRepeated = repeated }, CancellationToken.None);

        refused.IsError.Should().BeTrue();
        refused.FirstError.Code.Should().Be(AuthErrors.InvalidTarget.Code);
        refused.FirstError.Type.Should().Be(ErrorOr.ErrorType.Validation);
        VerifyConsumed(Times.Never());

        // The same code is then redeemed by a correct request: the refusal spent nothing.
        var redeemed = await _handler.Handle(CreateCommand() with { Resource = McpResource }, CancellationToken.None);

        redeemed.IsError.Should().BeFalse(redeemed.IsError ? redeemed.FirstError.Code : "");
        VerifyConsumed(Times.Once());
    }

    [Fact]
    public async Task Handle_ApplicationWithAnAddress_ThatAddress_IssuesTheToken()
    {
        SetupResourcePath();

        var result = await _handler.Handle(CreateCommand() with { Resource = McpResource }, CancellationToken.None);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : "");
        VerifyBuiltWithScope("openid");
        _applicationRepositoryMock.Verify(
            r => r.GetByCodeAsync(ClientId, It.IsAny<CancellationToken>()), Times.Once(),
            "the application read before the code is spent is the one the later checks use");
    }

    [Fact]
    public async Task Handle_ApplicationWithAnAddress_NoResource_IssuesTheToken()
    {
        // D1: the code is already bound to the application, which has one address.
        SetupResourcePath();

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : "");
        _applicationRepositoryMock.Verify(
            r => r.GetByCodeAsync(ClientId, It.IsAny<CancellationToken>()), Times.Once(),
            "without the parameter the exchange reads nothing more than before");
    }

    [Theory]
    [InlineData("https://anything.example.test/", false)]
    [InlineData("not an address at all", true)]
    public async Task Handle_ApplicationWithoutAnAddress_IgnoresTheResource(string resource, bool repeated)
    {
        SetupResourcePath(resourceUri: null);

        var result = await _handler.Handle(
            CreateCommand() with { Resource = resource, ResourceRepeated = repeated }, CancellationToken.None);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : "");
        VerifyBuiltWithScope("openid");
    }

    #endregion
}
