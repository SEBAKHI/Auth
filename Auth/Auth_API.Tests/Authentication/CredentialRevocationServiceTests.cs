using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Authentication;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;
using Auth.Domain.ReadModels.Authentication;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// Unit tests for <see cref="CredentialRevocationService"/> — the shared
/// credential-kill primitive: session termination + per-session refresh-token
/// revocation + session-id blacklisting, and the full wipe used by deletion.
/// </summary>
public class CredentialRevocationServiceTests
{
    private readonly Mock<IUserSessionRepository> _sessionRepositoryMock = new();
    private readonly Mock<IRefreshTokenRepository> _refreshTokenRepositoryMock = new();
    private readonly Mock<IIdpSessionRepository> _idpSessionRepositoryMock = new();
    private readonly Mock<ITokenBlacklistService> _blacklistServiceMock = new();
    private readonly FakeCredentialHasher _tokenKeyServiceMock = new();

    // Whether a replaced IdP session still signs its browser in; yes unless a test says otherwise.
    private readonly Mock<IIdpSessionReader> _idpSessionReaderMock = new();

    // Not the defaults, so a horizon computed from anything else shows.
    private readonly Auth.Application.Configuration.JwtSettings _jwtSettings = new()
    {
        AccessTokenLifetimeMinutes = 20,
        ClockSkewSeconds = 90
    };

    private readonly CredentialRevocationService _service;

    public CredentialRevocationServiceTests()
    {
        // The hash is what storage is keyed by, so the spare-this-one tests need a
        // deterministic stand-in rather than a real HMAC.
        _tokenKeyServiceMock.MapAll(token => $"hash:{token}");

        // The user-wide sweep ends nothing unless a test says what it ended.
        _refreshTokenRepositoryMock
            .Setup(r => r.RevokeAllWithBrowsersAsync(
                It.IsAny<Guid>(), It.IsAny<CredentialHashCandidates?>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserTokenRevocation.None);

        // The application revocations report the sessions of the tokens they revoked;
        // none unless a test says otherwise.
        _refreshTokenRepositoryMock
            .Setup(r => r.RevokeAllForApplicationAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _refreshTokenRepositoryMock
            .Setup(r => r.RevokeForUserAndApplicationAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _refreshTokenRepositoryMock
            .Setup(r => r.GetLiveByIdpSessionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        _idpSessionReaderMock
            .Setup(r => r.IsLiveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _service = new CredentialRevocationService(
            _sessionRepositoryMock.Object,
            _refreshTokenRepositoryMock.Object,
            _idpSessionRepositoryMock.Object,
            _blacklistServiceMock.Object,
            _tokenKeyServiceMock,
            TestHelpers.CreateOptions(_jwtSettings),
            _idpSessionReaderMock.Object,
            TestHelpers.CreateOptions(new Auth.Application.Configuration.IdentityProviderSettings()),
            new Mock<MediatR.IPublisher>().Object,
            TimeProvider.System,
            new Mock<ILogger<CredentialRevocationService>>().Object);
    }

    /// <summary>The rows the ending statement finds open, and returns: all, or all but the spared one.</summary>
    private void SetupActiveSessions(Guid userId, params Auth.Domain.Entities.UserSession[] sessions)
    {
        _sessionRepositoryMock
            .Setup(r => r.TerminateAllForUserAsync(userId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);
        _sessionRepositoryMock
            .Setup(r => r.TerminateOtherSessionsAsync(userId, It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, Guid spared, string _, CancellationToken _) => sessions.Where(s => s.Id != spared).ToList());
        _sessionRepositoryMock
            .Setup(r => r.TerminateWithBrowsersAsync(userId, It.IsAny<SessionEnding>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, SessionEnding ending, CancellationToken _) => sessions.Where(s => s.Id != ending.ExceptSessionId).ToList());
    }

    [Fact]
    public async Task EnforceConcurrentSessionLimitAsync_KillsEachEvictedSessionForReal()
    {
        // Ending the row is bookkeeping. Until the refresh token is revoked the
        // evicted device simply refreshes and comes back, and until the session
        // id is blacklisted its existing access token keeps working for the rest
        // of its lifetime — so the "limit" would let a user hold any number of
        // usable credentials.
        var userId = Guid.NewGuid();
        var evicted = new[]
        {
            TestHelpers.CreateUserSession(userId: userId),
            TestHelpers.CreateUserSession(userId: userId)
        };
        _sessionRepositoryMock
            .Setup(r => r.TerminateBeyondLimitAsync(userId, 3, "session_limit", It.IsAny<CancellationToken>()))
            .ReturnsAsync(evicted);

        var result = await _service.EnforceConcurrentSessionLimitAsync(
            userId, 3, "session_limit", CancellationToken.None);

        result.Should().HaveCount(2);
        foreach (var session in evicted)
        {
            _refreshTokenRepositoryMock.Verify(
                r => r.RevokeBySessionIdAsync(session.Id, userId, "session_limit", It.IsAny<CancellationToken>()),
                Times.Once);
            _blacklistServiceMock.Verify(
                b => b.BlacklistSession(session.Id.ToString(), session.ExpiresAt), Times.Once);
        }
    }

    [Fact]
    public async Task EnforceConcurrentSessionLimitAsync_WithinTheLimit_TouchesNothing()
    {
        var userId = Guid.NewGuid();
        _sessionRepositoryMock
            .Setup(r => r.TerminateBeyondLimitAsync(userId, 5, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var result = await _service.EnforceConcurrentSessionLimitAsync(
            userId, 5, "session_limit", CancellationToken.None);

        result.Should().BeEmpty();
        _refreshTokenRepositoryMock.Verify(
            r => r.RevokeBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _blacklistServiceMock.Verify(
            b => b.BlacklistSession(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task EnforceConcurrentSessionLimitAsync_NonPositiveLimit_NeverReachesTheDatabase(int maxSessions)
    {
        // 0 means unlimited. Reaching the repository at all here would put a
        // ranking query on every single sign-in for the default configuration,
        // and a negative value would end every session the user has.
        var result = await _service.EnforceConcurrentSessionLimitAsync(
            Guid.NewGuid(), maxSessions, "session_limit", CancellationToken.None);

        result.Should().BeEmpty();
        _sessionRepositoryMock.Verify(
            r => r.TerminateBeyondLimitAsync(
                It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task TerminateSessionsAsync_NoExcept_TerminatesAllRevokesAndBlacklistsEach()
    {
        var userId = Guid.NewGuid();
        var sessions = new[]
        {
            TestHelpers.CreateUserSession(userId: userId, isActive: true),
            TestHelpers.CreateUserSession(userId: userId, isActive: true),
            TestHelpers.CreateUserSession(userId: userId, isActive: true)
        };
        SetupActiveSessions(userId, sessions);

        var count = await _service.TerminateSessionsAsync(userId, null, userId, "reason", CancellationToken.None);

        count.Should().Be(3);
        _sessionRepositoryMock.Verify(
            r => r.TerminateAllForUserAsync(userId, "reason", It.IsAny<CancellationToken>()), Times.Once);
        _sessionRepositoryMock.Verify(
            r => r.TerminateOtherSessionsAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        foreach (var session in sessions)
        {
            _refreshTokenRepositoryMock.Verify(
                r => r.RevokeBySessionIdAsync(session.Id, userId, "reason", It.IsAny<CancellationToken>()), Times.Once);
            _blacklistServiceMock.Verify(
                b => b.BlacklistSession(session.Id.ToString(), session.ExpiresAt), Times.Once);
        }
    }

    [Fact]
    public async Task TerminateSessionsAsync_WithExcept_SparesTheCurrentSession()
    {
        var userId = Guid.NewGuid();
        var currentSessionId = Guid.NewGuid();
        var current = TestHelpers.CreateUserSession(id: currentSessionId, userId: userId, isActive: true);
        var other = TestHelpers.CreateUserSession(userId: userId, isActive: true);
        SetupActiveSessions(userId, current, other);

        var count = await _service.TerminateSessionsAsync(userId, currentSessionId, userId, "reason", CancellationToken.None);

        count.Should().Be(1);
        _sessionRepositoryMock.Verify(
            r => r.TerminateOtherSessionsAsync(userId, currentSessionId, "reason", It.IsAny<CancellationToken>()), Times.Once);
        _sessionRepositoryMock.Verify(
            r => r.TerminateAllForUserAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _refreshTokenRepositoryMock.Verify(
            r => r.RevokeBySessionIdAsync(currentSessionId, It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _blacklistServiceMock.Verify(
            b => b.BlacklistSession(currentSessionId.ToString(), It.IsAny<DateTime>()), Times.Never);
    }

    [Fact]
    public async Task TerminateSessionsAsync_NoActiveSessions_ReturnsZero()
    {
        var userId = Guid.NewGuid();
        SetupActiveSessions(userId);

        var count = await _service.TerminateSessionsAsync(userId, null, userId, "reason", CancellationToken.None);

        count.Should().Be(0);
        _refreshTokenRepositoryMock.Verify(
            r => r.RevokeBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task RevokeAllCredentialsAsync_EndsTheRowsWithTheBrowsers_AndWipesSessionlessRefreshTokens()
    {
        var userId = Guid.NewGuid();
        var revokedBy = Guid.NewGuid();
        var sessions = new[]
        {
            TestHelpers.CreateUserSession(userId: userId, isActive: true),
            TestHelpers.CreateUserSession(userId: userId, isActive: true)
        };
        SetupActiveSessions(userId, sessions);

        var count = await _service.RevokeAllCredentialsAsync(userId, revokedBy, "Account deleted", CancellationToken.None);

        count.Should().Be(2);
        _sessionRepositoryMock.Verify(
            r => r.TerminateWithBrowsersAsync(userId, new SessionEnding(null, "Account deleted"), It.IsAny<CancellationToken>()), Times.Once,
            "one transaction, so a browser that comes in at that moment finds its single sign-on over");
        _refreshTokenRepositoryMock.Verify(
            r => r.RevokeAllWithBrowsersAsync(userId, null, revokedBy, "Account deleted", CancellationToken.None), Times.Once);
        _idpSessionRepositoryMock.Invocations.Should().BeEmpty("nothing of the browsers is left for a step after it");
    }

    [Fact]
    public async Task RevokeCredentialsAsync_RevokesTheSsoSessionsToo()
    {
        // Ending the UserSessions rows stops those sessions; the SSO cookie lives in a
        // table of its own, and would sign the browser straight back in.
        var userId = Guid.NewGuid();
        SetupActiveSessions(userId, TestHelpers.CreateUserSession(userId: userId, isActive: true));

        await _service.RevokeCredentialsAsync(
            userId, exceptSessionId: null, exceptIdpSessionToken: null,
            revokedBy: userId, "Password reset", CancellationToken.None);

        _sessionRepositoryMock.Verify(
            r => r.TerminateWithBrowsersAsync(userId, new SessionEnding(null, "Password reset"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RevokeCredentialsAsync_SparesTheCallersOwnBrowser()
    {
        var userId = Guid.NewGuid();
        var currentSession = TestHelpers.CreateUserSession(userId: userId, isActive: true);
        SetupActiveSessions(userId, currentSession);

        await _service.RevokeCredentialsAsync(
            userId, currentSession.Id, exceptIdpSessionToken: "cookie-token",
            revokedBy: userId, "Password changed", CancellationToken.None);

        // Spared by HASH, never by the plain value — that is what storage holds.
        _sessionRepositoryMock.Verify(
            r => r.TerminateWithBrowsersAsync(
                userId,
                new SessionEnding(currentSession.Id, "Password changed", FakeCredentialHasher.CandidatesOf("hash:cookie-token")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RevokeCredentialsAsync_SparingASession_LeavesSessionlessTokensAlone()
    {
        // The blanket sweep would take the spared session's own refresh token with
        // it, so it is deliberately skipped whenever something is being kept.
        var userId = Guid.NewGuid();
        var currentSession = TestHelpers.CreateUserSession(userId: userId, isActive: true);
        SetupActiveSessions(userId, currentSession);

        await _service.RevokeCredentialsAsync(
            userId, currentSession.Id, exceptIdpSessionToken: null,
            revokedBy: userId, "Password changed", CancellationToken.None);

        _refreshTokenRepositoryMock.Verify(
            r => r.RevokeAllWithBrowsersAsync(
                It.IsAny<Guid>(), It.IsAny<CredentialHashCandidates?>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // --- One session, and one application's sessions: the blacklist horizon ---

    private (DateTime From, DateTime To) HorizonAround(DateTime before, DateTime after)
    {
        var span = _jwtSettings.AccessTokenLifetime + _jwtSettings.ClockSkew;
        return (before + span, after + span);
    }

    [Fact]
    public async Task TerminateSessionAsync_BlacklistsTheSessionUntilLifetimePlusSkew()
    {
        var sessionId = Guid.NewGuid();
        DateTime? until = null;
        _blacklistServiceMock
            .Setup(b => b.BlacklistSession(sessionId.ToString(), It.IsAny<DateTime>()))
            .Callback((string _, DateTime expiresAt) => until = expiresAt);

        var before = DateTime.UtcNow;
        await _service.TerminateSessionAsync(sessionId, Guid.NewGuid(), null, "logout", CancellationToken.None);
        var (from, to) = HorizonAround(before, DateTime.UtcNow);

        until.Should().NotBeNull().And.BeOnOrAfter(from).And.BeOnOrBefore(to);
    }

    /// <summary>
    /// Once its row has ended the session is off the person's list, so nobody can end it again: its access token is
    /// rejected from that moment, whatever becomes of its refresh tokens.
    /// </summary>
    [Fact]
    public async Task TerminateSessionAsync_WhenRevokingItsTokensFails_TheSessionIsStillRejected()
    {
        var sessionId = Guid.NewGuid();
        _refreshTokenRepositoryMock
            .Setup(r => r.RevokeBySessionIdAsync(sessionId, It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database"));

        await _service.TerminateSessionAsync(sessionId, Guid.NewGuid(), null, "logout", CancellationToken.None);

        _blacklistServiceMock.Verify(b => b.BlacklistSession(sessionId.ToString(), It.IsAny<DateTime>()), Times.Once);
    }

    [Fact]
    public async Task TerminateApplicationSessionsAsync_WholeApplication_EndsTheRowsFirst_ThenBlacklistsEveryEndedSession()
    {
        // Switching an application off: ending the rows alone left every access token
        // the application held working until it expired.
        var applicationId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var ended = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var order = new List<string>();
        var horizons = new List<DateTime>();
        _refreshTokenRepositoryMock
            .Setup(r => r.RevokeAllForApplicationAsync(applicationId, actor, "Application deactivated", It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("refresh tokens"))
            .ReturnsAsync([]);
        _sessionRepositoryMock
            .Setup(r => r.TerminateForApplicationAsync(applicationId, "Application deactivated", It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("rows"))
            .ReturnsAsync(ended);
        _blacklistServiceMock
            .Setup(b => b.BlacklistSession(It.IsAny<string>(), It.IsAny<DateTime>()))
            .Callback((string sid, DateTime expiresAt) =>
            {
                order.Add($"blacklist {sid}");
                horizons.Add(expiresAt);
            });

        var before = DateTime.UtcNow;
        var count = await _service.TerminateApplicationSessionsAsync(
            applicationId, userId: null, actor, "Application deactivated", CancellationToken.None);
        var (from, to) = HorizonAround(before, DateTime.UtcNow);

        count.Should().Be(2);
        // The rows first (OI-114): once they have ended no refresh of these sessions is answered,
        // so nothing mints a new token for a session whose id is being blacklisted.
        order.Should().Equal(
            "rows", $"blacklist {ended[0]}", $"blacklist {ended[1]}", "refresh tokens");
        horizons.Should().AllSatisfy(h => h.Should().BeOnOrAfter(from).And.BeOnOrBefore(to));
        _refreshTokenRepositoryMock.Verify(
            r => r.RevokeForUserAndApplicationAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task TerminateApplicationSessionsAsync_OneUser_TouchesOnlyThatUsersSessionsOfThatApplication()
    {
        var applicationId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var ended = Guid.NewGuid();
        _sessionRepositoryMock
            .Setup(r => r.TerminateForUserAndApplicationAsync(userId, applicationId, "Application access revoked", It.IsAny<CancellationToken>()))
            .ReturnsAsync([ended]);

        var count = await _service.TerminateApplicationSessionsAsync(
            applicationId, userId, actor, "Application access revoked", CancellationToken.None);

        count.Should().Be(1);
        _refreshTokenRepositoryMock.Verify(
            r => r.RevokeForUserAndApplicationAsync(userId, applicationId, actor, "Application access revoked", It.IsAny<CancellationToken>()),
            Times.Once);
        _blacklistServiceMock.Verify(b => b.BlacklistSession(ended.ToString(), It.IsAny<DateTime>()), Times.Once);
        _blacklistServiceMock.VerifyNoOtherCalls();
        _refreshTokenRepositoryMock.Verify(
            r => r.RevokeAllForApplicationAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _sessionRepositoryMock.Verify(
            r => r.TerminateForApplicationAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task TerminateApplicationSessionsAsync_CalledTwice_BlacklistsOnlyWhatTheFirstCallEnded()
    {
        // A repeat (a retried switch-off) finds no open row and adds nothing: the
        // second statement returns nothing, and nothing is blacklisted twice.
        var applicationId = Guid.NewGuid();
        var ended = new[] { Guid.NewGuid(), Guid.NewGuid() };
        _sessionRepositoryMock
            .SetupSequence(r => r.TerminateForApplicationAsync(applicationId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ended)
            .ReturnsAsync([]);

        var first = await _service.TerminateApplicationSessionsAsync(
            applicationId, userId: null, Guid.NewGuid(), "Application deactivated", CancellationToken.None);
        var second = await _service.TerminateApplicationSessionsAsync(
            applicationId, userId: null, Guid.NewGuid(), "Application deactivated", CancellationToken.None);

        first.Should().Be(2);
        second.Should().Be(0);
        _blacklistServiceMock.Verify(
            b => b.BlacklistSession(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Exactly(2));
        foreach (var sessionId in ended)
        {
            _blacklistServiceMock.Verify(
                b => b.BlacklistSession(sessionId.ToString(), It.IsAny<DateTime>()), Times.Once());
        }
    }

    // --- F12: sessions still in use whose row is already ended, or was never written ---

    public static TheoryData<bool> ForOneUserOrEveryone => new() { true, false };

    [Fact]
    public void ForOneUserOrEveryone_IsNotEmpty() =>
        ForOneUserOrEveryone.Count<object[]>().Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(ForOneUserOrEveryone))]
    public async Task TerminateApplicationSessionsAsync_BlacklistsEverySessionEitherStepReached_EachOnce(bool forOneUser)
    {
        // A holds a live token, but its row was ended by the expiry sweep (its
        // expiry is fixed at sign-in) or never written: only its token names it.
        // B is reached by both statements; C by the row alone.
        var applicationId = Guid.NewGuid();
        Guid? userId = forOneUser ? Guid.NewGuid() : null;
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        if (userId is { } user)
        {
            _refreshTokenRepositoryMock
                .Setup(r => r.RevokeForUserAndApplicationAsync(user, applicationId, It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([a, b]);
            _sessionRepositoryMock
                .Setup(r => r.TerminateForUserAndApplicationAsync(user, applicationId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([b, c]);
        }
        else
        {
            _refreshTokenRepositoryMock
                .Setup(r => r.RevokeAllForApplicationAsync(applicationId, It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([a, b]);
            _sessionRepositoryMock
                .Setup(r => r.TerminateForApplicationAsync(applicationId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([b, c]);
        }

        var count = await _service.TerminateApplicationSessionsAsync(
            applicationId, userId, Guid.NewGuid(), "Application deactivated", CancellationToken.None);

        count.Should().Be(3);
        foreach (var sessionId in new[] { a, b, c })
        {
            _blacklistServiceMock.Verify(
                bl => bl.BlacklistSession(sessionId.ToString(), It.IsAny<DateTime>()), Times.Once());
        }
        _blacklistServiceMock.Verify(
            bl => bl.BlacklistSession(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Exactly(3));
    }

    [Fact]
    public async Task TerminateApplicationSessionsAsync_WhenRevokingTheTokensFails_TheEndedSessionsAreAlreadyBlacklisted()
    {
        // Their rows have ended after the first statement, so a retry would never
        // name them again: they are blacklisted before the second one runs, and the
        // second one's failure does not take the act back (OI-114 T13).
        var applicationId = Guid.NewGuid();
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        _sessionRepositoryMock
            .Setup(r => r.TerminateForApplicationAsync(applicationId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([a, b]);
        _refreshTokenRepositoryMock
            .Setup(r => r.RevokeAllForApplicationAsync(applicationId, It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database down"));

        var ended = await _service.TerminateApplicationSessionsAsync(
            applicationId, userId: null, Guid.NewGuid(), "Application deactivated", CancellationToken.None);

        ended.Should().Be(2);
        _blacklistServiceMock.Verify(bl => bl.BlacklistSession(a.ToString(), It.IsAny<DateTime>()), Times.Once());
        _blacklistServiceMock.Verify(bl => bl.BlacklistSession(b.ToString(), It.IsAny<DateTime>()), Times.Once());
    }

    [Fact]
    public async Task TerminateSessionAsync_EndsTheRowBeforeRevokingTheRefreshTokens()
    {
        // The row's end is what refuses the session's refreshes (OI-114), so it comes first:
        // from there on no new token can join the session, and the ones revoked next are all of
        // them. A call that stops between the two writes leaves a session that is over.
        var sessionId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var order = new List<string>();
        _refreshTokenRepositoryMock
            .Setup(r => r.RevokeBySessionIdAsync(sessionId, null, "logout", It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("refresh tokens"))
            .Returns(Task.CompletedTask);
        _sessionRepositoryMock
            .Setup(r => r.TerminateAsync(sessionId, userId, "logout", It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("row"))
            .ReturnsAsync(true);

        await _service.TerminateSessionAsync(sessionId, userId, null, "logout", CancellationToken.None);

        order.Should().Equal("row", "refresh tokens");
    }

    [Fact]
    public async Task RevokeIdpSessionAsync_RevokesExactlyTheSsoSessionOfTheGivenCookie()
    {
        var session = TestIdpSessions.SignedInNow(Guid.NewGuid(), "hash:sso", TimeSpan.FromDays(7));
        _idpSessionRepositoryMock
            .Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("hash:sso"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);

        await _service.RevokeIdpSessionAsync("sso", CancellationToken.None);

        _idpSessionRepositoryMock.Verify(
            r => r.UpdateAsync(It.Is<Auth.Domain.Entities.IdpSession>(s => s == session && s.IsRevoked), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task RevokeIdpSessionAsync_WithoutACookie_TouchesNothing(string? cookie)
    {
        await _service.RevokeIdpSessionAsync(cookie, CancellationToken.None);

        _idpSessionRepositoryMock.VerifyNoOtherCalls();
    }

    // --- OI-183: a server-side application ends the IdP session its token is linked to ---

    [Fact]
    public async Task RevokeIdpSessionByIdAsync_RevokesExactlyTheSessionWithThatId()
    {
        var session = TestIdpSessions.SignedInNow(Guid.NewGuid(), "hash:sso", TimeSpan.FromDays(7));
        _idpSessionRepositoryMock
            .Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);

        var ended = await _service.RevokeIdpSessionByIdAsync(session.Id, CancellationToken.None);

        ended.Should().BeTrue("a live session was ended by this call");
        _idpSessionRepositoryMock.Verify(
            r => r.UpdateAsync(It.Is<Auth.Domain.Entities.IdpSession>(s => s == session && s.IsRevoked), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RevokeIdpSessionByIdAsync_ForAnUnknownOrRevokedSession_WritesNothing()
    {
        var revoked = TestIdpSessions.SignedInNow(Guid.NewGuid(), "hash:gone", TimeSpan.FromDays(7));
        revoked.Revoke();
        _idpSessionRepositoryMock
            .Setup(r => r.GetByIdAsync(revoked.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(revoked);

        (await _service.RevokeIdpSessionByIdAsync(revoked.Id, CancellationToken.None)).Should().BeFalse();
        (await _service.RevokeIdpSessionByIdAsync(Guid.NewGuid(), CancellationToken.None)).Should().BeFalse();

        _idpSessionRepositoryMock.Verify(
            r => r.UpdateAsync(It.IsAny<Auth.Domain.Entities.IdpSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RevokeIdpSessionByIdAsync_ForASessionThatNoLongerSignsItsBrowserIn_AnswersFalse_AndWritesNothing()
    {
        // Idle or past its maximum: not revoked yet, but signing nobody in. Ending it is no news,
        // and the answer must not say this call signed the browser out.
        var idle = TestIdpSessions.SignedInNow(Guid.NewGuid(), "hash:idle", TimeSpan.FromDays(7));
        _idpSessionRepositoryMock
            .Setup(r => r.GetByIdAsync(idle.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(idle);
        _idpSessionReaderMock
            .Setup(r => r.IsLiveAsync(idle.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        (await _service.RevokeIdpSessionByIdAsync(idle.Id, CancellationToken.None)).Should().BeFalse();

        _idpSessionRepositoryMock.Verify(
            r => r.UpdateAsync(It.IsAny<Auth.Domain.Entities.IdpSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // --- OI-154 (D-74-1 (c)): a sign-in replacing this browser's IdP session ---

    private Auth.Domain.Entities.IdpSession SetupPreviousIdpSession(Guid userId)
    {
        var session = TestIdpSessions.SignedInNow(userId, "hash:sso", TimeSpan.FromHours(10));
        _idpSessionRepositoryMock
            .Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("hash:sso"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        return session;
    }

    /// <summary>
    /// The service with single logout on or off (OI-155), over the same mocks. Off, a replaced
    /// session behaves as before OI-155; on, the branches below differ where they say so.
    /// </summary>
    private CredentialRevocationService Service(bool singleLogout, bool applicationSessionsEndWithSsoSession = true) => new(
        _sessionRepositoryMock.Object,
        _refreshTokenRepositoryMock.Object,
        _idpSessionRepositoryMock.Object,
        _blacklistServiceMock.Object,
        _tokenKeyServiceMock,
        TestHelpers.CreateOptions(_jwtSettings),
        _idpSessionReaderMock.Object,
        TestHelpers.CreateOptions(new Auth.Application.Configuration.IdentityProviderSettings
        {
            SingleLogoutEnabled = singleLogout,
            ApplicationSessionsEndWithSsoSession = applicationSessionsEndWithSsoSession
        }),
        new Mock<MediatR.IPublisher>().Object,
        TimeProvider.System,
        new Mock<ILogger<CredentialRevocationService>>().Object);

    private void VerifyRelinks(int everyChain, int applicationChainsOnly)
    {
        _refreshTokenRepositoryMock.Verify(
            r => r.RelinkIdpSessionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Exactly(everyChain));
        _refreshTokenRepositoryMock.Verify(
            r => r.RelinkApplicationChainsAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Exactly(applicationChainsOnly));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplaceIdpSessionAsync_SamePerson_MovesTheirChainsOntoTheNewSession_ThenEndsTheOldOne(bool singleLogout)
    {
        var userId = Guid.NewGuid();
        var replacement = Guid.NewGuid();
        var previous = SetupPreviousIdpSession(userId);
        var order = new List<string>();
        _refreshTokenRepositoryMock
            .Setup(r => r.RelinkIdpSessionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("relink"))
            .ReturnsAsync(2);
        _idpSessionRepositoryMock
            .Setup(r => r.UpdateAsync(It.IsAny<Auth.Domain.Entities.IdpSession>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("revoke"));

        await Service(singleLogout).ReplaceIdpSessionAsync("sso", userId, replacement, CancellationToken.None);

        // From a live session every chain moves, on or off.
        _refreshTokenRepositoryMock.Verify(
            r => r.RelinkIdpSessionAsync(userId, previous.Id, replacement, It.IsAny<CancellationToken>()), Times.Once);
        VerifyRelinks(everyChain: 1, applicationChainsOnly: 0);
        order.Should().Equal("relink", "revoke");
        previous.IsRevoked.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplaceIdpSessionAsync_AnotherPerson_MovesNothing_AndEndsTheOldSession(bool singleLogout)
    {
        var previous = SetupPreviousIdpSession(Guid.NewGuid());

        await Service(singleLogout).ReplaceIdpSessionAsync("sso", Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);

        VerifyRelinks(everyChain: 0, applicationChainsOnly: 0);
        _idpSessionRepositoryMock.Verify(
            r => r.UpdateAsync(It.Is<Auth.Domain.Entities.IdpSession>(s => s == previous && s.IsRevoked), It.IsAny<CancellationToken>()),
            Times.Once);
        // Off, the previous person's chains stay on the old session; on, they are read to be ended.
        _refreshTokenRepositoryMock.Verify(
            r => r.GetLiveByIdpSessionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            singleLogout ? Times.AtLeastOnce() : Times.Never());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ReplaceIdpSessionAsync_SamePerson_WhoseOldSessionIsNoLongerLive_MovesOnlyApplicationChainsWhenOnAndTheTreeModelOff_AndEndsIt(
        bool singleLogout, bool applicationSessionsEndWithSsoSession)
    {
        // Idle or past its maximum, merely not revoked yet. Single logout off: nothing moves, its
        // chains are already refused for a platform app (review F15). On, with the tree model off
        // (D-155-1 (a)): an application's chain does not end with an idle session, so it moves; a
        // platform app's chain still does not. With the tree model on (D-155-9, TC-9): nothing
        // moves from a dead session, in the first move or the second.
        var userId = Guid.NewGuid();
        var previous = SetupPreviousIdpSession(userId);
        _idpSessionReaderMock
            .Setup(r => r.IsLiveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        await Service(singleLogout, applicationSessionsEndWithSsoSession)
            .ReplaceIdpSessionAsync("sso", userId, Guid.NewGuid(), CancellationToken.None);

        VerifyRelinks(everyChain: 0, applicationChainsOnly: singleLogout && !applicationSessionsEndWithSsoSession ? 1 : 0);
        if (applicationSessionsEndWithSsoSession)
        {
            _refreshTokenRepositoryMock.Verify(
                r => r.GetLiveByIdpSessionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
                Times.Never(), "no second move either: the first one did not happen");
        }

        previous.IsRevoked.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplaceIdpSessionAsync_ASignInThatMintedNoSession_MovesNothing_AndStillEndsTheOldOne(bool singleLogout)
    {
        var userId = Guid.NewGuid();
        var previous = SetupPreviousIdpSession(userId);

        await Service(singleLogout).ReplaceIdpSessionAsync("sso", userId, replacementIdpSessionId: null, CancellationToken.None);

        VerifyRelinks(everyChain: 0, applicationChainsOnly: 0);
        previous.IsRevoked.Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ReplaceIdpSessionAsync_WithoutACookie_TouchesNothing(string? cookie)
    {
        await _service.ReplaceIdpSessionAsync(cookie, Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);

        _idpSessionRepositoryMock.VerifyNoOtherCalls();
        _refreshTokenRepositoryMock.Verify(
            r => r.RelinkIdpSessionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
