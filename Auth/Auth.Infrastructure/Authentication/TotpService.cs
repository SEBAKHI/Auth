using System.Security.Cryptography;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using OtpNet;

namespace Auth.Infrastructure.Authentication;

/// <summary>
/// Implementation of TOTP service using OtpNet.
/// </summary>
public class TotpService : ITotpService
{
    private const int SecretSize = 20; // 160 bits
    private const int TotpSize = 6;
    private const int TotpStep = 30; // seconds

    private readonly IPasswordHasher _passwordHasher;
    private readonly TimeProvider _timeProvider;

    public TotpService(IPasswordHasher passwordHasher, TimeProvider timeProvider)
    {
        _passwordHasher = passwordHasher;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public string GenerateSecret()
    {
        var secretBytes = new byte[SecretSize];
        using (var rng = RandomNumberGenerator.Create())
        {
            rng.GetBytes(secretBytes);
        }
        return Base32Encoding.ToString(secretBytes);
    }

    /// <inheritdoc />
    public string GenerateQrCodeUri(string secret, string email, string issuer)
    {
        // Uri.EscapeDataString, not HttpUtility.UrlEncode: the latter is
        // form encoding, so a space becomes "+" and several otpauth parsers
        // then show a literal plus in the account name instead of a space.
        var encodedIssuer = Uri.EscapeDataString(issuer);
        var encodedEmail = Uri.EscapeDataString(email);

        return $"otpauth://totp/{encodedIssuer}:{encodedEmail}?secret={secret}&issuer={encodedIssuer}&algorithm=SHA1&digits={TotpSize}&period={TotpStep}";
    }

    /// <inheritdoc />
    public long? ValidateCode(string secret, string code)
    {
        if (string.IsNullOrEmpty(code) || code.Length != TotpSize)
        {
            return null;
        }

        try
        {
            var secretBytes = Base32Encoding.ToBytes(secret);
            var totp = new Totp(secretBytes, step: TotpStep, totpSize: TotpSize);

            // Allow for time drift by checking adjacent windows. The library reports
            // the absolute step that matched (Unix seconds / 30) and leaves accepting
            // it only once to the caller, which claims it.
            return totp.VerifyTotp(
                _timeProvider.GetUtcNow().UtcDateTime,
                code,
                out var matchedStep,
                new VerificationWindow(previous: 1, future: 1))
                ? matchedStep
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc />
    public string[] GenerateRecoveryCodes(int count = 10)
    {
        var codes = new string[count];
        using var rng = RandomNumberGenerator.Create();

        for (int i = 0; i < count; i++)
        {
            codes[i] = GenerateRecoveryCode(rng);
        }

        return codes;
    }

    /// <inheritdoc />
    public string HashRecoveryCode(string code)
    {
        // Normalize the code (remove any spaces or dashes)
        var normalized = RecoveryCodeFormat.Normalize(code);

        // Hash using Argon2id for secure storage
        return _passwordHasher.HashPassword(normalized);
    }

    /// <inheritdoc />
    public bool VerifyRecoveryCode(string code, string hash)
    {
        // Normalize the code (remove any spaces or dashes)
        var normalized = RecoveryCodeFormat.Normalize(code);

        // OI-329, Q7: a code that is nothing once normalized ("-", spaces) is a wrong code, answered
        // without Argon2id. The hasher refuses an empty input by throwing, which ended such a request in
        // a 500 after its attempt was counted.
        if (normalized.Length == 0)
        {
            return false;
        }

        // Verify using Argon2id
        return _passwordHasher.VerifyPassword(normalized, hash);
    }

    private static string GenerateRecoveryCode(RandomNumberGenerator rng)
    {
        const string chars = RecoveryCodeFormat.Alphabet; // Exclude similar characters
        var bytes = new byte[RecoveryCodeFormat.Length];
        rng.GetBytes(bytes);

        var code = new char[RecoveryCodeFormat.Length];
        for (int i = 0; i < RecoveryCodeFormat.Length; i++)
        {
            code[i] = chars[bytes[i] % chars.Length];
        }

        // Format as XXXX-XXXX
        var codeStr = new string(code);
        return $"{codeStr[..4]}-{codeStr[4..]}";
    }
}
