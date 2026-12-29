using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Logout;
using Auth.Application.Interfaces;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;
using Auth.Domain.ValueObjects;
using Auth.Domain.ReadModels.Authentication;
using RefreshTokenEntity = Auth.Domain.Entities.RefreshToken;

namespace Auth_API.Tests.Authentication.Commands;

public class LogoutCommandHandlerTests
{
    private readonly Mock<IRefreshTokenRepository> _refreshTokenRepositoryMock;
    private readonly Mock<ITokenBlacklistService> _tokenBlacklistServiceMock;
    private readonly FakeCredentialHasher _refreshTokenKeyServiceMock;
    private readonly Mock<IJwtTokenService> _jwtTokenServiceMock;
    private readonly Mock<IPublisher> _publisherMock;
    private readonly Mock<ICredentialRevocationService> _credentialRevocationMock;
    private readonly Mock<ILogger<LogoutCommandHandler>> _loggerMock;
    private readonly JwtSettings _jwtSettings;
    private readonly LogoutCommandHandler _handler;

    public LogoutCommandHandlerTests()
    {
        _refreshTokenRepositoryMock = new Mock<IRefreshTokenRepository>();
        _tokenBlacklistServiceMock = new Mock<ITokenBlacklistService>();
        _refreshTokenKeyServiceMock = new FakeCredentialHasher();
        _jwtTokenServiceMock = new Mock<IJwtTokenService>();
        _publisherMock = new Mock<IPublisher>();
        _credentialRevocationMock = new Mock<ICredentialRevocationService>();
        _loggerMock = new Mock<ILogger<LogoutCommandHandler>>();

        // The user-wide sweep ends nothing unless a test says what it ended.
        _refreshTokenRepositoryMock
            .Setup(r => r.RevokeAllWithBrowsersAsync(
                It.IsAny<Guid>(), It.IsAny<CredentialHashCandidates?>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserTokenRevocation.None);

        _jwtSettings = new JwtSettings
        {
            AccessTokenLifetimeMinutes = 15
        };

        _handler = Handler(_loggerMock.Object);
    }

    private LogoutCommandHandler Handler(ILogger<LogoutCommandHandler> logger) => new(
        _refreshTokenRepositoryMock.Object,
        _tokenBlacklistServiceMock.Object,
        _refreshTokenKeyServiceMock,
        _jwtTokenServiceMock.Object,
        _credentialRevocationMock.Object,
        _publisherMock.Object,
        TestHelpers.CreateOptions(_jwtSettings),
        logger);

    [Fact]
    public async Task Handle_SingleDeviceLogoutWithNoRefreshTokenSent_StillRevokesTheSessionCredentials()
    {
        var userId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();

        // The console signs out without sending the refresh token, which used to
        // mean the single-device branch revoked nothing: the session row was
        // ended and the refresh token bound to it stayed valid for its full week.
        var command = new LogoutCommand(userId, null, "access.jwt.token", "127.0.0.1", false)
        {
            SessionId = sessionId
        };

        await _handler.Handle(command, CancellationToken.None);

        _credentialRevocationMock.Verify(
            c => c.TerminateSessionAsync(sessionId, userId, userId, It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once());
    }

    private static LogoutCommand CreateCommand(
        Guid? userId = null,
        string? refreshToken = "refresh-token",
        string? accessToken = "access.jwt.token",
        string? ipAddress = "127.0.0.1",
        bool logoutAllDevices = false)
        => new(userId ?? Guid.NewGuid(), refreshToken, accessToken, ipAddress, logoutAllDevices);

    [Fact]
    public async Task Handle_SingleDeviceLogout_RevokesRefreshTokenAndBlacklistsAccess()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = CreateCommand(userId: userId);
        var storedToken = TestHelpers.CreateRefreshToken(userId: userId);

        _jwtTokenServiceMock
            .Setup(s => s.GetTokenId(command.AccessToken!))
            .Returns("jti-123");
        _jwtTokenServiceMock
            .Setup(s => s.GetTokenExpiry(command.AccessToken!))
            .Returns(DateTime.UtcNow.AddMinutes(15));
        _refreshTokenKeyServiceMock.Map(command.RefreshToken!, "hashed-token");
        _refreshTokenRepositoryMock
            .Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("hashed-token"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(storedToken);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _tokenBlacklistServiceMock.Verify(
            s => s.BlacklistToken("jti-123", It.IsAny<DateTime>()),
            Times.Once());
        _refreshTokenRepositoryMock.Verify(
            r => r.UpdateAsync(storedToken, It.IsAny<CancellationToken>()),
            Times.Once());
    }

    /// <summary>
    /// OI-184: "signed out" is the server's word. A session or a browser's single sign-on that could not be ended is
    /// not said to be, by any part of the act, and a second call ends what is left. Whether a token gets that far is
    /// not the handler's part: once its session has ended it is refused before it.
    /// </summary>
    /// <remarks>Deliberate break, verified red: either failure swallowed.</remarks>
    [Theory]
    [InlineData("the session")]
    [InlineData("the single sign-on")]
    public async Task Handle_SingleDeviceLogout_WhenOneOfTheTwoCannotBeEnded_TheCallerHearsIt_AndASecondCallEndsBoth(string which)
    {
        var userId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var command = new LogoutCommand(userId, null, "access.jwt.token", "127.0.0.1", false, sessionId, "sso");
        _jwtTokenServiceMock.Setup(s => s.GetTokenId("access.jwt.token")).Returns("jti-123");
        var endsSession = _credentialRevocationMock.SetupSequence(c => c.TerminateSessionAsync(
            sessionId, userId, userId, It.IsAny<string>(), It.IsAny<CancellationToken>()));
        var endsSingleSignOn = _credentialRevocationMock.SetupSequence(c => c.RevokeIdpSessionAsync(
            "sso", userId, It.IsAny<CancellationToken>()));
        (which == "the session" ? endsSession : endsSingleSignOn)
            .ThrowsAsync(new TimeoutException("database")).Returns(Task.CompletedTask);
        (which == "the session" ? endsSingleSignOn : endsSession)
            .Returns(Task.CompletedTask).Returns(Task.CompletedTask);

        var act = () => _handler.Handle(command, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>("one of the two is still alive");
        _publisherMock.Invocations.Should().BeEmpty("no sign-out is recorded");
        _tokenBlacklistServiceMock.Invocations.Should().BeEmpty("the token is not refused by its own id before both have ended");

        _credentialRevocationMock.Invocations.Clear();
        var second = await _handler.Handle(command, CancellationToken.None);

        second.IsError.Should().BeFalse();
        _credentialRevocationMock.Verify(c => c.TerminateSessionAsync(
            sessionId, userId, userId, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once());
        _credentialRevocationMock.Verify(c => c.RevokeIdpSessionAsync(
            "sso", userId, It.IsAny<CancellationToken>()), Times.Once());
        _tokenBlacklistServiceMock.Verify(s => s.BlacklistToken("jti-123", It.IsAny<DateTime>()), Times.Once());
        _publisherMock.Verify(p => p.Publish(
            It.Is<UserLoggedOutEvent>(e => e.UserId == userId && !e.AllDevices), CancellationToken.None), Times.Once());
    }

    /// <summary>OI-184: both have ended, so nothing after them turns the answer into a failure.</summary>
    /// <remarks>Deliberate break, verified red: a step let through.</remarks>
    [Theory]
    [InlineData("the access token")]
    [InlineData("the record")]
    public async Task Handle_SingleDeviceLogout_AStepThatFailsAfterIt_DoesNotFailIt(string step)
    {
        var userId = Guid.NewGuid();
        var log = new CapturingLogger<LogoutCommandHandler>();
        _jwtTokenServiceMock.Setup(s => s.GetTokenId("access.jwt.token")).Returns("jti-123");
        if (step == "the access token")
        {
            _tokenBlacklistServiceMock.Setup(s => s.BlacklistToken("jti-123", It.IsAny<DateTime>())).Throws(new TimeoutException());
        }
        else
        {
            _publisherMock.Setup(p => p.Publish(It.IsAny<UserLoggedOutEvent>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        }

        var result = await Handler(log).Handle(CreateCommand(userId: userId, refreshToken: null), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _tokenBlacklistServiceMock.Verify(s => s.BlacklistToken("jti-123", It.IsAny<DateTime>()), Times.Once());
        _publisherMock.Verify(p => p.Publish(
            It.Is<UserLoggedOutEvent>(e => e.UserId == userId && !e.AllDevices), CancellationToken.None), Times.Once());
        log.Entries.Where(entry => entry.Level == LogLevel.Error).Should().ContainSingle()
            .Which.Values.Should().Contain(userId.ToString());
    }

    [Fact]
    public async Task Handle_LogoutAllDevices_RevokesAllTokensAndBlacklistsAllUserTokens()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = CreateCommand(userId: userId, logoutAllDevices: true);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _tokenBlacklistServiceMock.Verify(
            s => s.BlacklistAllUserTokens(userId, It.IsAny<DateTime>()),
            Times.Once());
        _refreshTokenRepositoryMock.Verify(
            r => r.RevokeAllWithBrowsersAsync(userId, null, userId, It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once(), "the sessions, the tokens and every browser's single sign-on end in one transaction");
        _credentialRevocationMock.Verify(
            c => c.RevokeIdpSessionAsync(It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never(),
            "this browser's ended with the others");
    }

    /// <summary>
    /// OI-114 T14: the instant refuses every access token issued before it, so it is named once the sessions have ended.
    /// Named earlier, a refresh answered between the two would hold a token newer than it.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the instant named before the sessions end.</remarks>
    [Fact]
    public async Task Handle_LogoutAllDevices_NamesTheInstantOnlyOnceTheSessionsHaveEnded()
    {
        var userId = Guid.NewGuid();
        DateTime? endedAt = null;
        DateTime? instant = null;
        _refreshTokenRepositoryMock
            .Setup(r => r.RevokeAllWithBrowsersAsync(userId, null, userId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                instant.Should().BeNull("the sessions have not ended yet");
                await Task.Delay(20);
                endedAt = DateTime.UtcNow;
                return UserTokenRevocation.None;
            });
        _tokenBlacklistServiceMock
            .Setup(s => s.BlacklistAllUserTokens(userId, It.IsAny<DateTime>()))
            .Callback((Guid _, DateTime at) => instant = at);

        var result = await _handler.Handle(CreateCommand(userId: userId, logoutAllDevices: true), CancellationToken.None);

        result.IsError.Should().BeFalse();
        instant.Should().NotBeNull().And.BeOnOrAfter(endedAt!.Value);
    }

    /// <summary>OI-114 T14: sessions that could not be ended are not said to be, by any part of the act.</summary>
    /// <remarks>Deliberate break, verified red: the instant named although the sessions did not end.</remarks>
    [Fact]
    public async Task Handle_LogoutAllDevices_WhenTheSessionsCannotBeEnded_NamesNoInstant_AndTheCallerHearsIt()
    {
        var userId = Guid.NewGuid();
        _refreshTokenRepositoryMock
            .Setup(r => r.RevokeAllWithBrowsersAsync(userId, null, userId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("database"));

        var act = () => _handler.Handle(CreateCommand(userId: userId, logoutAllDevices: true), CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>("nothing changed, and a second press starts again");
        _tokenBlacklistServiceMock.Invocations.Should().BeEmpty("no token was refused, neither the person's nor this device's");
        _publisherMock.Invocations.Should().BeEmpty("no sign-out is recorded");
    }

    /// <summary>OI-114 T13: the sessions have ended, so nothing after it turns the answer into a failure.</summary>
    /// <remarks>Deliberate break, verified red: a step let through.</remarks>
    [Theory]
    [InlineData("the instant")]
    [InlineData("the record")]
    public async Task Handle_LogoutAllDevices_AStepThatFailsAfterIt_DoesNotFailIt(string step)
    {
        var userId = Guid.NewGuid();
        var log = new CapturingLogger<LogoutCommandHandler>();
        if (step == "the instant")
        {
            _tokenBlacklistServiceMock.Setup(s => s.BlacklistAllUserTokens(userId, It.IsAny<DateTime>())).Throws(new TimeoutException());
        }
        else
        {
            _publisherMock.Setup(p => p.Publish(It.IsAny<UserLoggedOutEvent>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        }

        var result = await Handler(log).Handle(CreateCommand(userId: userId, logoutAllDevices: true), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _tokenBlacklistServiceMock.Verify(s => s.BlacklistAllUserTokens(userId, It.IsAny<DateTime>()), Times.Once());
        _publisherMock.Verify(p => p.Publish(
            It.Is<UserLoggedOutEvent>(e => e.UserId == userId && e.AllDevices), CancellationToken.None), Times.Once());
        log.Entries.Where(entry => entry.Level == LogLevel.Error).Should().ContainSingle()
            .Which.Values.Should().Contain(userId.ToString());
    }

    [Fact]
    public async Task Handle_LogoutAllDevices_TellsEveryApplicationTheSweepEndedASessionOf()
    {
        // OI-155 PR B2, D-B2-5 (a): the sweep ends the rows itself, so only its answer names them.
        var userId = Guid.NewGuid();
        IReadOnlyList<SessionEnded> ended =
            [new SessionEnded(Guid.NewGuid(), Guid.NewGuid()), new SessionEnded(Guid.NewGuid(), null)];
        _refreshTokenRepositoryMock
            .Setup(r => r.RevokeAllWithBrowsersAsync(userId, null, userId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserTokenRevocation(2, ended));

        var result = await _handler.Handle(CreateCommand(userId: userId, logoutAllDevices: true), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _credentialRevocationMock.Verify(
            c => c.NotifySessionsEndedAsync(userId, ended, Auth.Domain.Enums.SessionEndOrigin.Elsewhere, userId),
            Times.Once());
    }

    [Fact]
    public async Task Handle_SingleDeviceLogout_TellsNothingOfTheSweep()
    {
        // The session of this device is told by TerminateSessionAsync; nothing was swept.
        var userId = Guid.NewGuid();

        await _handler.Handle(CreateCommand(userId: userId), CancellationToken.None);

        _credentialRevocationMock.Verify(
            c => c.NotifySessionsEndedAsync(
                It.IsAny<Guid>(),
                It.Is<IReadOnlyList<SessionEnded>>(sessions => sessions.Count > 0),
                It.IsAny<Auth.Domain.Enums.SessionEndOrigin>(),
                It.IsAny<Guid?>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_Always_PublishesUserLoggedOutEvent()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = CreateCommand(userId: userId);

        _jwtTokenServiceMock
            .Setup(s => s.GetTokenId(It.IsAny<string>()))
            .Returns("jti-123");
        _jwtTokenServiceMock
            .Setup(s => s.GetTokenExpiry(It.IsAny<string>()))
            .Returns(DateTime.UtcNow.AddMinutes(15));
        _refreshTokenKeyServiceMock.MapAll(_ => "hashed");
        _refreshTokenRepositoryMock
            .Setup(r => r.GetByTokenHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateRefreshToken(userId: userId));

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _publisherMock.Verify(
            p => p.Publish(
                It.Is<UserLoggedOutEvent>(e => e.UserId == userId && e.AllDevices == false),
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_NoRefreshToken_StillSucceeds()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = new LogoutCommand(userId, null, "access.jwt.token", "127.0.0.1", false);

        _jwtTokenServiceMock
            .Setup(s => s.GetTokenId(It.IsAny<string>()))
            .Returns("jti-123");
        _jwtTokenServiceMock
            .Setup(s => s.GetTokenExpiry(It.IsAny<string>()))
            .Returns(DateTime.UtcNow.AddMinutes(15));

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _refreshTokenRepositoryMock.Verify(
            r => r.GetByTokenHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_AlreadyRevokedRefreshToken_DoesNotRevokeAgain()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = CreateCommand(userId: userId);
        var storedToken = TestHelpers.CreateRefreshToken(
            userId: userId,
            revokedAt: DateTime.UtcNow.AddMinutes(-5),
            revokedBy: userId,
            reasonRevoked: "Already revoked");

        _jwtTokenServiceMock
            .Setup(s => s.GetTokenId(It.IsAny<string>()))
            .Returns("jti-123");
        _jwtTokenServiceMock
            .Setup(s => s.GetTokenExpiry(It.IsAny<string>()))
            .Returns(DateTime.UtcNow.AddMinutes(15));
        _refreshTokenKeyServiceMock.Map(command.RefreshToken!, "hashed-token");
        _refreshTokenRepositoryMock
            .Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("hashed-token"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(storedToken);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _refreshTokenRepositoryMock.Verify(
            r => r.UpdateAsync(It.IsAny<RefreshTokenEntity>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }
}
