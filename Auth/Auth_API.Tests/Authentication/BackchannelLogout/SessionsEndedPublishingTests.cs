using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Authentication;
using Auth_API.Modules.Authentication.EventHandlers;
using Auth_API.Tests.Helpers;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Authentication.BackchannelLogout;

/// <summary>
/// OI-155 PR B2 (amendment A-D5): every path of <see cref="CredentialRevocationService"/> that ends
/// sessions publishes one <see cref="SessionsEndedEvent"/> after its writes, naming the sessions,
/// their applications when it knows them, and who ended them (TB2-1, TB2-2, TB2-14, TB2-15); and
/// <see cref="BackchannelLogoutEventHandler"/> turns it into notices, never for the application's
/// own end, and never throwing.
/// </summary>
/// <remarks>
/// Deliberate breaks: the handler's origin check removed (TB2-15 red); the cascade naming no
/// application (A-D3 undone: TB2-14, first half, red); the sweep's sessions left out of the
/// password change's notice (A-D4 undone: TB2-14, second half, red); a step after the rows let through
/// uncaught (the later-step failure tests red, OI-114 T13); the notice of a device's sessions taken out of its
/// <c>finally</c> (review F7: its part-way failure test red); the request's token forwarded to a publish
/// (review F8: that path's test red). All seen red on CI, the test assembly being unable to load
/// on the authoring machine.
/// </remarks>
public class SessionsEndedPublishingTests
{
    private readonly Mock<IUserSessionRepository> _sessions = new();
    private readonly Mock<IRefreshTokenRepository> _tokens = new();
    private readonly Mock<IIdpSessionRepository> _idpSessions = new();
    private readonly Mock<IIdpSessionReader> _reader = new();
    private readonly Mock<IPublisher> _publisher = new();
    private readonly Mock<ITokenBlacklistService> _blacklist = new();
    private readonly CapturingLogger<CredentialRevocationService> _log = new();
    private readonly List<SessionsEndedEvent> _published = [];

    // A live request token (review F8): a path that forwarded it to the publish would be seen.
    private readonly CancellationTokenSource _requestSource = new();
    private CancellationToken RequestToken => _requestSource.Token;
    private readonly CredentialRevocationService _service;

    public SessionsEndedPublishingTests()
    {
        _tokens
            .Setup(r => r.RevokeAllForApplicationAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _tokens
            .Setup(r => r.RevokeForUserAndApplicationAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _tokens
            .Setup(r => r.GetLiveByIdpSessionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _tokens
            .Setup(r => r.RevokeAllWithBrowsersAsync(
                It.IsAny<Guid>(), It.IsAny<CredentialHashCandidates?>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserTokenRevocation.None);
        _sessions
            .Setup(r => r.TerminateForApplicationAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _sessions
            .Setup(r => r.TerminateForUserAndApplicationAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _sessions
            .Setup(r => r.TerminateAllForUserAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _sessions
            .Setup(r => r.TerminateWithBrowsersAsync(It.IsAny<Guid>(), It.IsAny<SessionEnding>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _reader.Setup(r => r.IsLiveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _publisher
            .Setup(p => p.Publish(It.IsAny<SessionsEndedEvent>(), It.IsAny<CancellationToken>()))
            .Callback<SessionsEndedEvent, CancellationToken>((e, _) => _published.Add(e))
            .Returns(Task.CompletedTask);

        _service = new CredentialRevocationService(
            _sessions.Object,
            _tokens.Object,
            _idpSessions.Object,
            _blacklist.Object,
            new FakeCredentialHasher(),
            TestHelpers.CreateOptions(new JwtSettings()),
            _reader.Object,
            TestHelpers.CreateOptions(new IdentityProviderSettings()),
            _publisher.Object,
            TimeProvider.System,
            _log);
    }

    /// <summary>OI-114 T13: what failed after the rows is one line at Error, with the person's id.</summary>
    private void TheOneErrorNames(Guid userId) =>
        _log.Entries.Where(entry => entry.Level == LogLevel.Error).Should().ContainSingle()
            .Which.Values.Should().Contain(userId.ToString());

    private SessionsEndedEvent TheOnlyEvent()
    {
        _published.Should().ContainSingle("each path publishes once");
        _publisher.Verify(p => p.Publish(It.IsAny<SessionsEndedEvent>(), CancellationToken.None), Times.Once,
            "after the writes, without the request's token");
        return _published.Single();
    }

    // --- TB2-2: every path ---

    [Fact]
    public async Task EndingOneSession_PublishesItsId_ForTheSenderToRead()
    {
        var sessionId = Guid.NewGuid();
        var admin = Guid.NewGuid();

        await _service.TerminateSessionAsync(sessionId, Guid.NewGuid(), admin, "User terminated", RequestToken);

        var ended = TheOnlyEvent();
        ended.Sessions.Should().Equal(new SessionEnded(sessionId, null));
        ended.ApplicationsKnown.Should().BeFalse("only the id is known here");
        ended.UserId.Should().BeNull();
        ended.Origin.Should().Be(SessionEndOrigin.Elsewhere, "the overload without an origin is the person's or an administrator's");
        ended.TriggeredBy.Should().Be(admin);
    }

    [Fact]
    public async Task TheApplicationsOwnEnd_IsPublishedWithItsOrigin()
    {
        var sessionId = Guid.NewGuid();

        await _service.TerminateSessionAsync(
            sessionId, Guid.NewGuid(), null, TokenRevocationReasonsForTest.Revoked, SessionEndOrigin.ThisApplication, RequestToken);

        TheOnlyEvent().Origin.Should().Be(SessionEndOrigin.ThisApplication);
    }

    [Fact]
    public async Task EndingAPersonsSessions_PublishesEachWithItsApplication()
    {
        var userId = Guid.NewGuid();
        var crm = Guid.NewGuid();
        var withApp = TestHelpers.CreateUserSession(userId: userId, applicationId: crm);
        var spared = Guid.NewGuid();
        _sessions
            .Setup(r => r.TerminateOtherSessionsAsync(userId, spared, "User terminated others", It.IsAny<CancellationToken>()))
            .ReturnsAsync([withApp]);

        await _service.TerminateSessionsAsync(userId, spared, userId, "User terminated others", RequestToken);

        var ended = TheOnlyEvent();
        ended.Sessions.Should().Equal(new SessionEnded(withApp.Id, crm));
        ended.ApplicationsKnown.Should().BeTrue();
        ended.UserId.Should().Be(userId);
    }

    [Fact]
    public async Task APasswordChange_WithNothingSpared_PublishesTheSessionsItEnded()
    {
        var userId = Guid.NewGuid();
        var session = TestHelpers.CreateUserSession(userId: userId);
        EndingEverySessionReturns(userId, session);

        await _service.RevokeCredentialsAsync(userId, null, null, userId, "Password changed", RequestToken);

        TheOnlyEvent().Sessions.Should().Equal(new SessionEnded(session.Id, session.ApplicationId));
    }

    [Fact]
    public async Task APasswordChange_WithNothingSpared_AlsoPublishesASessionOnlyTheSweepFound_EachOnce()
    {
        // TB2-14, second half (amendment A-D4, D-B2-4 (a)): a live chain whose row the expiry
        // sweep already ended is found only by the blanket revocation, and is told with the rows.
        var userId = Guid.NewGuid();
        var crm = Guid.NewGuid();
        var erp = Guid.NewGuid();
        var withRow = TestHelpers.CreateUserSession(userId: userId, applicationId: crm);
        var sweepOnly = Guid.NewGuid();
        EndingEverySessionReturns(userId, withRow);
        _tokens
            .Setup(r => r.RevokeAllWithBrowsersAsync(userId, null, userId, "Password changed", CancellationToken.None))
            .ReturnsAsync(new UserTokenRevocation(2, [new SessionEnded(withRow.Id, null), new SessionEnded(sweepOnly, erp)]));

        await _service.RevokeCredentialsAsync(userId, null, null, userId, "Password changed", RequestToken);

        var ended = TheOnlyEvent();
        ended.Sessions.Should().Equal(new SessionEnded(withRow.Id, crm), new SessionEnded(sweepOnly, erp));
        ended.ApplicationsKnown.Should().BeTrue();
        ended.TriggeredBy.Should().Be(userId);
    }

    /// <summary>
    /// OI-114 T13: the rows and the browsers are the act. Whichever step after them fails, the act succeeds, the steps
    /// after that one still run (the instant that refuses every access token among them), and the sessions are told once.
    /// </summary>
    [Theory]
    [InlineData("the sessions' access tokens")]
    [InlineData("the sessions' refresh tokens")]
    [InlineData("every refresh token")]
    [InlineData("the instant")]
    public async Task APasswordChange_WhoseLaterStepFails_StandsAndTellsTheSessionsItEnded(string failing)
    {
        var userId = Guid.NewGuid();
        var session = TestHelpers.CreateUserSession(userId: userId);
        EndingEverySessionReturns(userId, session);
        var ran = new List<string>();
        void Step(string name)
        {
            ran.Add(name);
            if (name == failing)
            {
                throw new TimeoutException("database");
            }
        }

        _blacklist.Setup(b => b.BlacklistSession(session.Id.ToString(), It.IsAny<DateTime>()))
            .Callback(() => Step("the sessions' access tokens"));
        _tokens.Setup(r => r.RevokeBySessionIdAsync(session.Id, userId, "Password changed", CancellationToken.None))
            .Returns(() => { Step("the sessions' refresh tokens"); return Task.CompletedTask; });
        _tokens.Setup(r => r.RevokeAllWithBrowsersAsync(userId, null, userId, "Password changed", CancellationToken.None))
            .Returns(() => { Step("every refresh token"); return Task.FromResult(UserTokenRevocation.None); });
        _blacklist.Setup(b => b.BlacklistAllUserTokens(userId, It.IsAny<DateTime>()))
            .Callback(() => Step("the instant"));

        var ended = await _service.RevokeCredentialsAsync(userId, null, null, userId, "Password changed", RequestToken);

        ended.Should().Be(1);
        ran.Should().Equal("the sessions' access tokens", "the sessions' refresh tokens", "every refresh token", "the instant");
        TheOnlyEvent().Sessions.Should().Equal(new SessionEnded(session.Id, session.ApplicationId));
        TheOneErrorNames(userId);
    }

    /// <summary>OI-114 T12: the rows and the browsers could not be ended: nothing after them runs, and the caller hears it.</summary>
    [Fact]
    public async Task APasswordChange_WhoseSessionsCannotBeEnded_DoesNothingElse_AndThrows()
    {
        _sessions
            .Setup(r => r.TerminateWithBrowsersAsync(It.IsAny<Guid>(), It.IsAny<SessionEnding>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("database"));

        var revoke = () => _service.RevokeCredentialsAsync(Guid.NewGuid(), null, null, null, "Password changed", RequestToken);

        await revoke.Should().ThrowAsync<TimeoutException>();
        _published.Should().BeEmpty();
        _blacklist.Invocations.Should().BeEmpty();
        _tokens.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task APasswordChange_SparingTheCallersSession_DoesNotSweep_AndTellsTheRowsItEnded()
    {
        var userId = Guid.NewGuid();
        var other = TestHelpers.CreateUserSession(userId: userId);
        var spared = Guid.NewGuid();
        _sessions
            .Setup(r => r.TerminateWithBrowsersAsync(userId, new SessionEnding(spared, "Password changed"), It.IsAny<CancellationToken>()))
            .ReturnsAsync([other]);

        await _service.RevokeCredentialsAsync(userId, spared, null, userId, "Password changed", RequestToken);

        TheOnlyEvent().Sessions.Should().Equal(new SessionEnded(other.Id, other.ApplicationId));
        _tokens.Verify(r => r.RevokeAllWithBrowsersAsync(
            It.IsAny<Guid>(), It.IsAny<CredentialHashCandidates?>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // --- D-B2-5 (a): the sweeps outside this service tell through it ---

    [Fact]
    public async Task NotifySessionsEnded_PublishesOnce_WithTheOriginAndWhoAsked()
    {
        var userId = Guid.NewGuid();
        var session = new SessionEnded(Guid.NewGuid(), Guid.NewGuid());

        await _service.NotifySessionsEndedAsync(userId, [session], SessionEndOrigin.Elsewhere, userId);

        var ended = TheOnlyEvent();
        ended.Sessions.Should().Equal(session);
        ended.ApplicationsKnown.Should().BeTrue("the sweep read each application off the token or the row");
        ended.Origin.Should().Be(SessionEndOrigin.Elsewhere);
        ended.UserId.Should().Be(userId);
        ended.TriggeredBy.Should().Be(userId);
    }

    [Fact]
    public async Task NotifySessionsEnded_PublishesNothing_ForNoSession()
    {
        await _service.NotifySessionsEndedAsync(Guid.NewGuid(), [], SessionEndOrigin.Elsewhere, null);

        _published.Should().BeEmpty();
    }

    [Fact]
    public async Task NotifySessionsEnded_NeverThrows_WhenThePublishDoes()
    {
        _publisher
            .Setup(p => p.Publish(It.IsAny<SessionsEndedEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("handler down"));

        var notify = () => _service.NotifySessionsEndedAsync(
            Guid.NewGuid(), [new SessionEnded(Guid.NewGuid(), null)], SessionEndOrigin.Elsewhere, null);

        await notify.Should().NotThrowAsync();
    }

    [Fact]
    public void EachOnce_KeepsTheFirstOrder_AndTheApplicationEitherEntryNames()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var crm = Guid.NewGuid();

        SessionEnded.EachOnce([new SessionEnded(a, null), new SessionEnded(b, null), new SessionEnded(a, crm)])
            .Should().Equal(new SessionEnded(a, crm), new SessionEnded(b, null));
    }

    [Fact]
    public async Task ForgettingADevice_PublishesItsSessions()
    {
        var userId = Guid.NewGuid();
        var session = TestHelpers.CreateUserSession(userId: userId);
        _sessions.Setup(r => r.GetActiveByDeviceHashAsync(userId, "device", It.IsAny<CancellationToken>())).ReturnsAsync([session]);
        EndsHere(session);

        await _service.TerminateSessionsByDeviceAsync(userId, "device", "Device forgotten", RequestToken);

        TheOnlyEvent().Sessions.Should().Equal(new SessionEnded(session.Id, session.ApplicationId));
    }

    /// <summary>
    /// A session another act ended between the read and the write was told by that act: it is neither counted nor told
    /// again. What it holds is revoked all the same, since the other act may have stopped before that.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the answer of the row ignored.</remarks>
    [Fact]
    public async Task ForgettingADevice_CountsAndTellsOnlyTheSessionsItEnded()
    {
        var userId = Guid.NewGuid();
        var (mine, endedElsewhere) = TwoSessions(userId);
        _sessions.Setup(r => r.GetActiveByDeviceHashAsync(userId, "device", It.IsAny<CancellationToken>())).ReturnsAsync([mine, endedElsewhere]);
        EndsHere(mine);

        var count = await _service.TerminateSessionsByDeviceAsync(userId, "device", "Device forgotten", RequestToken);

        count.Should().Be(1);
        TheOnlyEvent().Sessions.Should().Equal(new SessionEnded(mine.Id, mine.ApplicationId));
        _tokens.Verify(r => r.RevokeBySessionIdAsync(endedElsewhere.Id, userId, "Device forgotten", CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task AnEvictionAtTheConcurrentLimit_PublishesTheEvictedSessions()
    {
        var userId = Guid.NewGuid();
        var evicted = TestHelpers.CreateUserSession(userId: userId);
        _sessions.Setup(r => r.TerminateBeyondLimitAsync(userId, 3, "session_limit", It.IsAny<CancellationToken>())).ReturnsAsync([evicted]);

        await _service.EnforceConcurrentSessionLimitAsync(userId, 3, "session_limit", RequestToken);

        TheOnlyEvent().Sessions.Should().Equal(new SessionEnded(evicted.Id, evicted.ApplicationId));
    }

    [Fact]
    public async Task EndingAnApplicationsSessions_PublishesBothTheRevokedAndTheEnded()
    {
        var applicationId = Guid.NewGuid();
        var revoked = Guid.NewGuid();
        var rowOnly = Guid.NewGuid();
        _tokens
            .Setup(r => r.RevokeAllForApplicationAsync(applicationId, It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([revoked]);
        _sessions
            .Setup(r => r.TerminateForApplicationAsync(applicationId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([revoked, rowOnly]);

        await _service.TerminateApplicationSessionsAsync(applicationId, null, Guid.NewGuid(), "Access revoked", RequestToken);

        var ended = TheOnlyEvent();
        ended.Sessions.Should().BeEquivalentTo([new SessionEnded(revoked, applicationId), new SessionEnded(rowOnly, applicationId)]);
        ended.UserId.Should().BeNull("an application's sessions span people");
    }

    /// <remarks>Deliberate break, verified red: the revocation let through uncaught.</remarks>
    [Fact]
    public async Task EndingAnApplicationsSessions_ThatFailsAtTheirTokens_StandsAndTellsTheOnesItEnded()
    {
        var applicationId = Guid.NewGuid();
        var ended = Guid.NewGuid();
        _sessions
            .Setup(r => r.TerminateForApplicationAsync(applicationId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([ended]);
        _tokens
            .Setup(r => r.RevokeAllForApplicationAsync(applicationId, It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("database"));

        var count = await _service.TerminateApplicationSessionsAsync(applicationId, null, Guid.NewGuid(), "Access revoked", RequestToken);

        count.Should().Be(1);
        _blacklist.Verify(b => b.BlacklistSession(ended.ToString(), It.IsAny<DateTime>()), Times.Once);
        TheOnlyEvent().Sessions.Should().Equal(new SessionEnded(ended, applicationId));
        _log.Entries.Where(entry => entry.Level == LogLevel.Error).Should().ContainSingle()
            .Which.Message.Should().Contain(applicationId.ToString(), "no one person is behind it, so the line names the application");
    }

    [Fact]
    public async Task APathThatEndedNothing_PublishesNothing()
    {
        await _service.TerminateSessionsAsync(Guid.NewGuid(), null, null, "nothing", RequestToken);

        _published.Should().BeEmpty();
    }

    // --- Review F7: a failure part way still tells the sessions that ended. Since OI-114 that is every
    // session whose row ended: none of them renews from there on, whatever the revocations after it do. So the
    // rows are the act, and a revocation after them that fails is a line for an operator, not the act's answer. ---

    [Fact]
    public async Task EndingAPersonsSessions_ThatFailsAtTheFirstsTokens_StillRevokesTheSeconds_AndTellsBoth()
    {
        var userId = Guid.NewGuid();
        var (first, second) = TwoSessions(userId);
        EndingEverySessionReturns(userId, first, second);
        FailRevokingTokensOf(first);

        var count = await _service.TerminateSessionsAsync(userId, null, userId, "User terminated all sessions", RequestToken);

        count.Should().Be(2);
        BothWereTriedAndTold(userId, first, second);
    }

    [Fact]
    public async Task APasswordChange_ThatFailsAtTheFirstSessionsTokens_StillRevokesTheSeconds_AndTellsBoth()
    {
        var userId = Guid.NewGuid();
        var (first, second) = TwoSessions(userId);
        FailRevokingTokensOf(first);

        var count = await _service.RevokeCredentialsAfterEndingAsync(
            userId, [first, second], null, null, userId, "Password changed");

        count.Should().Be(2);
        BothWereTriedAndTold(userId, first, second);
    }

    /// <summary>OI-114 T13: one session's end stands whichever of its two steps fails, and the other step still runs.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EndingOneSession_WhoseLaterStepFails_StandsAndTellsIt(bool atItsAccessToken)
    {
        var userId = Guid.NewGuid();
        var session = TestHelpers.CreateUserSession(userId: userId);
        if (atItsAccessToken)
        {
            _blacklist.Setup(b => b.BlacklistSession(session.Id.ToString(), It.IsAny<DateTime>())).Throws(new TimeoutException());
        }
        else
        {
            FailRevokingTokensOf(session);
        }

        await _service.TerminateSessionAsync(session.Id, userId, userId, "User terminated", RequestToken);

        _blacklist.Verify(b => b.BlacklistSession(session.Id.ToString(), It.IsAny<DateTime>()), Times.Once);
        _tokens.Verify(r => r.RevokeBySessionIdAsync(session.Id, userId, "User terminated", CancellationToken.None), Times.Once);
        TheOnlyEvent().Sessions.Should().Equal(new SessionEnded(session.Id, null));
        TheOneErrorNames(userId);
    }

    [Fact]
    public async Task ForgettingADevice_ThatFailsAtTheSecondSession_TellsTheFirst_AndThrows()
    {
        var userId = Guid.NewGuid();
        var (first, second) = TwoSessions(userId);
        _sessions.Setup(r => r.GetActiveByDeviceHashAsync(userId, "device", It.IsAny<CancellationToken>())).ReturnsAsync([first, second]);
        EndsHere(first);
        // This one ends its rows one by one, so a row can fail after another ended.
        _sessions
            .Setup(r => r.TerminateAsync(second.Id, userId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());

        var forget = () => _service.TerminateSessionsByDeviceAsync(userId, "device", "Device forgotten", RequestToken);

        await forget.Should().ThrowAsync<TimeoutException>();
        TheOnlyEvent().Sessions.Should().Equal(new SessionEnded(first.Id, first.ApplicationId));
    }

    [Fact]
    public async Task AnEvictionThatFailsAtTheFirstSessionsTokens_StillRevokesTheSeconds_AndTellsBoth()
    {
        var userId = Guid.NewGuid();
        var (first, second) = TwoSessions(userId);
        _sessions.Setup(r => r.TerminateBeyondLimitAsync(userId, 3, "session_limit", It.IsAny<CancellationToken>())).ReturnsAsync([first, second]);
        FailRevokingTokensOf(first);

        var evicted = await _service.EnforceConcurrentSessionLimitAsync(userId, 3, "session_limit", RequestToken);

        evicted.Should().Equal(first, second);
        BothWereTriedAndTold(userId, first, second);
    }

    private void BothWereTriedAndTold(Guid userId, UserSession first, UserSession second)
    {
        foreach (var session in new[] { first, second })
        {
            _blacklist.Verify(b => b.BlacklistSession(session.Id.ToString(), It.IsAny<DateTime>()), Times.Once);
            _tokens.Verify(r => r.RevokeBySessionIdAsync(session.Id, userId, It.IsAny<string>(), CancellationToken.None), Times.Once);
        }

        TheOnlyEvent().Sessions.Should().Equal(
            new SessionEnded(first.Id, first.ApplicationId), new SessionEnded(second.Id, second.ApplicationId));
        TheOneErrorNames(userId);
    }

    private void EndsHere(UserSession session) =>
        _sessions
            .Setup(r => r.TerminateAsync(session.Id, session.UserId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

    private void EndingEverySessionReturns(Guid userId, params UserSession[] ended)
    {
        _sessions
            .Setup(r => r.TerminateAllForUserAsync(userId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ended);
        _sessions
            .Setup(r => r.TerminateWithBrowsersAsync(userId, It.IsAny<SessionEnding>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ended);
    }

    private static (UserSession First, UserSession Second) TwoSessions(Guid userId) =>
        (TestHelpers.CreateUserSession(userId: userId, applicationId: Guid.NewGuid()),
         TestHelpers.CreateUserSession(userId: userId, applicationId: Guid.NewGuid()));

    private void FailRevokingTokensOf(UserSession session) =>
        _tokens
            .Setup(r => r.RevokeBySessionIdAsync(session.Id, It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("database"));

    // --- TB2-1 and TB2-14: the cascade, a row missing included ---

    [Fact]
    public async Task ASingleLogout_PublishesEveryEndedSession_WithTheApplicationItsTokenNamed_RowOrNoRow()
    {
        var userId = Guid.NewGuid();
        var idpSessionId = Guid.NewGuid();
        var crm = Guid.NewGuid();
        // A session whose UserSessions row was never written: its refresh token names it (A-D3).
        var noRow = Guid.NewGuid();
        var platform = Guid.NewGuid();
        var live = new[]
        {
            RefreshToken.Create(userId, "h1", "j1", crm, TimeSpan.FromDays(1), null, null, sessionId: noRow, idpSessionId: idpSessionId),
            RefreshToken.Create(userId, "h2", "j2", null, TimeSpan.FromDays(1), null, null, sessionId: platform, idpSessionId: idpSessionId),
        };
        _tokens
            .SetupSequence(r => r.GetLiveByIdpSessionAsync(userId, idpSessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(live)
            .ReturnsAsync([])
            .ReturnsAsync([]);

        await _service.EndSignInsBornFromIdpSessionAsync(userId, idpSessionId, "SignOut", userId);

        var ended = TheOnlyEvent();
        ended.Sessions.Should().BeEquivalentTo([new SessionEnded(noRow, crm), new SessionEnded(platform, null)]);
        ended.ApplicationsKnown.Should().BeTrue("the token says, so a null is a platform app's own");
        ended.UserId.Should().Be(userId);
    }

    // --- TB2-15: a failing publish changes nothing for the caller ---

    [Fact]
    public async Task APublishThatThrows_LeavesThePathsAnswerAsItWas()
    {
        _publisher
            .Setup(p => p.Publish(It.IsAny<SessionsEndedEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("handler down"));

        var end = () => _service.TerminateSessionAsync(Guid.NewGuid(), Guid.NewGuid(), null, "logout", RequestToken);

        await end.Should().NotThrowAsync();
        _sessions.Verify(r => r.TerminateAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), "logout", It.IsAny<CancellationToken>()), Times.Once);
    }

    // --- The handler ---

    [Fact]
    public async Task TheHandler_QueuesEveryApplicationsSession_AndNoneOfAPlatformAppsOwn()
    {
        var queue = new RecordingQueue();
        var handler = new BackchannelLogoutEventHandler(queue, NullLogger<BackchannelLogoutEventHandler>.Instance);
        var userId = Guid.NewGuid();
        var crm = Guid.NewGuid();
        var appSession = Guid.NewGuid();

        await handler.Handle(Event(userId, applicationsKnown: true, SessionEndOrigin.Elsewhere,
            new SessionEnded(appSession, crm), new SessionEnded(Guid.NewGuid(), null)), CancellationToken.None);

        queue.Notices.Should().Equal(new BackchannelLogoutNotice(appSession, userId, crm));
    }

    [Fact]
    public async Task TheHandler_QueuesASessionKnownByIdOnly_ForTheSenderToRead()
    {
        var queue = new RecordingQueue();
        var handler = new BackchannelLogoutEventHandler(queue, NullLogger<BackchannelLogoutEventHandler>.Instance);
        var sessionId = Guid.NewGuid();

        await handler.Handle(Event(null, applicationsKnown: false, SessionEndOrigin.Elsewhere, new SessionEnded(sessionId, null)), CancellationToken.None);

        queue.Notices.Should().Equal(new BackchannelLogoutNotice(sessionId, null, null));
    }

    [Fact]
    public async Task TheHandler_QueuesNothing_ForTheApplicationsOwnEnd()
    {
        var queue = new RecordingQueue();
        var handler = new BackchannelLogoutEventHandler(queue, NullLogger<BackchannelLogoutEventHandler>.Instance);

        await handler.Handle(Event(null, applicationsKnown: false, SessionEndOrigin.ThisApplication, new SessionEnded(Guid.NewGuid(), null)), CancellationToken.None);

        queue.Notices.Should().BeEmpty("its refresh refused, its token revoked, its own server sign-out: it knows");
    }

    [Fact]
    public async Task TheHandler_NeverThrows_WhenTheQueueDoes()
    {
        var queue = new Mock<IBackchannelLogoutQueue>();
        queue.Setup(q => q.TryEnqueue(It.IsAny<BackchannelLogoutNotice>())).Throws(new InvalidOperationException("queue gone"));
        var handler = new BackchannelLogoutEventHandler(queue.Object, NullLogger<BackchannelLogoutEventHandler>.Instance);

        var handle = () => handler.Handle(
            Event(Guid.NewGuid(), true, SessionEndOrigin.Elsewhere, new SessionEnded(Guid.NewGuid(), Guid.NewGuid())), CancellationToken.None);

        await handle.Should().NotThrowAsync();
    }

    private static SessionsEndedEvent Event(Guid? userId, bool applicationsKnown, SessionEndOrigin origin, params SessionEnded[] sessions) =>
        new(Guid.NewGuid(), userId, sessions, applicationsKnown, origin, null, DateTimeOffset.UtcNow);

    private sealed class RecordingQueue : IBackchannelLogoutQueue
    {
        public List<BackchannelLogoutNotice> Notices { get; } = [];

        public bool TryEnqueue(BackchannelLogoutNotice notice)
        {
            Notices.Add(notice);
            return true;
        }
    }

    private static class TokenRevocationReasonsForTest
    {
        public const string Revoked = "revoked by its holder";
    }
}
