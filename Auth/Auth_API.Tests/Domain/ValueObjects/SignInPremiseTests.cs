using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.ValueObjects;

namespace Auth_API.Tests.Domain.ValueObjects;

/// <summary>OI-114, E4: what a sign-in is asked again before anything is written for it.</summary>
/// <remarks>Deliberate break, verified red: the time of the change left out of the comparison.</remarks>
public class SignInPremiseTests
{
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime ChangedAt = Now.AddDays(-3);
    private static readonly AccountLockState Active = new(UserStatus.Active, 0, null);

    [Fact]
    public void TheSameAccount_WithTheSamePassword_IsAdmitted()
    {
        SignInPremise.Of(passwordProven: true, ChangedAt).Judge(Active, ChangedAt, Now).IsError.Should().BeFalse();
        SignInPremise.Of(passwordProven: true, null).Judge(Active, null, Now).IsError.Should().BeFalse("never changed, then or now");
    }

    /// <summary>Replaced, removed, or changed for the first time since: the smallest step of the clock is enough, either way.</summary>
    [Theory]
    [InlineData(1L)]
    [InlineData(-1L)]
    [InlineData(null)]
    public void APasswordThatIsNoLongerTheOneProven_IsAnInvalidCredential(long? ticksApart)
    {
        DateTime? now = ticksApart is { } ticks ? ChangedAt.AddTicks(ticks) : null;

        SignInPremise.Of(passwordProven: true, ChangedAt).Judge(Active, now, Now)
            .FirstError.Should().Be(UserErrors.InvalidCredentials);
        SignInPremise.Of(passwordProven: true, null).Judge(Active, ChangedAt, Now)
            .FirstError.Should().Be(UserErrors.InvalidCredentials);
        SignInPremise.Of(passwordProven: false, ChangedAt).Judge(Active, now, Now)
            .IsError.Should().BeFalse("a provider, an emailed code or a passkey proved nothing about the password");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAccountThatStoppedAcceptingSignIns_RefusesEveryOne(bool passwordProven)
    {
        var premise = SignInPremise.Of(passwordProven, ChangedAt);

        premise.Judge(null, null, Now).FirstError.Should().Be(UserErrors.InvalidCredentials, "an account that is gone looks like any wrong password");
        premise.Judge(new(UserStatus.Inactive, 0, null), ChangedAt, Now).FirstError.Should().Be(UserErrors.AccountInactive);
        premise.Judge(new(UserStatus.Pending, 0, null), ChangedAt, Now).FirstError.Should().Be(UserErrors.AccountPending);
        premise.Judge(new(UserStatus.Locked, 0, null), ChangedAt, Now).FirstError.Code.Should().Be(UserErrors.AccountLocked.Code);
        premise.Judge(new(UserStatus.Locked, 0, Now.AddHours(1)), ChangedAt, Now).IsError.Should().BeTrue("an administrator's lock with an end");
        premise.Judge(new(UserStatus.Locked, 0, Now.AddHours(-1)), ChangedAt, Now).IsError.Should().BeFalse("that lock is over");
    }

    /// <summary>A lock raised by wrong passwords is each door's own question, asked with that door's own rules.</summary>
    [Fact]
    public void ALockRaisedByWrongPasswords_RefusesNothingHere()
    {
        SignInPremise.Of(passwordProven: true, ChangedAt)
            .Judge(new(UserStatus.Active, 7, Now.AddMinutes(10)), ChangedAt, Now).IsError.Should().BeFalse();
    }

    [Fact]
    public void TheHistory_NamesTheReasonsTheSignInPageWrites()
    {
        var proven = SignInPremise.Of(passwordProven: true, ChangedAt);

        proven.FailureReason(UserErrors.InvalidCredentials).Should().Be(LoginFailureReasons.InvalidPassword);
        proven.FailureReason(UserErrors.AccountInactive).Should().Be(UserErrors.AccountInactive.Description);
        proven.FailureReason(UserErrors.AccountLockedUntil(null)).Should().Be(LoginFailureReasons.AccountLocked);
        SignInPremise.Of(passwordProven: false, null).FailureReason(UserErrors.InvalidCredentials)
            .Should().Be(UserErrors.InvalidCredentials.Description, "no password was typed");
    }
}
