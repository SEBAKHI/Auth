using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.RemovePassword;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using ErrorOr;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Authentication.Commands;

/// <summary>
/// OI-215 T10 (V11): a password is removed only under the owner's six conditions
/// (D-215-3), and its removal revokes the account's other credentials, always.
/// </summary>
/// <remarks>Deliberate break: accept a session that proved only the emailed code.</remarks>
public class RemovePasswordCommandHandlerTests
{
    private static readonly AuthenticationMethods PasswordSignIn = AuthenticationMethods.Password;

    [Fact]
    public async Task Handle_WithARecentPasswordSignIn_RemovesIt_RecordsIt_AndSignsOutTheOtherDevices()
    {
        var scenario = new Scenario();

        var result = await scenario.RunAsync();

        result.IsError.Should().BeFalse();
        scenario.Users.Verify(u => u.RemovePasswordAsync(
                scenario.User.Id, "TestPasswordHash",
                new SessionEnding(scenario.SessionId, "Password removed", FakeCredentialHasher.CandidatesOf("hash:idp-cookie")),
                It.IsAny<CancellationToken>()), Times.Once,
            "only over the hash that was read, with the end of the other sessions and browsers in the same transaction");
        scenario.User.PasswordHash.Should().BeNull();
        scenario.Revocation.Verify(r => r.RevokeCredentialsAfterEndingAsync(
            scenario.User.Id, scenario.Ended, scenario.SessionId, "idp-cookie", scenario.User.Id, "Password removed"), Times.Once,
            "always, through the revocation service, keeping the current session");
        scenario.History.Verify(h => h.CleanupOldHistoryAsync(scenario.User.Id, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
        scenario.Dispatched.OfType<PasswordRemovedEvent>().Should().ContainSingle()
            .Which.Reason.Should().Be(PasswordRemovalReasons.Owner);
    }

    [Fact]
    public async Task Handle_WithTheAppBound_NeedsASignInThatProvedItToo()
    {
        var refused = new Scenario().WithFactor(EmailFactorFixtures.TotpRow(Guid.Empty));
        (await refused.RunAsync()).FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);

        var accepted = new Scenario().WithFactor(EmailFactorFixtures.TotpRow(Guid.Empty)).SignedInWith(PasswordSignIn.With(AuthenticationMethods.Totp));
        (await accepted.RunAsync()).IsError.Should().BeFalse();
    }

    public static TheoryData<string, AuthenticationMethods> SessionsThatDoNotProveThePassword => new()
    {
        { "emailed code", AuthenticationMethods.EmailCode },
        { "provider", AuthenticationMethods.ExternalIdentity },
        { "unknown", AuthenticationMethods.Unknown },
    };

    [Theory]
    [MemberData(nameof(SessionsThatDoNotProveThePassword))]
    public async Task Handle_AfterASignInThatDidNotProveThePassword_AsksToSignInAgain(string signIn, AuthenticationMethods methods)
    {
        var scenario = new Scenario().SignedInWith(methods);

        var result = await scenario.RunAsync();

        result.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code,
            $"a {signIn} sign-in does not prove the password: whoever holds only the mailbox must not turn the account code-only quietly");
        scenario.Users.Verify(u => u.RemovePasswordAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<SessionEnding>(), It.IsAny<CancellationToken>()), Times.Never);
        scenario.Revocation.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WithAStaleSession_AsksToSignInAgain()
    {
        var scenario = new Scenario();
        scenario.Guard.Setup(g => g.EnsureRecentSignInAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuthErrors.ReauthenticationRequired);

        (await scenario.RunAsync()).FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
    }

    [Fact]
    public async Task Handle_WithEmailOff_IsRefused()
    {
        var scenario = new Scenario();
        scenario.Email.Enabled = false;

        (await scenario.RunAsync()).FirstError.Should().Be(UserErrors.PasswordRemovalRequiresEmail);
    }

    [Fact]
    public async Task Handle_OnAnUnconfirmedAddress_IsRefused()
    {
        var scenario = new Scenario(emailConfirmed: false);

        (await scenario.RunAsync()).FirstError.Code.Should().Be(UserErrors.EmailNotConfirmed.Code);
    }

    [Fact]
    public async Task Handle_WhileTheEmailedCodeIsTheSecondFactor_IsRefused_BeforeTheSessionIsJudged()
    {
        var scenario = new Scenario().WithFactor(EmailFactorFixtures.EmailRow(Guid.Empty));

        var result = await scenario.RunAsync();

        result.FirstError.Should().Be(UserErrors.PasswordRemovalBlockedByEmailCodeFactor,
            "after a sign-in by emailed code that factor would prove the same mailbox again");
        scenario.Guard.Invocations.Should().BeEmpty("the screen says to switch it off first, not to sign in again");
    }

    [Fact]
    public async Task Handle_ForAPlatformAdministratorWithoutTheApp_IsRefused_BeforeTheSessionIsJudged()
    {
        // D-110-1, the seventh condition: without a password and without the app, the
        // mailbox alone would open an account that administers the platform.
        var scenario = new Scenario().WithPlatformPermission();

        var result = await scenario.RunAsync();

        result.FirstError.Should().Be(UserErrors.PasswordRemovalRequiresAuthenticatorApp);
        scenario.Users.Verify(u => u.RemovePasswordAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<SessionEnding>(), It.IsAny<CancellationToken>()), Times.Never);
        scenario.Guard.Invocations.Should().BeEmpty("the screen says to set up the app first, not to sign in again");
        scenario.Revocation.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ForAPlatformAdministratorWithTheApp_RemovesIt()
    {
        var scenario = new Scenario().WithPlatformPermission()
            .WithFactor(EmailFactorFixtures.TotpRow(Guid.Empty))
            .SignedInWith(PasswordSignIn.With(AuthenticationMethods.Totp));

        var result = await scenario.RunAsync();

        result.IsError.Should().BeFalse("with the app bound, the account keeps a second proof the mailbox cannot give");
        scenario.User.PasswordHash.Should().BeNull();
    }

    public static TheoryData<string, AuthenticationMethods> PasskeyOnlyAdministratorSessions => new()
    {
        { "a passkey session", AuthenticationMethods.Passkey.With(AuthenticationMethods.PasskeyUserVerified) },
        { "a password session, from while passkeys did not run", AuthenticationMethods.Password },
    };

    /// <summary>
    /// S20 PR B, D-S20-5 (b): a platform administrator whose only qualifying factor is a passkey
    /// is asked to add the authenticator app first, whatever the session proved and whether
    /// passkeys run: the seventh condition (D-110-1) reads the app alone, and the handler cannot
    /// see the passkey switch (<c>UsableSecondFactorsReaderGuardTests</c>). With the app bound the
    /// removal goes on, as above.
    /// </summary>
    /// <remarks>
    /// REVIEW 151 F8: the account holds a live, user-verified passkey, and the store says so to
    /// any reader that asks, so a 2b that counted the passkey would let the removal through.
    /// Deliberate break, verified red: a live passkey let through 2b.
    /// </remarks>
    [Theory]
    [MemberData(nameof(PasskeyOnlyAdministratorSessions))]
    public async Task Handle_ForAPasskeyOnlyAdministrator_AsksForTheAppFirst(string session, AuthenticationMethods methods)
    {
        var scenario = new Scenario().WithPlatformPermission().SignedInWith(methods).WithALivePasskey();

        var result = await scenario.RunAsync();

        result.FirstError.Should().Be(UserErrors.PasswordRemovalRequiresAuthenticatorApp, session);
        scenario.Users.Verify(u => u.RemovePasswordAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<SessionEnding>(), It.IsAny<CancellationToken>()), Times.Never, session);
        scenario.Revocation.Invocations.Should().BeEmpty(session);
    }

    [Fact]
    public async Task Handle_ForAnAccountWithoutPlatformAuthority_NeedsNoApp()
    {
        var scenario = new Scenario();

        var result = await scenario.RunAsync();

        result.IsError.Should().BeFalse();
        scenario.Claims.Verify(c => c.ResolveAsync(scenario.User.Id, null, It.IsAny<CancellationToken>()), Times.Once,
            "the authority is read from the platform claims, never from the enforcement switch");
    }

    [Fact]
    public async Task Handle_WithoutAPassword_IsRefused()
    {
        var scenario = new Scenario(passwordHash: null);

        (await scenario.RunAsync()).FirstError.Should().Be(UserErrors.PasswordNotSet);
    }

    [Fact]
    public async Task Handle_WhenThePasswordChangedUnderIt_RemovesNothing_AndRevokesNothing()
    {
        var scenario = new Scenario();
        scenario.Users.Setup(u => u.RemovePasswordAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<SessionEnding>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuthErrors.ReauthenticationRequired);

        var result = await scenario.RunAsync();

        result.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
        scenario.Revocation.Invocations.Should().BeEmpty();
        scenario.Dispatched.Should().BeEmpty();
    }

    /// <summary>
    /// OI-114 T13: the password is gone and cannot be removed twice, so no step after it turns the answer into a failure.
    /// The steps after the one that failed still run, and an operator reads one line at Error with the person's id.
    /// </summary>
    /// <remarks>Deliberate breaks, as for the change of a password (ChangePasswordCommandHandlerTests), each verified red.</remarks>
    [Theory]
    [InlineData("tokens")]
    [InlineData("history")]
    [InlineData("event")]
    public async Task Handle_AStepThatFailsAfterTheWrite_DoesNotFailTheRemoval(string failing)
    {
        var scenario = new Scenario();
        var ran = new List<string>();
        void Step(string name)
        {
            ran.Add(name);
            if (name == failing)
            {
                throw new OperationCanceledException("a command that ran out of time");
            }
        }

        scenario.Revocation
            .Setup(r => r.RevokeCredentialsAfterEndingAsync(scenario.User.Id, It.IsAny<IReadOnlyList<UserSession>>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string>()))
            .Callback(() => Step("tokens")).ReturnsAsync(1);
        scenario.History
            .Setup(h => h.CleanupOldHistoryAsync(scenario.User.Id, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback(() => Step("history")).Returns(Task.CompletedTask);
        scenario.Events
            .Setup(e => e.DispatchEventsAsync(scenario.User, It.IsAny<CancellationToken>()))
            .Callback(() => Step("event")).Returns(Task.CompletedTask);

        var result = await scenario.RunAsync();

        result.IsError.Should().BeFalse("the password is already removed");
        ran.Should().Equal("tokens", "history", "event");
        scenario.User.DomainEvents.OfType<PasswordRemovedEvent>().Should().ContainSingle();
        scenario.Log.Entries.Where(entry => entry.Level == LogLevel.Error).Should().ContainSingle()
            .Which.Values.Should().Contain(scenario.User.Id.ToString());
    }

    private sealed class Scenario
    {
        public CapturingLogger<RemovePasswordCommandHandler> Log { get; } = new();
        public Mock<IUserRepository> Users { get; } = new();
        public Mock<ITwoFactorStateStore> Factors { get; } = new();
        public Mock<IReauthenticationGuard> Guard { get; } = new();
        public Mock<ICredentialRevocationService> Revocation { get; } = new();
        public Mock<IPasswordHistoryRepository> History { get; } = new();
        public Mock<IDomainEventDispatcher> Events { get; } = new();
        public Mock<ITokenClaimsResolver> Claims { get; } = new();
        public EmailSettings Email { get; } = new() { Enabled = true };
        public User User { get; }
        public Guid SessionId { get; } = Guid.NewGuid();
        public List<object> Dispatched { get; } = [];
        public UserSession[] Ended { get; } = [TestHelpers.CreateUserSession()];

        public Scenario(bool emailConfirmed = true, string? passwordHash = "TestPasswordHash")
        {
            User = TestHelpers.CreateUser(emailConfirmed: emailConfirmed, passwordHash: passwordHash);
            Users.Setup(u => u.GetByIdAsync(User.Id, It.IsAny<CancellationToken>())).ReturnsAsync(User);
            Users.WritesPasswords(Ended);
            SignedInWith(PasswordSignIn);
            Claims.Setup(c => c.ResolveAsync(It.IsAny<Guid>(), null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new TokenClaims([], _permissions, []));
            Events.Setup(e => e.DispatchEventsAsync(It.IsAny<Auth.Domain.Primitives.AggregateRoot>(), It.IsAny<CancellationToken>()))
                .Callback<Auth.Domain.Primitives.AggregateRoot, CancellationToken>((root, _) =>
                {
                    Dispatched.AddRange(root.DomainEvents);
                    root.ClearDomainEvents();
                })
                .Returns(Task.CompletedTask);
        }

        public Scenario SignedInWith(AuthenticationMethods methods)
        {
            Guard.Setup(g => g.EnsureRecentSignInAsync(User.Id, SessionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new RecentSession(SessionId, "Chrome on Windows", methods));
            return this;
        }

        private IReadOnlyList<string> _permissions = [];

        public Scenario WithPlatformPermission()
        {
            _permissions = ["users:read"];
            return this;
        }

        /// <summary>A live, user-verified passkey of the RP ID in force: a qualifying factor of the inventory.</summary>
        public Scenario WithALivePasskey()
        {
            Factors.Setup(f => f.GetQualifyingFactorsAsync(User.Id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Auth.Domain.ValueObjects.QualifyingSecondFactors(Totp: false, Passkey: true));
            Factors.Setup(f => f.HasEnabledFactorAsync(User.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);
            return this;
        }

        public Scenario WithFactor(TwoFactorSnapshot snapshot)
        {
            Factors.Setup(f => f.GetSnapshotAsync(User.Id, It.IsAny<CancellationToken>())).ReturnsAsync(snapshot);
            return this;
        }

        public Task<ErrorOr<Success>> RunAsync() =>
            new RemovePasswordCommandHandler(
                Users.Object, Factors.Object, Guard.Object, Revocation.Object, History.Object, Events.Object,
                new EmailCodeFullProofRule(Claims.Object), new FakeCredentialHasher(),
                TestHelpers.CreateOptions(Email), TestHelpers.CreateOptions(new PasswordSettings()),
                Log)
                .Handle(new RemovePasswordCommand(User.Id, SessionId, "idp-cookie"), CancellationToken.None);
    }
}
