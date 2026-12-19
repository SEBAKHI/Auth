using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Infrastructure.Authentication;
using Auth_API.Tests.Helpers;
using OtpNet;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// Unit tests for TotpService, focused on the otpauth URI every authenticator
/// app has to parse, and on the time step a valid code reports.
/// </summary>
public class TotpServiceTests
{
    // RFC 6238's own test key, so the codes below are the same on every run.
    private const string FixedSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly TotpService _service;

    public TotpServiceTests()
    {
        _service = new TotpService(_passwordHasherMock.Object, TimeProvider.System);
    }

    [Fact]
    public void EveryIssuedRecoveryCode_HasTheShapeTheRecoveryPageRoutesBy()
    {
        // The deletion recovery's single code field checks what has this shape as a
        // recovery code and anything else as the factor's code (S24, F2 of review 99).
        var codes = _service.GenerateRecoveryCodes(200);

        codes.Should().OnlyContain(code => RecoveryCodeFormat.HasShape(code) && code.Length == 9 && code[4] == '-');
        RecoveryCodeFormat.HasShape("123456").Should().BeFalse("a factor's code never takes the recovery-code branch");
    }

    /// <summary>
    /// OI-329 Q7: a recovery code that is nothing once normalized is a wrong code, answered without Argon2id. The
    /// hasher refuses an empty input by throwing, which ended such a request in a 500 after its attempt was counted.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the empty code passed on to the hasher.</remarks>
    [Theory]
    [InlineData("-")]
    [InlineData("- -")]
    [InlineData("   ")]
    public void VerifyRecoveryCode_ACodeThatIsNothingOnceNormalized_IsWrong_WithoutTheHasher(string code)
    {
        _service.VerifyRecoveryCode(code, "$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA").Should().BeFalse();

        _passwordHasherMock.Verify(h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    /// <summary>OI-329 Q7, with the real hasher, which throws on an empty input: no exception, a wrong code.</summary>
    [Fact]
    public void VerifyRecoveryCode_ACodeThatIsNothingOnceNormalized_IsWrong_AgainstTheRealHasher()
    {
        var service = new TotpService(Argon2PasswordHasher.CreateDefault(), TimeProvider.System);
        var stored = service.HashRecoveryCode("ABCD-EFGH");

        service.VerifyRecoveryCode("-", stored).Should().BeFalse();
        service.VerifyRecoveryCode("ABCD-EFGH", stored).Should().BeTrue("the right code still matches");
    }

    [Fact]
    public void GenerateQrCodeUri_DeclaresTheParametersEveryAppNeeds()
    {
        var uri = _service.GenerateQrCodeUri("JBSWY3DPEHPK3PXP", "user@example.com", "YourBrand");

        // RFC 6238 defaults, stated explicitly rather than left to the app to
        // assume — they are what makes any authenticator compatible.
        uri.Should().StartWith("otpauth://totp/");
        uri.Should().Contain("algorithm=SHA1");
        uri.Should().Contain("digits=6");
        uri.Should().Contain("period=30");
        uri.Should().Contain("secret=JBSWY3DPEHPK3PXP");
    }

    [Fact]
    public void GenerateQrCodeUri_EncodesASpacedIssuerWithoutAPlusSign()
    {
        // HttpUtility.UrlEncode is form encoding: it renders a space as "+",
        // and several otpauth parsers then show a literal plus in the account
        // name. Uri.EscapeDataString emits %20.
        var uri = _service.GenerateQrCodeUri("JBSWY3DPEHPK3PXP", "user@example.com", "YourBrand Console");

        uri.Should().NotContain("+");
        uri.Should().Contain("YourBrand%20Console");
    }

    [Fact]
    public void GenerateQrCodeUri_LeavesExactlyOneSeparatorInTheLabel()
    {
        // The label is "issuer:account". An unencoded ":" or "/" from either
        // half would split it in the wrong place.
        var uri = _service.GenerateQrCodeUri("JBSWY3DPEHPK3PXP", "user@example.com", "YourBrand");

        var label = uri["otpauth://totp/".Length..uri.IndexOf('?', StringComparison.Ordinal)];
        label.Should().Be("YourBrand:user%40example.com");
        label.Count(c => c == ':').Should().Be(1);
        label.Should().NotContain("/");
    }

    [Fact]
    public void ValidateCode_RejectsAnythingThatIsNotSixDigits()
    {
        var secret = _service.GenerateSecret();

        _service.ValidateCode(secret, "").Should().BeNull();
        _service.ValidateCode(secret, "12345").Should().BeNull();
        _service.ValidateCode(secret, "1234567").Should().BeNull();
    }

    [Fact]
    public void ValidateCode_ReturnsTheMatchedAbsoluteStep_ForEachWindowFrame()
    {
        // A fixed instant mid-step, read through the injected clock: the step a
        // code matched is what the commit stores, so it must come from the same
        // clock every time and be ABSOLUTE (Unix seconds / 30), never an offset
        // from now — an offset would make every code of the window look new.
        var now = new DateTimeOffset(2026, 9, 19, 9, 14, 7, TimeSpan.Zero);
        var current = now.ToUnixTimeSeconds() / 30;
        var service = new TotpService(_passwordHasherMock.Object, new FixedTimeProvider(now));
        var generator = new Totp(Base32Encoding.ToBytes(FixedSecret), step: 30, totpSize: 6);
        string CodeOf(long step) => generator.ComputeTotp(DateTimeOffset.FromUnixTimeSeconds(step * 30).UtcDateTime);

        // Precondition: five distinct codes, so no frame can match another's.
        Enumerable.Range(-2, 5).Select(offset => CodeOf(current + offset)).Should().OnlyHaveUniqueItems();

        foreach (var offset in new[] { -1, 0, 1 })
        {
            service.ValidateCode(FixedSecret, CodeOf(current + offset))
                .Should().Be(current + offset, $"the code of step now{offset:+#;-#;+0} matched that step");
        }

        // One step beyond the window either side: refused.
        service.ValidateCode(FixedSecret, CodeOf(current + 2)).Should().BeNull();
        service.ValidateCode(FixedSecret, CodeOf(current - 2)).Should().BeNull();
    }

    [Fact]
    public void GenerateSecret_ProducesADistinctBase32SecretEachTime()
    {
        var first = _service.GenerateSecret();
        var second = _service.GenerateSecret();

        first.Should().NotBe(second);
        first.Should().MatchRegex("^[A-Z2-7]+=*$");
    }
}
