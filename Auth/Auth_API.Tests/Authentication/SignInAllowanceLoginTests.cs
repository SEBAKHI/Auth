using Auth.Application.Features.Authentication.Login;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Shared.RateLimiting;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// OI-326 B1 at the password sign-in (the door and the handler): the success marker only after a
/// right password, whatever the sign-in does next (T-B3); and the account's own window asked
/// before the password hash, so its twenty-first success in a window never reaches the hasher (T-B5).
/// </summary>
public sealed class SignInAllowanceLoginTests : IDisposable
{
    private readonly LoginLockFixture _fx = new();
    private readonly SignInFailureBudget _budget = new(() => 1, () => new FixedWindowBudget(20, 60));
    private readonly SignInAccountWindows _accounts = new(() => 1, () => new FixedWindowBudget(20, 60));
    private int _networks;

    public void Dispose()
    {
        _budget.Dispose();
        _accounts.Dispose();
    }

    /// <summary>One request's own allowance holding its place, as the middleware hands it to the handler.</summary>
    private SignInAttemptContext Request()
    {
        var request = new SignInAttemptContext(_accounts);
        request.Hold(_budget.TryReserve(RateLimitAddress.Parse($"198.51.100.{++_networks}"), passedCheckExtends: false));
        return request;
    }

    #region T-B3: the marker

    [Fact]
    public async Task RightPassword_MarksTheSuccess_AfterAskingTheAccountsWindow()
    {
        var user = _fx.Given(UserStatus.Active, 0, null);
        _fx.PasswordIs(true);

        var result = await _fx.Handler().Handle(LoginLockFixture.Command(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _fx.SignInAllowance.SecretsAccepted.Should().Be(1);
        _fx.SignInAllowance.AccountsAsked.Should().Equal(user.Id);
    }

    [Fact]
    public async Task RightPassword_ThenAnUnconfirmedAddress_StillMarksTheSuccess()
    {
        var user = TestHelpers.CreateUser(email: LoginLockFixture.Email, emailConfirmed: false);
        _fx.Users.Setup(r => r.GetByEmailAsync(LoginLockFixture.Email, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _fx.Later(user.Id, UserStatus.Active, 0, null);
        _fx.PasswordIs(true);

        var result = await _fx.Handler().Handle(LoginLockFixture.Command(), CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.EmailNotConfirmed.Code, "a refusal after a right password");
        _fx.SignInAllowance.SecretsAccepted.Should().Be(1, "the password was right: its place goes back");
    }

    [Fact]
    public async Task WrongPassword_MarksNothing()
    {
        _fx.Given(UserStatus.Active, 0, null);
        _fx.PasswordIs(false);

        var result = await _fx.Handler().Handle(LoginLockFixture.Command(), CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.InvalidCredentials.Code);
        _fx.SignInAllowance.SecretsAccepted.Should().Be(0);
    }

    [Fact]
    public async Task UnknownAccount_MarksNothing_AndNamesNoAccount()
    {
        _fx.Users.Setup(r => r.GetByEmailAsync(LoginLockFixture.Email, It.IsAny<CancellationToken>())).ReturnsAsync((User?)null);
        _fx.PasswordIs(true);

        var result = await _fx.Handler().Handle(LoginLockFixture.Command(), CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.InvalidCredentials.Code);
        _fx.SignInAllowance.SecretsAccepted.Should().Be(0, "an account that does not exist is a failure");
        _fx.SignInAllowance.AccountsAsked.Should().BeEmpty("no window is asked for an account that does not exist");
    }

    [Fact]
    public async Task LockedForAStranger_RefusedBeforeTheHash_MarksNothing()
    {
        _fx.Given(UserStatus.Locked, 5, 15);
        _fx.Familiar(false);
        _fx.PasswordIs(true);

        var result = await _fx.Handler().Handle(LoginLockFixture.Command(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        _fx.VerifyPasswordChecked(Times.Never());
        _fx.SignInAllowance.SecretsAccepted.Should().Be(0, "a locked account refused before the hash is a failure");
    }

    #endregion

    #region T-B5: the account's window, before the hash

    [Fact]
    public async Task AFullWindow_IsRefusedBeforeTheHash_RecordingNothing()
    {
        var user = _fx.Given(UserStatus.Active, 0, null);
        _fx.PasswordIs(true);
        _fx.SignInAllowance.FullAccounts.Add(user.Id);

        var result = await _fx.Handler().Handle(LoginLockFixture.Command(), CancellationToken.None);

        result.FirstError.Should().Be(SignInAllowanceSpy.RefusalError);
        _fx.VerifyPasswordChecked(Times.Never());
        _fx.Recorded.Should().BeEmpty("the window's refusal is no failed password: nothing counts towards a lock");
        _fx.Users.Verify(
            r => r.RecordFailedLoginAsync(It.IsAny<Guid>(), It.IsAny<int?>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Never());
        _fx.SignInAllowance.SecretsAccepted.Should().Be(0);
    }

    [Fact]
    public async Task TheTwentyFirstSuccessOfAnAccount_IsRefusedBeforeTheHasherIsCalled_AnotherAccountGoesOn()
    {
        _fx.Given(UserStatus.Active, 0, null);
        _fx.PasswordIs(true);

        for (var i = 0; i < 20; i++)
        {
            var request = Request();
            (await _fx.Handler(request).Handle(LoginLockFixture.Command(), CancellationToken.None)).IsError.Should().BeFalse();
            request.Succeeded.Should().BeTrue();
        }

        var twentyFirst = Request();
        var refused = await _fx.Handler(twentyFirst).Handle(LoginLockFixture.Command(), CancellationToken.None);

        refused.FirstError.Should().Be(UserErrors.AccountLockedUntil(null), "the placeholder the API answers with its 429");
        twentyFirst.Refusal!.Limiter.Should().Be("login/account");
        _fx.VerifyPasswordChecked(Times.Exactly(20));

        var other = TestHelpers.CreateUser(email: "other@example.com");
        _fx.Users.Setup(r => r.GetByEmailAsync("other@example.com", It.IsAny<CancellationToken>())).ReturnsAsync(other);
        _fx.Later(other.Id, UserStatus.Active, 0, null);
        var otherRequest = Request();
        (await _fx.Handler(otherRequest).Handle(
                new LoginCommand("other@example.com", "a password", "203.0.113.7", "agent"), CancellationToken.None))
            .IsError.Should().BeFalse("another account's window is its own, from the same network too");
    }

    [Fact]
    public async Task AnUnknownAccount_IsNeverRefusedByAWindow()
    {
        _fx.Users.Setup(r => r.GetByEmailAsync(LoginLockFixture.Email, It.IsAny<CancellationToken>())).ReturnsAsync((User?)null);

        for (var i = 0; i < 30; i++)
        {
            var request = Request();
            (await _fx.Handler(request).Handle(LoginLockFixture.Command(), CancellationToken.None))
                .FirstError.Code.Should().Be(UserErrors.InvalidCredentials.Code);
            request.Refusal.Should().BeNull();
        }
    }

    #endregion

    #region The account pending deletion

    private User GivenPendingDeletion()
    {
        var deleted = TestHelpers.CreateUser(email: LoginLockFixture.Email, isDeleted: true, deletedAt: DateTime.UtcNow);
        _fx.Users.Setup(r => r.GetByEmailAsync(LoginLockFixture.Email, It.IsAny<CancellationToken>())).ReturnsAsync((User?)null);
        _fx.Users.Setup(r => r.GetByEmailIncludeDeletedAsync(LoginLockFixture.Email, It.IsAny<CancellationToken>())).ReturnsAsync(deleted);
        _fx.Deletions
            .Setup(r => r.GetActiveByUserIdAsync(deleted.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccountDeletionRequest.Create(
                deleted.Id, AccountDeletionSource.InApp, TimeSpan.FromDays(30), "2026.07", deleted.Id));
        return deleted;
    }

    [Fact]
    public async Task PendingDeletion_RightPassword_MarksTheSuccess_AfterAskingTheAccountsWindow()
    {
        var deleted = GivenPendingDeletion();
        _fx.PasswordIs(true);

        var result = await _fx.Handler().Handle(LoginLockFixture.Command(), CancellationToken.None);

        result.FirstError.Code.Should().Be("User.AccountPendingDeletion");
        _fx.SignInAllowance.SecretsAccepted.Should().Be(1);
        _fx.SignInAllowance.AccountsAsked.Should().Equal(deleted.Id);
    }

    [Fact]
    public async Task PendingDeletion_WrongPassword_MarksNothing()
    {
        GivenPendingDeletion();
        _fx.PasswordIs(false);

        await _fx.Handler().Handle(LoginLockFixture.Command(), CancellationToken.None);

        _fx.SignInAllowance.SecretsAccepted.Should().Be(0);
    }

    [Fact]
    public async Task PendingDeletion_AFullWindow_IsRefusedBeforeTheHash()
    {
        var deleted = GivenPendingDeletion();
        _fx.PasswordIs(true);
        _fx.SignInAllowance.FullAccounts.Add(deleted.Id);

        var result = await _fx.Handler().Handle(LoginLockFixture.Command(), CancellationToken.None);

        result.FirstError.Should().Be(SignInAllowanceSpy.RefusalError);
        _fx.VerifyPasswordChecked(Times.Never());
    }

    #endregion
}
