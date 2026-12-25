using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.SignInWithNewPassword;
using Auth.Application.Interfaces;
using Auth.Application.Validators;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Primitives;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Authentication.Commands;

/// <summary>
/// OI-318: the ticket of a held sign-in and a new password make one change and one session. Whatever is
/// refused writes nothing.
/// </summary>
/// <remarks>
/// Deliberate breaks, verified red: the wait inside the request that holds the permit; the account read after
/// the wait not compared with the password just chosen; the change sent before the ticket is judged.
/// </remarks>
public sealed class SignInWithNewPasswordCommandHandlerTests
{
    private const string Good = "NewPass1!";
    private const string Ip = "203.0.113.10";
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 14, 30, 250, TimeSpan.Zero);
    private static readonly DateTime ChangedAt = new DateTime(2026, 12, 20, 8, 3, 11).AddTicks(1234567);
    private static readonly AuthenticationMethods Methods = AuthenticationMethods.Password.With(AuthenticationMethods.Totp);
    private static readonly LoginResponse Session = new() { SessionId = Guid.NewGuid() };
    private static readonly Guid HistoryLine = Guid.NewGuid();

    private readonly Guid _userId = Guid.NewGuid();
    private readonly ICredentialHasher _keys = TestCredentialHashers.SingleKey();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IPasswordHistoryRepository> _history = new();
    private readonly Mock<ICredentialRevocationService> _revocation = new();
    private readonly Mock<IPasswordHasher> _hasher = new();
    private readonly Mock<IDomainEventDispatcher> _dispatcher = new();
    private readonly Mock<ILoginResponseBuilder> _builder = new();
    private readonly Mock<ISender> _sender = new();
    private readonly SignInAllowanceSpy _allowance = new();
    private readonly JumpingClock _clock = new(Now);
    private readonly List<IDomainEvent> _events = [];
    private readonly List<(User User, AuthenticationMethods Methods, bool PasswordProven, bool Persistent, Guid? ApplicationId, Guid? HeldAttemptId, DateTimeOffset At)> _signedIn = [];

    /// <summary>The account as the database has it now.</summary>
    private User _stored;

    /// <summary>What the write answers instead of writing.</summary>
    private Error? _writeRefusal;

    private DateTimeOffset? _changedAt;

    public SignInWithNewPasswordCommandHandlerTests()
    {
        _stored = Account();
        _users.Setup(r => r.GetByIdAsync(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(() => _stored);
        _users.Setup(r => r.ChangePasswordAsync(
                It.IsAny<User>(), It.IsAny<string>(), It.IsAny<SessionEnding?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((User _, string hash, SessionEnding? _, CancellationToken _) =>
            {
                if (_writeRefusal is { } refusal)
                {
                    return refusal;
                }

                _changedAt = _clock.GetUtcNow();
                _stored = TestHelpers.CreateUser(id: _userId, passwordHash: hash, passwordChangedAt: _changedAt.Value.UtcDateTime);
                return PasswordWriteDoubles.Ended();
            });
        _hasher.Setup(h => h.HashPassword(Good)).Returns("hash of the new one");
        _hasher.Setup(h => h.VerifyPassword("Current1!", "current hash")).Returns(true);
        _hasher.Setup(h => h.VerifyPassword("Earlier1!", "earlier hash")).Returns(true);
        _history.Setup(r => r.GetRecentHashesAsync(_userId, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(["earlier hash"]);
        _dispatcher.Setup(d => d.DispatchEventsAsync(It.IsAny<AggregateRoot>(), It.IsAny<CancellationToken>()))
            .Callback((AggregateRoot root, CancellationToken _) =>
            {
                _events.AddRange(root.DomainEvents);
                root.ClearDomainEvents();
            })
            .Returns(Task.CompletedTask);
        TheBuilderAnswers(Session);
        TheChangeIsMadeBy((command, cancellationToken) => Change().Handle(command, cancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AGoodPassword_ChangesItOnce_AndSignsInOnce_AsTheHeldSignInWas(bool staySignedIn)
    {
        var result = await SendAsync(Good, Ticket(staySignedIn));

        result.Value.Should().BeSameAs(Session);
        var signIn = _signedIn.Should().ContainSingle().Subject;
        signIn.User.Should().BeSameAs(_stored, "the session's premise is the account as it is after the change (OI-114)");
        signIn.Methods.Should().Be(Methods);
        signIn.PasswordProven.Should().BeTrue();
        signIn.Persistent.Should().Be(staySignedIn);
        signIn.ApplicationId.Should().BeNull();
        signIn.HeldAttemptId.Should().Be(HistoryLine, "one sign-in, one line in the history");
        ChangedTimes(Times.Once());
        _events.Select(raised => raised.GetType()).Should().Equal(typeof(PasswordChangedEvent), typeof(UserLoggedInEvent));
        _allowance.Proofs.Should().Equal(SignInProof.Account(_userId));
    }

    /// <summary>
    /// The change refuses every access token of its own second and before, so the sign-in's token is issued in a
    /// later one.
    /// </summary>
    [Fact]
    public async Task TheSessionIsBorn_InALaterSecondThanTheChange()
    {
        await SendAsync(Good);

        _signedIn.Single().At.ToUnixTimeSeconds().Should().BeGreaterThan(_changedAt!.Value.ToUnixTimeSeconds());
    }

    /// <summary>
    /// Through the real gate, with one permit: a busy server refuses the change before anything is written and the
    /// ticket still works, and the wait for the next second keeps nobody else from the permit.
    /// </summary>
    [Fact]
    public async Task OnlyTheChangeTakesAPermit_NeverTheWait_AndABusyServerLeavesTheTicketGood()
    {
        await using var full = await FullArgon2idGate.CreateAsync();
        var refusal = new RecordingCapacityRefusal();
        await using var changing = Argon2idGatePipeline.Over(full.Gate, refusal, Change());
        await using var signingIn = Argon2idGatePipeline.Over(full.Gate, refusal, Handler());
        TheChangeIsMadeBy((command, cancellationToken) => changing.GetRequiredService<ISender>().Send(command, cancellationToken));
        var freeAtTheWait = new List<bool>();
        _clock.WhenItWaits = () =>
        {
            var permit = full.Gate.TryEnterAsync(CancellationToken.None);
            freeAtTheWait.Add(permit.IsCompleted);
            if (permit.IsCompleted) permit.Result?.Dispose();
        };
        var request = Request(Good, Ticket());

        var refused = await signingIn.GetRequiredService<ISender>().Send(request);

        refused.IsError.Should().BeTrue();
        refusal.Refusals.Should().Be(1, "the API answers it with 429 and Retry-After");
        NothingWasWritten();
        _allowance.Proofs.Should().ContainSingle("the sign-in was right, however busy the server is");

        await full.OpenAsync();
        var signedIn = signingIn.GetRequiredService<ISender>().Send(request);
        await Task.WhenAny(signedIn, Task.Delay(TimeSpan.FromSeconds(10)));
        signedIn.IsCompleted.Should().BeTrue("the sign-in holds no permit of its own, so its change never waits for the sign-in itself");

        (await signedIn).Value.Should().BeSameAs(Session);
        freeAtTheWait.Should().Equal([true], "the only permit is free while it waits");
    }

    /// <summary>
    /// Whoever replaces the password during the wait ended everything the account had: the sign-in that was
    /// waiting ends too, and is never compared with the newer password.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APasswordReplacedDuringTheWait_GivesNoSession(bool owesAnother)
    {
        _clock.WhenItWaits = () => _stored = TestHelpers.CreateUser(
            id: _userId, passwordHash: "hash of a newer one", passwordChangedAt: _clock.GetUtcNow().UtcDateTime, mustChangePassword: owesAnother);

        var result = await SendAsync(Good);

        result.FirstError.Should().Be(AuthErrors.SessionExpired);
        ChangedTimes(Times.Once());
        _signedIn.Should().BeEmpty();
        _events.Should().ContainSingle().Which.Should().BeOfType<PasswordChangedEvent>();
    }

    /// <summary>A record prints its members: this one has a password in it.</summary>
    [Fact]
    public void TheChangesText_HasNoPassword()
    {
        var text = new ReplaceOwedPasswordCommand(_stored, Good).ToString();

        text.Should().Contain(_userId.ToString()).And.NotContainAny(Good, "current hash");
    }

    [Fact]
    public async Task TheSameTicketAgain_HasEnded()
    {
        var ticket = Ticket();
        await SendAsync(Good, ticket);

        var again = await SendAsync("Another1!", ticket);

        again.FirstError.Should().Be(AuthErrors.SessionExpired);
        ChangedTimes(Times.Once());
        _signedIn.Should().ContainSingle();
    }

    [Fact]
    public async Task APasswordReplacedMeanwhile_EndsTheTicket()
    {
        _stored = Account(changedAt: ChangedAt.AddTicks(1));

        await ShouldBeRefusedAsync(AuthErrors.SessionExpired, await SendAsync(Good));

        _allowance.Proofs.Should().BeEmpty("a ticket that has ended proves nothing");
    }

    [Fact]
    public async Task APasswordReplacedBetweenTheReadAndTheWrite_EndsTheTicket()
    {
        _writeRefusal = UserErrors.InvalidCurrentPassword;

        var result = await SendAsync(Good);

        result.FirstError.Should().Be(AuthErrors.SessionExpired);
        _signedIn.Should().BeEmpty();
        _events.Should().BeEmpty();
    }

    [Theory]
    [InlineData(16)]
    [InlineData(-1)]
    public async Task ATicketPastItsTimeOrFromTheFuture_HasEnded(int minutesLater)
    {
        var ticket = Ticket(issuedAt: Now.UtcDateTime.AddMinutes(-minutesLater));

        await ShouldBeRefusedAsync(AuthErrors.SessionExpired, await SendAsync(Good, ticket));
    }

    [Fact]
    public async Task AnAccountThatOwesNothingAnymore_EndsTheTicket()
    {
        _stored = Account(owes: false);

        await ShouldBeRefusedAsync(AuthErrors.SessionExpired, await SendAsync(Good));
    }

    [Theory]
    [InlineData("short", "Password.TooShort")]
    [InlineData("Current1!", "User.PasswordRecentlyUsed")]
    [InlineData("Earlier1!", "User.PasswordRecentlyUsed")]
    public async Task ARefusedPassword_WritesNothing_AndTheTicketStillWorks(string password, string code)
    {
        var ticket = Ticket();

        var refused = await SendAsync(password, ticket);

        refused.Errors.Select(error => error.Code).Should().Contain(code);
        NothingWasWritten();
        _allowance.Proofs.Should().ContainSingle("the sign-in was right, so it is not a failed one of its network");

        (await SendAsync(Good, ticket)).Value.Should().BeSameAs(Session);
    }

    [Fact]
    public async Task ADeactivatedAccount_IsRefused()
    {
        _stored = Account(status: UserStatus.Inactive);

        await ShouldBeRefusedAsync(AuthenticationHelper.CheckAccountStatus(_stored).FirstError, await SendAsync(Good));
    }

    [Fact]
    public async Task AnAdministratorsLock_IsRefused()
    {
        _stored = Account(status: UserStatus.Locked);
        _stored.LockKind(DateTime.UtcNow).Should().Be(AccountLockKind.Admin);

        await ShouldBeRefusedAsync(_stored.LockRefusal(AccountLockKind.Admin), await SendAsync(Good));
    }

    [Fact]
    public async Task AnAutomaticLock_IsLiftedByTheChange()
    {
        _stored = Account(status: UserStatus.Locked, failures: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(15));

        var result = await SendAsync(Good);

        result.Value.Should().BeSameAs(Session);
        _users.Verify(r => r.ClearAutomaticLockAsync(_userId, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>The session limit, or an account that changed since: no event may say the person signed in.</summary>
    [Fact]
    public async Task ASignInTheBuilderRefuses_LeavesTheChange_AndNoSignInEvent()
    {
        TheBuilderAnswers(UserErrors.InvalidCredentials);

        var result = await SendAsync(Good);

        result.FirstError.Should().Be(UserErrors.InvalidCredentials);
        _events.Should().ContainSingle().Which.Should().BeOfType<PasswordChangedEvent>();
    }

    private void TheBuilderAnswers(ErrorOr<LoginResponse> answer)
    {
        var parameters = typeof(ILoginResponseBuilder).GetMethod(nameof(ILoginResponseBuilder.BuildAsync))!
            .GetParameters().Select(parameter => parameter.Name).ToList();
        _builder.Setup(b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(),
                It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<SignInDevice?>(),
                It.IsAny<Guid?>()))
            .Returns(new InvocationFunc(call =>
            {
                T Given<T>(string name) => (T)call.Arguments[parameters.IndexOf(name)];
                _signedIn.Add((
                    Given<User>("user"), Given<AuthenticationMethods>("authenticationMethods"), Given<bool>("passwordProven"),
                    Given<bool>("persistent"), Given<Guid?>("applicationId"), Given<Guid?>("heldAttemptId"), _clock.GetUtcNow()));
                return Task.FromResult(answer);
            }));
    }

    private User Account(
        bool owes = true, DateTime? changedAt = null, UserStatus status = UserStatus.Active, int failures = 0, DateTime? lockoutEnd = null) =>
        TestHelpers.CreateUser(
            id: _userId, passwordHash: "current hash", passwordChangedAt: changedAt ?? ChangedAt, mustChangePassword: owes,
            status: status, failedLoginAttempts: failures, lockoutEnd: lockoutEnd);

    private string Ticket(bool staySignedIn = false, DateTime? issuedAt = null) =>
        new PasswordChangeTicket(_userId, ChangedAt, Methods, staySignedIn, HistoryLine, issuedAt ?? Now.UtcDateTime).Sign(_keys);

    private static SignInWithNewPasswordCommand Request(string password, string ticket) =>
        new(ticket, password, password, "device-1", Ip, "agent");

    private Task<ErrorOr<LoginResponse>> SendAsync(string password, string? ticket = null) =>
        Handler().Handle(Request(password, ticket ?? Ticket()), CancellationToken.None);

    private SignInWithNewPasswordCommandHandler Handler() => new(
        _keys, _users.Object, _allowance, _sender.Object, _builder.Object, _dispatcher.Object, _clock,
        NullLogger<SignInWithNewPasswordCommandHandler>.Instance);

    private ReplaceOwedPasswordCommandHandler Change()
    {
        var settings = TestHelpers.CreatePasswordSettings();
        return new ReplaceOwedPasswordCommandHandler(
            new PasswordChange(
                _users.Object, _history.Object, _revocation.Object, _hasher.Object, _keys,
                new PasswordValidator(TestHelpers.CreateOptions(settings)), TestHelpers.CreatePassingBreachEvaluator(), _dispatcher.Object,
                TestHelpers.CreateAccountLockout(_users.Object, settings), TestHelpers.CreateOptions(settings),
                TestHelpers.CreateOptions(TestHelpers.CreateSessionSettings()), PasskeyTestDoubles.Revocation()),
            NullLogger<ReplaceOwedPasswordCommandHandler>.Instance);
    }

    private void TheChangeIsMadeBy(Func<ReplaceOwedPasswordCommand, CancellationToken, Task<ErrorOr<Success>>> change) =>
        _sender.Setup(s => s.Send(It.IsAny<ReplaceOwedPasswordCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<Success>> command, CancellationToken cancellationToken) =>
                change((ReplaceOwedPasswordCommand)command, cancellationToken));

    /// <summary>Refused before the change: no permit was asked for, and the breach service was asked nothing.</summary>
    private Task ShouldBeRefusedAsync(Error expected, ErrorOr<LoginResponse> result)
    {
        result.FirstError.Code.Should().Be(expected.Code);
        _sender.Invocations.Should().BeEmpty("only a sign-in that may change the password sends the change");
        NothingWasWritten();
        return Task.CompletedTask;
    }

    private void NothingWasWritten()
    {
        ChangedTimes(Times.Never());
        _signedIn.Should().BeEmpty();
        _events.Should().BeEmpty();
        _revocation.Invocations.Should().BeEmpty();
        _users.Verify(r => r.ClearAutomaticLockAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private void ChangedTimes(Times times) => _users.Verify(r => r.ChangePasswordAsync(
        It.IsAny<User>(), It.IsAny<string>(), It.IsAny<SessionEnding?>(), It.IsAny<CancellationToken>()), times);

    /// <summary>A clock that stands still, and moves on by what a timer waits for the moment one is set.</summary>
    private sealed class JumpingClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        /// <summary>What happens while something waits on this clock.</summary>
        public Action? WhenItWaits { get; set; }

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _now += dueTime;
            WhenItWaits?.Invoke();
            callback(state);
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }
}
