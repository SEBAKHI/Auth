using Auth.Domain.Entities;

namespace Auth_API.Tests.Domain.Entities;

/// <summary>
/// Unit tests for the <see cref="AccountDeletionVerification"/> entity.
/// Mirrors the EmailVerificationToken semantics it is modeled on.
/// </summary>
public class AccountDeletionVerificationTests
{
    private readonly Guid _userId = Guid.NewGuid();

    [Fact]
    public void Create_ValidParameters_SetsDefaultsAndLowercasesEmail()
    {
        var verification = AccountDeletionVerification.Create(
            _userId, "User@Example.COM", "otp-hash");

        verification.UserId.Should().Be(_userId);
        verification.Email.Value.Should().Be("user@example.com");
        verification.OtpHash.Should().Be("otp-hash");
        verification.AttemptCount.Should().Be(0);
        verification.UsedAt.Should().BeNull();
        verification.ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddMinutes(15), TimeSpan.FromSeconds(5));
    }
}
